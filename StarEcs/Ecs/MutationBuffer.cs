using System.Collections.Concurrent;
using System.ComponentModel;

namespace StarEcs;

public sealed class MutationBuffer<TWorld> : IDisposable
{
    private readonly ConcurrentQueue<MutationCommand> _commands = new();
    private readonly OneShotDisposal _disposal = new();
    private readonly PermissionGate _gate = new();
    private int _worldLifetimeEnded;

    internal MutationBuffer()
    {
    }

    internal int Count => _commands.Count;

    public void Spawn<TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
        EnterAppend();
        try
        {
            WorldState<TWorld>.ThrowIfInactive();
            StorageRegistration<TWorld, TArchetype>.EnsureRegistered();
            _commands.Enqueue(MutationCommand.ForSpawn<TArchetype>(0));
        }
        finally
        {
            ExitAppend();
        }
    }

    public void Spawn<TArchetype>(out PendingEntity<TWorld, TArchetype> pending) where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
        EnterAppend();
        try
        {
            WorldState<TWorld>.ThrowIfInactive();
            StorageRegistration<TWorld, TArchetype>.EnsureRegistered();
            var pendingId = WorldState<TWorld>.AllocatePendingId();
            _commands.Enqueue(MutationCommand.ForSpawn<TArchetype>(pendingId));
            pending = new(pendingId);
        }
        finally
        {
            ExitAppend();
        }
    }

    public void Destroy<TArchetype>(Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
        EnterAppend();
        try
        {
            WorldState<TWorld>.ThrowIfInactive();
            StorageRegistration<TWorld, TArchetype>.EnsureRegistered();
            _commands.Enqueue(MutationCommand.ForDestroy(entity));
        }
        finally
        {
            ExitAppend();
        }
    }

    public void Replay()
    {
        WorldState<TWorld>.ThrowIfInactive();
        EnterReplay();
        try
        {
            var commands = Snapshot();
            if (commands.Length == 0)
            {
                return;
            }

            MutationReplay.Execute<TWorld>(commands);
            for (var index = 0; index < commands.Length; index++)
            {
                if (!_commands.TryDequeue(out _))
                {
                    throw new InvalidOperationException("The mutation buffer changed while replay owned its writer gate.");
                }
            }
        }
        finally
        {
            ExitReplay();
        }
    }

    public void Dispose()
    {
        _disposal.Consume();
        var observedState = _gate.TryEnterWrite();
        if (observedState != 0)
        {
            throw new InvalidOperationException($"Mutation buffer disposal permission is unavailable; gate state was {observedState}.");
        }

        try
        {
            ThrowIfNotEmpty();
            WorldState<TWorld>.UnregisterBuffer(this);
        }
        finally
        {
            _gate.ExitWrite();
        }
    }

    internal MutationCommand[] Snapshot() => _commands.ToArray();

    internal void EnterAppend()
    {
        ThrowIfDisposed();
        var observedState = _gate.TryEnterRead();
        if (observedState < 0 || observedState == int.MaxValue)
        {
            throw new InvalidOperationException($"Mutation buffer append permission is unavailable; gate state was {observedState}.");
        }

        try
        {
            ThrowIfDisposed();
        }
        catch
        {
            _gate.ExitRead();
            throw;
        }
    }

    internal void ExitAppend() => _gate.ExitRead();

    internal void EnterReplay()
    {
        ThrowIfDisposed();
        var observedState = _gate.TryEnterWrite();
        if (observedState != 0)
        {
            throw new InvalidOperationException($"Mutation buffer replay permission is unavailable; gate state was {observedState}.");
        }

        try
        {
            ThrowIfDisposed();
        }
        catch
        {
            _gate.ExitWrite();
            throw;
        }
    }

    internal void ExitReplay() => _gate.ExitWrite();

    internal void EnterWorldDisposal()
    {
        var observedState = _gate.TryEnterWrite();
        if (observedState != 0)
        {
            throw new InvalidOperationException($"Mutation buffer disposal permission is unavailable; gate state was {observedState}.");
        }
    }

    internal void ExitWorldDisposal() => _gate.ExitWrite();

    internal void InvalidateForWorldDisposal() => Volatile.Write(ref _worldLifetimeEnded, 1);

    internal void ThrowIfNotEmpty()
    {
        if (!_commands.IsEmpty)
        {
            throw new InvalidOperationException("A mutation buffer with pending commands cannot be disposed.");
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposal.IsConsumed)
        {
            throw new ObjectDisposedException(nameof(MutationBuffer<TWorld>));
        }

        if (Volatile.Read(ref _worldLifetimeEnded) != 0)
        {
            throw new InvalidOperationException($"Mutation buffer belongs to an earlier lifetime of world {typeof(TWorld)}.");
        }
    }
}

