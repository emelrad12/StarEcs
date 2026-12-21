namespace StarEcs;

/// <summary>
/// A spawn of <typeparamref name="TArchetype"/> opened in a mutation buffer: stage its component values and tags, then <see cref="Commit()"/> it, and the
/// next replay of the buffer spawns it with them. <see cref="Dispose"/> without a commit records nothing. A <c>ref struct</c>, so it stays on the thread
/// that opened it, which is the one recording its values.
/// </summary>
/// <remarks>
/// It takes no slot, because a slot can only be taken during a structural operation and recording runs on any thread. Staged values are kept per thread,
/// in typed storage, so a value holding managed references is staged as it is. A staged value may hold handles to entities that exist; an entity still
/// pending in a buffer has none until its replay.
/// </remarks>
public readonly ref struct BufferedSpawn<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    private readonly CommandChunk? _chunk;
    private readonly int _index;
    private readonly uint _epoch;

    internal BufferedSpawn(CommandChunk chunk, int index)
    {
        _chunk = chunk;
        _index = index;
        _epoch = chunk.Epoch;
    }

    /// <summary>Stages <paramref name="value"/> for the spawned entity. A component staged twice keeps its last value. The analyzer proves membership.</summary>
    public void Set<TComponent>(in TComponent value) where TComponent : struct
    {
        var chunk = GetOpenChunk();
        var id = StagedComponents<TWorld, TArchetype, TComponent>.Id;
        chunk.AddWrite(_index, id, chunk.GetStore<StagedComponents<TWorld, TArchetype, TComponent>>(id).Add(value));
    }

    /// <summary>Stages <typeparamref name="TTag"/> as set on the spawned entity. The analyzer proves the archetype declares it.</summary>
    public void SetTag<TTag>() where TTag : struct
    {
        var chunk = GetOpenChunk();
        var id = StagedTags<TWorld, TArchetype, TTag>.Id;
        chunk.GetStore<StagedTags<TWorld, TArchetype, TTag>>(id);
        chunk.AddWrite(_index, id, 0);
    }

    /// <summary>Commits the spawn untracked: the next replay spawns it. A spawn already committed or disposed throws.</summary>
    public void Commit()
    {
        var chunk = GetOpenChunk();
        WorldState<TWorld>.ThrowIfInactive();
        chunk.Commands[_index] = chunk.Commands[_index].Committed(0);
    }

    /// <summary>Commits the spawn tracked: once the buffer has replayed, <paramref name="pending"/> resolves to the spawned entity.</summary>
    public void Commit(out PendingEntity<TWorld, TArchetype> pending)
    {
        var chunk = GetOpenChunk();
        var pendingId = WorldState<TWorld>.AllocatePendingId();
        chunk.Commands[_index] = chunk.Commands[_index].Committed(pendingId);
        pending = new(pendingId);
    }

    /// <summary>
    /// Abandons the spawn if it is still open: nothing is recorded, and its staged values are dropped at the next replay. After a commit, or once its buffer
    /// has replayed or been disposed, it does nothing.
    /// </summary>
    public void Dispose()
    {
        if (GetState() == State.Open) _chunk!.Commands[_index] = _chunk.Commands[_index].Abandoned();
    }

    private CommandChunk GetOpenChunk() => GetState() switch
    {
        State.Open => _chunk!,
        State.Taken => throw new InvalidOperationException("The buffered spawn's buffer was replayed or disposed while the spawn was open. Open the spawn again."),
        _ => throw new InvalidOperationException("The buffered spawn was already committed or disposed, or never opened."),
    };

    /// <summary>
    /// Whether the spawn is open, closed by a commit or a dispose, or lost because a replay or disposal took its chunk; a taken chunk may since have been
    /// reopened for other commands, which its epoch tells.
    /// </summary>
    private State GetState()
    {
        if (_chunk is not { } chunk) return State.Closed;
        if (chunk.Epoch != _epoch || Volatile.Read(ref chunk.Limit) == 0) return State.Taken;
        return chunk.Commands[_index].Operation == MutationOperation.OpenSpawn ? State.Open : State.Closed;
    }

    private enum State
    {
        Open,
        Closed,
        Taken,
    }
}
