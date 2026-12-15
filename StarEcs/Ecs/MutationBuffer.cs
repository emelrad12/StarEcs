using System.Runtime.InteropServices;

namespace StarEcs;

/// <summary>
/// Accepts concurrent independent appends. Each thread records into chunks of its own, so producers in a parallel query do not contend; a thread's commands
/// replay in the order it recorded them, and commands from different threads in an unspecified order. The caller must exclude other buffer operations
/// during replay or disposal and coordinate replay with access to the affected archetypes.
/// </summary>
public sealed class MutationBuffer<TWorld> : IDisposable where TWorld : struct, IWorld
{
    private readonly MutationCommandList _commands = new();
    private readonly OneShotDisposal _disposal = new();

    // Each taken chunk's commands, oldest chunk first; kept between replays so a replay allocates no list.
    private readonly List<ReadOnlyMemory<MutationCommand>> _runs = [];
    private int _worldLifetimeEnded;

    internal MutationBuffer()
    {
    }

    public void Spawn<TArchetype>() where TArchetype : struct, IArchetype
    {
        ThrowIfDisposed();
        WorldState<TWorld>.ThrowIfInactive();
        _commands.Append(MutationCommand.ForSpawn(ArchetypeId<TArchetype>.Get(), 0));
    }

    public void Spawn<TArchetype>(out PendingEntity<TWorld, TArchetype> pending) where TArchetype : struct, IArchetype
    {
        ThrowIfDisposed();
        WorldState<TWorld>.ThrowIfInactive();
        var archetypeId = ArchetypeId<TArchetype>.Get();
        var pendingId = WorldState<TWorld>.AllocatePendingId();
        _commands.Append(MutationCommand.ForSpawn(archetypeId, pendingId));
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
        _commands.Append(MutationCommand.ForDestroy(archetypeId, slot, generation));
    }

    /// <summary>
    /// Applies every recorded command. The chunks are taken and closed first, so a command a destructor records meanwhile waits for the next replay. A
    /// replay that fails validation puts them back, keeping every command; a failure while applying is fatal and drops them.
    /// </summary>
    public void Replay()
    {
        WorldState<TWorld>.ThrowIfInactive();
        ThrowIfDisposed();
        // Before the empty-buffer return, so a destructor's replay always throws (C5).
        Destruction<TWorld>.ThrowIfRunning();
        var taken = _commands.Take(_runs);
        if (taken is null)
        {
            return;
        }

        try
        {
            bool runsDestructors;
            try
            {
                runsDestructors = MutationReplay.Validate<TWorld>(CollectionsMarshal.AsSpan(_runs));
            }
            catch
            {
                _commands.PutBack(taken);
                taken = null;
                throw;
            }

            MutationReplay.Apply<TWorld>(CollectionsMarshal.AsSpan(_runs), runsDestructors);
        }
        finally
        {
            _runs.Clear();
            MutationCommandList.Release(taken);
        }
    }

    public void Dispose()
    {
        _disposal.Consume();
        ThrowIfNotEmpty();
        WorldState<TWorld>.UnregisterBuffer(this);
    }

    /// <summary>
    /// Ends the buffer's world lifetime. Disposal checked that every buffer was empty, so anything left was recorded by destructors during disposal and
    /// is dropped, never replayed (P4).
    /// </summary>
    internal void InvalidateForWorldDisposal()
    {
        MutationCommandList.Release(_commands.Take());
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

    internal static MutationCommand ForDestroy(int archetypeId, int slot, uint generation) => new(MutationOperation.Destroy, archetypeId, slot, generation, 0);
}

internal static class MutationReplay
{
    /// <summary>
    /// Applies validated runs in order, each run's commands in order, through the direct operations, which grow storage as they go. Destroys queued by
    /// destructors run once every command has applied (P5). <paramref name="runsDestructors"/> is what <see cref="Validate{TWorld}"/> returned.
    /// </summary>
    internal static void Apply<TWorld>(ReadOnlySpan<ReadOnlyMemory<MutationCommand>> runs, bool runsDestructors) where TWorld : struct, IWorld
    {
        if (runsDestructors)
        {
            Destruction<TWorld>.Begin();
        }

        try
        {
            List<PendingPublication>? publications = null;
            foreach (var run in runs)
            {
                foreach (ref readonly var command in run.Span)
                {
                    var storage = WorldState<TWorld>.GetStorage(command.ArchetypeId);
                    if (command.Operation == MutationOperation.Destroy)
                    {
                        if (storage.Destructors.Length != 0)
                        {
                            Destruction<TWorld>.RunDestructors(storage, new Entity<TWorld>(command.ArchetypeId, command.Slot, command.Generation));
                        }

                        storage.DestroyDirect(command.Slot, command.Generation);
                        continue;
                    }

                    var (slot, generation) = storage.SpawnSlot();
                    if (command.PendingId != 0)
                    {
                        (publications ??= []).Add(new(command.PendingId, new(command.ArchetypeId, slot, generation)));
                    }
                }
            }

            if (publications is not null)
            {
                WorldState<TWorld>.PublishPending(publications);
            }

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
        }
    }

    /// <summary>
    /// Rejects a destroy of a dead entity or one the replay already destroys, before anything applies, so an invalid one fails the whole replay (core design,
    /// buffered destroys). Returns whether any destroy targets an archetype with destructors, so the replay must guard its world while they run.
    /// </summary>
    internal static bool Validate<TWorld>(ReadOnlySpan<ReadOnlyMemory<MutationCommand>> runs) where TWorld : struct, IWorld
    {
        var destroys = new HashSet<(int ArchetypeId, int Slot, uint Generation)>();
        var runsDestructors = false;
        foreach (var run in runs)
        {
            foreach (ref readonly var command in run.Span)
            {
                var storage = WorldState<TWorld>.GetStorage(command.ArchetypeId);
                if (command.Operation != MutationOperation.Destroy)
                {
                    continue;
                }

                if (!destroys.Add((command.ArchetypeId, command.Slot, command.Generation)) || !storage.IsAlive(command.Slot, command.Generation))
                {
                    throw new InvalidEntityException();
                }

                runsDestructors |= storage.Destructors.Length != 0;
            }
        }

        return runsDestructors;
    }
}

internal readonly record struct PendingResult(int ArchetypeId, int Slot, uint Generation);

internal readonly record struct PendingPublication(long PendingId, PendingResult Result);
