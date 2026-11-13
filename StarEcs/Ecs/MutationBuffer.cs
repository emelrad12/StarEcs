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

    /// <summary>
    /// Records a destroy of a handle bound to this world; the compiler rejects another world's handle. A plain <see cref="Entity"/> is narrowed with
    /// <see cref="Entity.As{TWorld}"/> first.
    /// </summary>
    public void Destroy<TEntity>(in TEntity entity) where TEntity : struct, IEntity<TWorld> => Destroy(entity.ArchetypeId, entity.Slot, entity.Generation);

    /// <summary>Records a destroy of the entity with these runtime ids, for every handle and for the plain handle's runtime dispatch.</summary>
    internal void Destroy(int archetypeId, int slot, uint generation)
    {
        ThrowIfDisposed();
        WorldState<TWorld>.ThrowIfInactive();
        _commands.Enqueue(MutationCommand.ForDestroy(archetypeId, slot, generation));
    }

    public void Replay()
    {
        WorldState<TWorld>.ThrowIfInactive();
        ThrowIfDisposed();
        // Before the empty-buffer return, so a destructor's replay always throws (C5).
        Destruction<TWorld>.ThrowIfRunning();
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

    /// <summary>
    /// Ends the buffer's world lifetime. Disposal checked that every buffer was empty, so anything left was recorded by destructors during disposal and
    /// is dropped, never replayed (P4).
    /// </summary>
    internal void InvalidateForWorldDisposal()
    {
        _commands.Clear();
        Volatile.Write(ref _worldLifetimeEnded, 1);
    }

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

    internal static MutationCommand ForDestroy<TEntity>(in TEntity entity) where TEntity : struct, IEntity => ForDestroy(entity.ArchetypeId, entity.Slot, entity.Generation);

    internal static MutationCommand ForDestroy(int archetypeId, int slot, uint generation) => new(MutationOperation.Destroy, archetypeId, slot, generation, 0);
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
        var runsDestructors = RunsDestructors(commands, plans);
        WorldState<TWorld>.ReservePendingResults(trackedCount);
        try
        {
            foreach (var plan in plans.Values)
            {
                plan.Storage.Publish(plan.Prepared!);
            }

            if (runsDestructors)
            {
                Destruction<TWorld>.Begin();
            }

            Apply(commands, plans, pendingPublications);
            WorldState<TWorld>.PublishPending(pendingPublications);

            // Destroys queued by destructors run once every command has applied, growing free slots as direct destroys do (P5).
            if (runsDestructors)
            {
                Destruction<TWorld>.Drain();
            }
        }
        finally
        {
            if (runsDestructors)
            {
                Destruction<TWorld>.End();
            }

            WorldState<TWorld>.ReleasePendingReservation(trackedCount);
        }
    }

    /// <summary>Whether any destroy command targets an archetype with destructors, so the replay must guard its world while they run.</summary>
    private static bool RunsDestructors<TWorld>(ReadOnlySpan<MutationCommand> commands, Dictionary<int, ReplayPlan<TWorld>> plans) where TWorld : struct, IWorld
    {
        foreach (var command in commands)
        {
            if (command.Operation == MutationOperation.Destroy && plans[command.ArchetypeId].Storage.Destructors.Length != 0)
            {
                return true;
            }
        }

        return false;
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
                if (plan.Storage.Destructors.Length != 0)
                {
                    Destruction<TWorld>.RunDestructors(plan.Storage, new Entity<TWorld>(command.ArchetypeId, command.Slot, command.Generation));
                }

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