public readonly struct PendingEntity<TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    private readonly long _id;

    internal PendingEntity(long id) => _id = id;

    internal long Id => _id;

    public Entity<TArchetype> Resolve()
    {
        var entity = WorldState<MainWorld>.ResolvePending(_id, MutationCommand.GetArchetypeKey<TArchetype>());
        return new(entity.Slot, entity.Generation);
    }
}

public readonly struct PendingEntity<TWorld, TArchetype> where TArchetype : struct, IArchetypeSchema<TArchetype>
{
    private readonly long _id;

    internal PendingEntity(long id) => _id = id;

    internal long Id => _id;

    public Entity<TWorld, TArchetype> Resolve()
    {
        var entity = WorldState<TWorld>.ResolvePending(_id, MutationCommand.GetArchetypeKey<TArchetype>());
        return new(entity.Slot, entity.Generation);
    }
}

internal enum MutationOperation : byte
{
    Spawn,
    Destroy,
}

internal readonly struct MutationCommand
{
    internal readonly MutationOperation Operation;
    internal readonly ulong ArchetypeKey;
    internal readonly int Slot;
    internal readonly uint Generation;
    internal readonly long PendingId;

    internal MutationCommand(MutationOperation operation, ulong archetypeKey, int slot, uint generation, long pendingId)
    {
        Operation = operation;
        ArchetypeKey = archetypeKey;
        Slot = slot;
        Generation = generation;
        PendingId = pendingId;
    }

    internal static MutationCommand ForSpawn<TArchetype>(long pendingId) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        new(MutationOperation.Spawn, GetArchetypeKey<TArchetype>(), 0, 0, pendingId);

    internal static MutationCommand ForDestroy<TWorld, TArchetype>(Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        new(MutationOperation.Destroy, GetArchetypeKey<TArchetype>(), entity.Slot, entity.Generation, 0);

    internal static ulong GetArchetypeKey<TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        ((ulong)(uint)TArchetype.Module.Id << 32) | (uint)TArchetype.LocalId;
}

[EditorBrowsable(EditorBrowsableState.Never)]
public readonly record struct GeneratedEntity(int Slot, uint Generation);

[EditorBrowsable(EditorBrowsableState.Never)]
public readonly record struct ArchetypeMutationState(int UsedLength, int FreeSlotCount);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PreparedArchetypeStorage
{
    private readonly object?[]? _components;

    internal PreparedArchetypeStorage(uint[]? generations, FreeSlot[]? freeSlots, int capacity, int componentCount)
    {
        Generations = generations;
        FreeSlots = freeSlots;
        Capacity = capacity;
        _components = generations is null ? null : new object?[componentCount];
    }

    public bool CapacityChanged => Generations is not null;

    public int Capacity { get; }

    internal uint[]? Generations { get; }

    internal FreeSlot[]? FreeSlots { get; }

    public void SetComponent<TComponent>(int index, TComponent[] values) where TComponent : struct => _components![index] = values;

    public TComponent[] GetComponent<TComponent>(int index) where TComponent : struct => (TComponent[])_components![index]!;
}

[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedMutation
{
    public static PermissionRequest StructuralWrite<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        PermissionRequest.StructuralWrite<TWorld, TArchetype>(ArchetypeState<TWorld, TArchetype>.StructuralPermission);

    public static ArchetypeMutationState GetState<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        new(ArchetypeState<TWorld, TArchetype>.UsedLength, ArchetypeState<TWorld, TArchetype>.FreeSlotCount);

    public static bool IsAlive<TWorld, TArchetype>(int slot, uint generation) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        StorageMutation<TWorld, TArchetype>.IsAlive(slot, generation);

    public static PreparedArchetypeStorage Prepare<TWorld, TArchetype>(int requiredCapacity, int requiredFreeSlotCapacity, int componentCount)
        where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
        var capacity = GeneratedStorage.GetGrowthCapacity<TWorld, TArchetype>(requiredCapacity);
        var generations = capacity == 0 ? null : GeneratedStorage.CopyGenerations<TWorld, TArchetype>(capacity);
        var freeSlots = requiredFreeSlotCapacity <= ArchetypeState<TWorld, TArchetype>.FreeSlots.Length
            ? null
            : GeneratedStorage.CopyFreeSlots<TWorld, TArchetype>(Math.Max(16, requiredFreeSlotCapacity));
        return new(generations, freeSlots, capacity, componentCount);
    }

    public static void Publish<TWorld, TArchetype>(PreparedArchetypeStorage prepared) where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
        if (prepared.Generations is not null)
        {
            GeneratedStorage.PublishGenerations<TWorld, TArchetype>(prepared.Generations);
        }

        if (prepared.FreeSlots is not null)
        {
            ArchetypeState<TWorld, TArchetype>.FreeSlots = prepared.FreeSlots;
        }
    }

    public static GeneratedEntity Spawn<TWorld, TArchetype>() where TArchetype : struct, IArchetypeSchema<TArchetype>
    {
        var entity = StorageMutation<TWorld, TArchetype>.SpawnPrepared();
        return new(entity.Slot, entity.Generation);
    }

    public static void Destroy<TWorld, TArchetype>(int slot, uint generation) where TArchetype : struct, IArchetypeSchema<TArchetype> =>
        StorageMutation<TWorld, TArchetype>.DestroyPrepared(slot, generation);
}

