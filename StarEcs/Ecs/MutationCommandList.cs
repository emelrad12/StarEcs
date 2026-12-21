using System.Runtime.CompilerServices;

namespace StarEcs;

/// <summary>
/// A mutation buffer's commands, in chunks that each belong to the thread recording into them. Concurrent producers share nothing but the compare-exchange
/// that links a chunk when a thread starts one, so recording from a parallel query does not contend. Each thread's commands stay in the order it recorded
/// them; chunks replay in the order they were linked, so commands from different threads interleave chunk by chunk. Nothing here takes a lock.
/// </summary>
internal sealed class MutationCommandList
{
    private const int SlotCount = 8;

    private static int _lastSlot = -1;

    // Each thread's open chunks, one per slot. A list takes the next slot when it is created, so up to eight lists a thread records into in turn keep
    // their own chunks; two lists sharing a slot each start a new chunk when the thread switches between them.
    [ThreadStatic]
    private static CommandChunk?[]? t_chunks;

    private readonly int _slot = Interlocked.Increment(ref _lastSlot) & (SlotCount - 1);

    // The chunk linked last; each chunk points to the one linked before it.
    private CommandChunk? _newest;

    /// <summary>Whether no chunk holds a command that a replay would apply. A buffered spawn that was disposed without a commit is no command.</summary>
    internal bool IsEmpty
    {
        get
        {
            for (var chunk = Volatile.Read(ref _newest); chunk is not null; chunk = chunk.Previous)
                foreach (ref readonly var command in chunk.Recorded.Span)
                    if (command.Operation != MutationOperation.AbandonedSpawn) return false;
            return true;
        }
    }

    /// <summary>Records the command in the calling thread's chunk for this list, starting one when the thread has none with room.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Append(in MutationCommand command) => Append(command, out _);

    /// <summary>Records the command as <see cref="Append(in MutationCommand)"/> does, and returns the chunk that holds it with its index there.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal CommandChunk Append(in MutationCommand command, out int index)
    {
        var chunks = t_chunks;
        if (chunks is null || chunks[_slot] is not { } chunk || !ReferenceEquals(chunk.Owner, this) || chunk.Count >= chunk.Limit) chunk = Start();
        index = chunk.Count;
        chunk.Commands[index] = command;
        chunk.Count = index + 1;
        return chunk;
    }

    /// <summary>
    /// Takes every chunk for a replay or a disposal and closes each to further commands, so a command recorded meanwhile, as a destructor's may be, starts a
    /// new chunk. Adds each chunk to <paramref name="taken"/>, oldest first, and returns the newest chunk taken, or null when there was none.
    /// </summary>
    internal CommandChunk? Take(List<CommandChunk>? taken = null)
    {
        var newest = Interlocked.Exchange(ref _newest, null);
        for (var chunk = newest; chunk is not null; chunk = chunk.Previous)
        {
            chunk.Close();
            taken?.Add(chunk);
        }

        taken?.Reverse();
        return newest;
    }

    /// <summary>Closes every chunk to further commands without taking it, so its commands stay where they are and a buffered spawn open in it is closed.</summary>
    internal void Close()
    {
        for (var chunk = Volatile.Read(ref _newest); chunk is not null; chunk = chunk.Previous) chunk.Close();
    }

    /// <summary>
    /// Hands the chunks a replay or a disposal took back to the threads that recorded them, which reuse them. Their staged values are cleared first, so a
    /// managed reference staged in one is not kept alive.
    /// </summary>
    internal static void Release(CommandChunk? newest)
    {
        while (newest is not null)
        {
            var previous = newest.Previous;
            newest.Release();
            newest = previous;
        }
    }

    /// <summary>Puts a chunk for this list in the calling thread's slot, reusing the chunk there once its list has released it, and links it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private CommandChunk Start()
    {
        var chunks = t_chunks ??= new CommandChunk?[SlotCount];
        var chunk = chunks[_slot] is { IsReleased: true } released ? released : new CommandChunk();
        chunk.Open(this);
        var newest = Volatile.Read(ref _newest);
        while (true)
        {
            chunk.Previous = newest;
            var observed = Interlocked.CompareExchange(ref _newest, chunk, newest);
            if (ReferenceEquals(observed, newest)) return chunks[_slot] = chunk;
            newest = observed;
        }
    }
}

/// <summary>
/// Commands one thread recorded into one <see cref="MutationCommandList"/>, with the component values and tags its buffered spawns staged. Only that thread
/// appends to it and reuses it once released; a replay reads it only while no thread records into its buffer, as buffers require.
/// </summary>
internal sealed class CommandChunk
{
    /// <summary>The commands a chunk holds: 2,048 of 24 bytes stay below the large object heap's 85,000-byte threshold.</summary>
    internal const int Capacity = 2_048;

    internal readonly MutationCommand[] Commands = new MutationCommand[Capacity];

