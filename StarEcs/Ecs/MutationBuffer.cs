using System.Collections.Concurrent;

namespace StarEcs;

/// <summary>
/// Accepts concurrent independent appends. The caller must exclude other buffer operations during replay or disposal
/// and coordinate replay with access to the affected archetypes.
/// </summary>
public sealed class MutationBuffer<TWorld> : IDisposable where TWorld : struct, IWorld
{
    private readonly ConcurrentQueue<MutationCommand> _commands = new();
    private readonly OneShotDisposal _disposal = new();
    private int _worldLifetimeEnded;

    internal MutationBuffer()
    {
    }

    internal int Count => _commands.Count;

    public void Spawn<TArchetype>() where TArchetype : struct, IArchetype
    {
        ThrowIfDisposed();
        WorldState<TWorld>.ThrowIfInactive();
        _commands.Enqueue(MutationCommand.ForSpawn(ArchetypeId<TArchetype>.Get(), 0));
    }

    public void Spawn<TArchetype>(out PendingEntity<TWorld, TArchetype> pending) where TArchetype : struct, IArchetype
    {
        ThrowIfDisposed();
        WorldState<TWorld>.ThrowIfInactive();
        var archetypeId = ArchetypeId<TArchetype>.Get();
        var pendingId = WorldState<TWorld>.AllocatePendingId();
        _commands.Enqueue(MutationCommand.ForSpawn(archetypeId, pendingId));
        pending = new(pendingId);
    }

    public void Destroy<TArchetype>(Entity<TWorld, TArchetype> entity) where TArchetype : struct, IArchetype
    {
        ThrowIfDisposed();
        WorldState<TWorld>.ThrowIfInactive();
        _commands.Enqueue(MutationCommand.ForDestroy(entity));
    }

    public void Replay()
    {
        WorldState<TWorld>.ThrowIfInactive();
        ThrowIfDisposed();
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
                throw new InvalidOperationException("The mutation buffer changed during replay.");
            }
        }
    }

    public void Dispose()
    {
        _disposal.Consume();
        ThrowIfNotEmpty();
        WorldState<TWorld>.UnregisterBuffer(this);
    }

    internal MutationCommand[] Snapshot() => _commands.ToArray();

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

public readonly struct PendingEntity<TArchetype> where TArchetype : struct, IArchetype
{
    private readonly long _id;

    internal PendingEntity(long id) => _id = id;

    internal long Id => _id;

    public Entity<TArchetype> Resolve()
    {
        var entity = WorldState<MainWorld>.ResolvePending(_id, ArchetypeId<TArchetype>.Get());
        return new(entity.Slot, entity.Generation);
    }
}

public readonly struct PendingEntity<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    private readonly long _id;

    internal PendingEntity(long id) => _id = id;

    internal long Id => _id;

    public Entity<TWorld, TArchetype> Resolve()
    {
        var entity = WorldState<TWorld>.ResolvePending(_id, ArchetypeId<TArchetype>.Get());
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
    internal readonly int ArchetypeId;
    internal readonly int Slot;
    internal readonly uint Generation;
    internal readonly long PendingId;

    internal MutationCommand(MutationOperation operation, int archetypeId, int slot, uint generation, long pendingId)
    {
        Operation = operation;
        ArchetypeId = archetypeId;
        Slot = slot;
        Generation = generation;
        PendingId = pendingId;
    }

    internal static MutationCommand ForSpawn(int archetypeId, long pendingId) => new(MutationOperation.Spawn, archetypeId, 0, 0, pendingId);

    internal static MutationCommand ForDestroy<TWorld, TArchetype>(Entity<TWorld, TArchetype> entity) where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        new(MutationOperation.Destroy, ArchetypeId<TArchetype>.Get(), entity.Slot, entity.Generation, 0);
}

internal static class MutationReplay
{
    internal static void Execute<TWorld>(ReadOnlySpan<MutationCommand> commands) where TWorld : struct, IWorld
    {
        if (commands.IsEmpty)
        {
            return;
        }

        var plans = CreatePlans<TWorld>(commands);
        ValidateAndPlan(commands, plans);
        foreach (var plan in plans.Values)
        {
            plan.Prepared = plan.Storage.Prepare(plan.RequiredCapacity, plan.RequiredFreeSlotCapacity);
        }

        var trackedCount = CountTrackedSpawns(commands);
        var pendingPublications = trackedCount == 0 ? Array.Empty<PendingPublication>() : new PendingPublication[trackedCount];
        WorldState<TWorld>.ReservePendingResults(trackedCount);
        try
        {
            foreach (var plan in plans.Values)
            {
                plan.Storage.Publish(plan.Prepared!);
            }

            Apply(commands, plans, pendingPublications);
            WorldState<TWorld>.PublishPending(pendingPublications);
        }
        finally
        {
            WorldState<TWorld>.ReleasePendingReservation(trackedCount);
        }
    }

    private static Dictionary<int, ReplayPlan<TWorld>> CreatePlans<TWorld>(ReadOnlySpan<MutationCommand> commands) where TWorld : struct, IWorld
    {
        var plans = new Dictionary<int, ReplayPlan<TWorld>>();
        foreach (var command in commands)
        {
            if (!plans.ContainsKey(command.ArchetypeId))
            {
                plans.Add(command.ArchetypeId, new(WorldState<TWorld>.GetStorage(command.ArchetypeId)));
            }
        }

        return plans;
    }

    private static void ValidateAndPlan<TWorld>(ReadOnlySpan<MutationCommand> commands, Dictionary<int, ReplayPlan<TWorld>> plans) where TWorld : struct, IWorld
    {
        foreach (var plan in plans.Values)
        {
            plan.RequiredCapacity = plan.Storage.UsedLength;
            plan.AvailableFreeSlots = plan.Storage.FreeSlotCount;
            plan.RequiredFreeSlotCapacity = plan.Storage.FreeSlotCount;
        }

        var destroys = new HashSet<(int ArchetypeId, int Slot, uint Generation)>();
        foreach (var command in commands)
        {
            var plan = plans[command.ArchetypeId];
            if (command.Operation == MutationOperation.Destroy)
            {
                if (!destroys.Add((command.ArchetypeId, command.Slot, command.Generation)) || !plan.Storage.IsAlive(command.Slot, command.Generation))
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

    private static void Apply<TWorld>(ReadOnlySpan<MutationCommand> commands, Dictionary<int, ReplayPlan<TWorld>> plans, Span<PendingPublication> pendingPublications) where TWorld : struct, IWorld
    {
        var publicationIndex = 0;
        foreach (var command in commands)
        {
            var plan = plans[command.ArchetypeId];
            if (command.Operation == MutationOperation.Destroy)
            {
                plan.Storage.DestroyPrepared(command.Slot, command.Generation);
                continue;
            }

            var (slot, generation) = plan.Storage.SpawnPrepared();
            if (command.PendingId != 0)
            {
                pendingPublications[publicationIndex++] = new(command.PendingId, new(command.ArchetypeId, slot, generation));
            }
        }
    }

    private sealed class ReplayPlan<TWorld>(ArchetypeStorage<TWorld> storage) where TWorld : struct, IWorld
    {
        internal int AvailableFreeSlots { get; set; }

        internal ArchetypeStorage<TWorld> Storage { get; } = storage;

        internal PreparedStorage? Prepared { get; set; }

        internal int RequiredCapacity { get; set; }

        internal int RequiredFreeSlotCapacity { get; set; }
    }
}

internal readonly record struct PendingResult(int ArchetypeId, int Slot, uint Generation);

internal readonly record struct PendingPublication(long PendingId, PendingResult Result);