internal static class MutationReplay
{
    internal static void Execute<TWorld>(ReadOnlySpan<MutationCommand> commands)
    {
        if (commands.IsEmpty)
        {
            return;
        }

        var plans = CreatePlans<TWorld>(commands);
        var orderedPlans = plans.Values.OrderBy(static plan => plan.Key).ToArray();
        var permissions = orderedPlans.Select(static plan => plan.Module.GetStructuralWrite<TWorld>(plan.LocalId)).ToArray();
        PermissionSet.Acquire(permissions);
        try
        {
            ValidateAndPlan<TWorld>(commands, plans);
            foreach (var plan in orderedPlans)
            {
                plan.Prepared = plan.Module.Prepare<TWorld>(plan.LocalId, plan.RequiredCapacity, plan.RequiredFreeSlotCapacity);
            }

            var trackedCount = CountTrackedSpawns(commands);
            var pendingPublications = trackedCount == 0 ? Array.Empty<PendingPublication>() : new PendingPublication[trackedCount];
            WorldState<TWorld>.ReservePendingResults(trackedCount);
            try
            {
                foreach (var plan in orderedPlans)
                {
                    plan.Module.Publish<TWorld>(plan.LocalId, plan.Prepared!);
                }

                Apply<TWorld>(commands, plans, pendingPublications);
                WorldState<TWorld>.PublishPending(pendingPublications);
            }
            finally
            {
                WorldState<TWorld>.ReleasePendingReservation(trackedCount);
            }
        }
        finally
        {
            PermissionSet.Release(permissions);
        }
    }