    /// <summary>The commands recorded so far.</summary>
    internal int Count;

    /// <summary>The count the owner thread may record up to: the capacity while the chunk is open, 0 once a replay or a disposal has taken it.</summary>
    internal int Limit;

    /// <summary>The staged writes of the chunk's buffered spawns. Each spawn's writes form a list, linked through <see cref="StagedWrite.Next"/>.</summary>
    internal StagedWrite[] Writes = [];

    internal int WriteCount;

    /// <summary>The typed stores of the staged values, indexed by each store type's dense id; created on first use and kept for reuse.</summary>
    internal StagedStore?[] Stores = [];

    private bool _released;

    internal MutationCommandList? Owner { get; private set; }

    /// <summary>The chunk linked before this one in its list.</summary>
    internal CommandChunk? Previous { get; set; }

    /// <summary>Counts the chunk's openings, so a buffered spawn can tell its chunk was taken and reused while it was open.</summary>
    internal uint Epoch { get; private set; }

    /// <summary>Whether its list no longer holds the chunk, so the owner thread may reuse it.</summary>
    internal bool IsReleased => Volatile.Read(ref _released);

    /// <summary>The commands recorded, oldest first.</summary>
    internal ReadOnlyMemory<MutationCommand> Recorded => new(Commands, 0, Count);

    internal void Open(MutationCommandList owner)
    {
        Owner = owner;
        Count = 0;
        Limit = Capacity;
        Epoch++;
        _released = false;
    }

    /// <summary>Stops the owner thread recording into the chunk.</summary>
    internal void Close() => Volatile.Write(ref Limit, 0);

    internal void Release()
    {
        Previous = null;
        WriteCount = 0;
        foreach (var store in Stores) store?.Clear();
        Volatile.Write(ref _released, true);
    }

    /// <summary>Adds a staged write to the spawn command at <paramref name="command"/>, after its earlier writes, so a replay applies them in order.</summary>
    internal void AddWrite(int command, int store, int value)
    {
        if (WriteCount == Writes.Length) Array.Resize(ref Writes, Math.Max(16, WriteCount * 2));
        var write = WriteCount++;
        Writes[write] = new StagedWrite(store, value);
        ref var spawn = ref Commands[command];
        if (spawn.FirstWrite < 0) spawn = spawn.WithWrites(write, write);
        else
        {
            Writes[spawn.LastWrite].Next = write;
            spawn = spawn.WithWrites(spawn.FirstWrite, write);
        }
    }

    /// <summary>The chunk's store for <typeparamref name="TStore"/>, created on first use.</summary>
    internal TStore GetStore<TStore>(int id) where TStore : StagedStore, new()
    {
        if (id >= Stores.Length) Array.Resize(ref Stores, Math.Max(id + 1, Stores.Length * 2));
        return (TStore)(Stores[id] ??= new TStore());
    }
}

/// <summary>One staged write of a buffered spawn: the store that holds it, the value's index there, and the spawn's next write, or -1.</summary>
internal struct StagedWrite(int store, int value)
{
    internal readonly int Store = store;
    internal readonly int Value = value;
    internal int Next = -1;
}

/// <summary>
/// One chunk's staged values of one component, or staged sets of one tag, for one archetype in one world. Values are kept in typed arrays, so nothing is
/// boxed, and a value holding managed references is staged as it is.
/// </summary>
internal abstract class StagedStore
{
    private static int _lastId = -1;

    /// <summary>A dense id for a new kind of store, which indexes <see cref="CommandChunk.Stores"/>.</summary>
    protected static int NextId() => Interlocked.Increment(ref _lastId);

    /// <summary>Applies staged value <paramref name="value"/> to the entity in <paramref name="slot"/>.</summary>
    internal abstract void Apply(int value, int slot, uint generation);

    /// <summary>Drops every staged value, keeping the storage for reuse.</summary>
    internal abstract void Clear();
}

internal sealed class StagedComponents<TWorld, TArchetype, TComponent> : StagedStore where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TComponent : struct
{
    internal static readonly int Id = NextId();

    private TComponent[] _values = [];
    private int _count;

    internal int Add(in TComponent value)
    {
        if (_count == _values.Length) Array.Resize(ref _values, Math.Max(16, _count * 2));
        _values[_count] = value;
        return _count++;
    }

    internal override void Apply(int value, int slot, uint generation) => new Entity<TWorld, TArchetype>(slot, generation).Set(_values[value]);

    internal override void Clear()
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<TComponent>()) Array.Clear(_values, 0, _count);
        _count = 0;
    }
}

internal sealed class StagedTags<TWorld, TArchetype, TTag> : StagedStore where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TTag : struct
{
    internal static readonly int Id = NextId();

    internal override void Apply(int value, int slot, uint generation) => new Entity<TWorld, TArchetype>(slot, generation).SetTag<TTag>();

    internal override void Clear()
    {
    }
}
