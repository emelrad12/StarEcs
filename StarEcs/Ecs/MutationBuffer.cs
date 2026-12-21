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

    // The chunks a replay takes, oldest first; kept between replays so a replay allocates no list.
    private readonly List<CommandChunk> _runs = [];
    private int _worldLifetimeEnded;

    internal MutationBuffer()
    {
    }

    /// <summary>
    /// Opens a buffered spawn: stage its component values and tags, then commit it. The spawn keeps its place among this thread's commands from here, and a
    /// replay applies it only once it is committed.
    /// </summary>
    public BufferedSpawn<TWorld, TArchetype> Spawn<TArchetype>() where TArchetype : struct, IArchetype
    {
        ThrowIfDisposed();
        WorldState<TWorld>.ThrowIfInactive();
        var chunk = _commands.Append(MutationCommand.ForOpenSpawn(ArchetypeId<TArchetype>.Get()), out var index);
        return new(chunk, index);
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
    /// Applies every command in order. The chunks are taken and closed first, so a command that a destructor or hook records meanwhile waits for the next
    /// replay. A failure while applying, an invalid destroy, a spawn never committed or a spawn that fails validation included, propagates with the replay
    /// partly applied.
    /// </summary>
    public void Replay()
    {
        WorldState<TWorld>.ThrowIfInactive();
        ThrowIfDisposed();
        // Before the empty-buffer return, so a destructor's or hook's replay always throws (C5).
        WorldGuard<TWorld>.ThrowIfEntered();
        var taken = _commands.Take(_runs);
        if (taken is null) return;

        MutationReplay.Apply<TWorld>(CollectionsMarshal.AsSpan(_runs));
        _runs.Clear();
        MutationCommandList.Release(taken);
    }

    /// <summary>Disposes the buffer once. An empty buffer unregisters itself; one that still holds commands throws and discards nothing.</summary>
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

    /// <summary>Whether the buffer holds no command that a replay would apply.</summary>
    internal bool IsEmpty => _commands.IsEmpty;

    internal void ThrowIfNotEmpty()
    {
        if (!_commands.IsEmpty) throw new InvalidOperationException("A mutation buffer with pending commands cannot be disposed.");
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposal.IsConsumed, this);
        if (Volatile.Read(ref _worldLifetimeEnded) != 0) throw new InvalidOperationException($"Mutation buffer belongs to an earlier lifetime of world {typeof(TWorld)}.");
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

    /// <summary>A buffered spawn not yet committed. A replay that reaches one throws.</summary>
    OpenSpawn,
}

/// <summary>
/// One recorded command. A destroy names its entity by slot and generation. A spawn has no slot until replay, so those two fields hold the chunk indices of
/// its first and last staged writes instead, or -1 when it staged none.
/// </summary>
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

    /// <summary>A spawn's first staged write in its chunk, or -1.</summary>
    internal int FirstWrite => Slot;

    /// <summary>A spawn's last staged write in its chunk, or -1.</summary>
    internal int LastWrite => unchecked((int)Generation);

    internal static MutationCommand ForOpenSpawn(int archetypeId) => new(MutationOperation.OpenSpawn, archetypeId, -1, unchecked((uint)-1), 0);

    internal static MutationCommand ForDestroy(int archetypeId, int slot, uint generation) => new(MutationOperation.Destroy, archetypeId, slot, generation, 0);

    internal MutationCommand WithWrites(int first, int last) => new(Operation, ArchetypeId, first, unchecked((uint)last), PendingId);

    internal MutationCommand Committed(long pendingId) => new(MutationOperation.Spawn, ArchetypeId, Slot, Generation, pendingId);
}

internal static class MutationReplay
{
    /// <summary>
    /// Applies the runs in order, each run's commands in order, growing storage as it goes, all under the world's guard. A spawn takes a slot, writes its
    /// staged values, is validated and becomes alive; a destroy checks its entity is alive, runs its destructors and frees it. Once every command has
    /// applied, the spawned entities' <c>OnSpawned</c> hooks run in command order, then the destroys destructors queued, and tracked spawns are published.
    /// An exception propagates, and nothing is undone.
    /// </summary>
    internal static void Apply<TWorld>(ReadOnlySpan<CommandChunk> runs) where TWorld : struct, IWorld
    {
        WorldGuard<TWorld>.Enter();
        List<PendingPublication>? publications = null;
        List<Entity<TWorld>>? spawned = null;
        foreach (var chunk in runs)
        {
            foreach (ref readonly var command in chunk.Recorded.Span)
            {
                if (command.Operation == MutationOperation.OpenSpawn)
                    throw new InvalidOperationException("A buffered spawn reached its replay without a commit. Commit every buffered spawn before its buffer replays.");

                var storage = WorldState<TWorld>.GetStorage(command.ArchetypeId);
                if (command.Operation == MutationOperation.Destroy)
                {
                    if (!storage.IsAlive(command.Slot, command.Generation)) throw new InvalidEntityException();
                    if (storage.Destructors.Length != 0)
                        Destruction<TWorld>.RunDestructors(storage, new Entity<TWorld>(command.ArchetypeId, command.Slot, command.Generation));
                    storage.DestroyDirect(command.Slot, command.Generation);
                    continue;
                }

                var (slot, generation) = storage.TakeSlot();
                for (var write = command.FirstWrite; write >= 0; write = chunk.Writes[write].Next)
                    chunk.Stores[chunk.Writes[write].Store]!.Apply(chunk.Writes[write].Value, slot, generation);

                var entity = new Entity<TWorld>(command.ArchetypeId, slot, generation);
                if (storage.Validators.Length != 0 && SpawnHooks<TWorld>.Validate(storage, entity) is { } failures) throw new SpawnValidationException(failures);
                storage.Activate(slot, generation);
                if (storage.Spawned.Length != 0) (spawned ??= []).Add(entity);
                if (command.PendingId != 0) (publications ??= []).Add(new(command.PendingId, new(command.ArchetypeId, slot, generation)));
            }
        }

        foreach (var entity in spawned ?? []) SpawnHooks<TWorld>.RunSpawned(WorldState<TWorld>.GetStorage(entity.ArchetypeId), entity);
        Destruction<TWorld>.Drain();
        if (publications is not null) WorldState<TWorld>.PublishPending(publications);
        Destruction<TWorld>.End();
    }
}

internal readonly record struct PendingResult(int ArchetypeId, int Slot, uint Generation);

internal readonly record struct PendingPublication(long PendingId, PendingResult Result);