    private static Dictionary<ulong, ReplayPlan> CreatePlans<TWorld>(ReadOnlySpan<MutationCommand> commands)
    {
        var plans = new Dictionary<ulong, ReplayPlan>();
        foreach (var command in commands)
        {
            if (plans.ContainsKey(command.ArchetypeKey))
            {
                continue;
            }

            var moduleId = (int)(command.ArchetypeKey >> 32);
            var localId = (int)(uint)command.ArchetypeKey;
            plans.Add(command.ArchetypeKey, new(command.ArchetypeKey, localId, WorldState<TWorld>.GetModule(moduleId)));
        }

        return plans;
    }

    private static void ValidateAndPlan<TWorld>(ReadOnlySpan<MutationCommand> commands, Dictionary<ulong, ReplayPlan> plans)
    {
        foreach (var plan in plans.Values)
        {
            var state = plan.Module.GetMutationState<TWorld>(plan.LocalId);
            plan.RequiredCapacity = state.UsedLength;
            plan.AvailableFreeSlots = state.FreeSlotCount;
            plan.RequiredFreeSlotCapacity = state.FreeSlotCount;
        }

        var destroys = new HashSet<(ulong ArchetypeKey, int Slot, uint Generation)>();
        foreach (var command in commands)
        {
            var plan = plans[command.ArchetypeKey];
            if (command.Operation == MutationOperation.Destroy)
            {
                if (!destroys.Add((command.ArchetypeKey, command.Slot, command.Generation)) || !plan.Module.IsAlive<TWorld>(plan.LocalId, command.Slot, command.Generation))
                {
                    throw new InvalidEntityException();
                }

                if (command.Generation != uint.MaxValue)
                {
                    plan.AvailableFreeSlots = checked(plan.AvailableFreeSlots + 1);
                    plan.RequiredFreeSlotCapacity = Math.Max(plan.RequiredFreeSlotCapacity, plan.AvailableFreeSlots);
                }
            }
            else if (plan.AvailableFreeSlots != 0)
            {
                plan.AvailableFreeSlots--;
            }
            else
            {
                plan.RequiredCapacity = checked(plan.RequiredCapacity + 1);
            }
        }
    }

    private static int CountTrackedSpawns(ReadOnlySpan<MutationCommand> commands)
    {
        var count = 0;
        foreach (var command in commands)
        {
            if (command.Operation == MutationOperation.Spawn && command.PendingId != 0)
            {
                count++;
            }
        }

        return count;
    }

    private static void Apply<TWorld>(ReadOnlySpan<MutationCommand> commands, Dictionary<ulong, ReplayPlan> plans, Span<PendingPublication> pendingPublications)
    {
        var publicationIndex = 0;
        foreach (var command in commands)
        {
            var plan = plans[command.ArchetypeKey];
            if (command.Operation == MutationOperation.Destroy)
            {
                plan.Module.Destroy<TWorld>(plan.LocalId, command.Slot, command.Generation);
                continue;
            }

            var entity = plan.Module.Spawn<TWorld>(plan.LocalId);
            if (command.PendingId != 0)
            {
                pendingPublications[publicationIndex++] = new(command.PendingId, new(command.ArchetypeKey, entity.Slot, entity.Generation));
            }
        }
    }

    private sealed class ReplayPlan
    {
        internal ReplayPlan(ulong key, int localId, SchemaModule module)
        {
            Key = key;
            LocalId = localId;
            Module = module;
        }

        internal int AvailableFreeSlots { get; set; }

        internal ulong Key { get; }

        internal int LocalId { get; }

        internal SchemaModule Module { get; }

        internal PreparedArchetypeStorage? Prepared { get; set; }

        internal int RequiredCapacity { get; set; }

        internal int RequiredFreeSlotCapacity { get; set; }
    }
}

internal readonly record struct PendingResult(ulong ArchetypeKey, int Slot, uint Generation);

internal readonly record struct PendingPublication(long PendingId, PendingResult Result);
