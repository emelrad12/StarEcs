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

    /// <summary>Whether no chunk holds a command.</summary>
    internal bool IsEmpty
    {
        get
        {
            for (var chunk = Volatile.Read(ref _newest); chunk is not null; chunk = chunk.Previous)
            {
                if (chunk.Count != 0)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>Records the command in the calling thread's chunk for this list, starting one when the thread has none with room.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Append(in MutationCommand command)
    {
        var chunks = t_chunks;
        if (chunks is null || chunks[_slot] is not { } chunk || !ReferenceEquals(chunk.Owner, this) || chunk.Count >= chunk.Limit)
        {
            chunk = Start();
        }

        chunk.Commands[chunk.Count] = command;
        chunk.Count++;
    }

    /// <summary>
    /// Takes every chunk for a replay or a disposal and closes each to further commands, so a command recorded meanwhile, as a destructor's may be, starts a
    /// new chunk. Adds each chunk's commands to <paramref name="runs"/>, oldest chunk first, and returns the newest chunk taken, or null when there was none.
    /// </summary>
    internal CommandChunk? Take(List<ReadOnlyMemory<MutationCommand>>? runs = null)
    {
        var newest = Interlocked.Exchange(ref _newest, null);
        for (var chunk = newest; chunk is not null; chunk = chunk.Previous)
        {
            chunk.Close();
            runs?.Add(chunk.Recorded);
        }

        runs?.Reverse();
        return newest;
    }

    /// <summary>
    /// Puts back the chunks a replay took when it failed validation. Validation runs no user code and buffers exclude other operations during a replay, so
    /// nothing has been linked since the take.
    /// </summary>
    internal void PutBack(CommandChunk newest) => Volatile.Write(ref _newest, newest);

    /// <summary>Hands the chunks a replay or a disposal took back to the threads that recorded them, which reuse them.</summary>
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
            if (ReferenceEquals(observed, newest))
            {
                return chunks[_slot] = chunk;
            }

            newest = observed;
        }
    }
}

/// <summary>
/// Commands one thread recorded into one <see cref="MutationCommandList"/>. Only that thread appends to it and reuses it once released; a replay reads it
/// only while no thread records into its buffer, as buffers require.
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

    private bool _released;

    internal MutationCommandList? Owner { get; private set; }

    /// <summary>The chunk linked before this one in its list.</summary>
    internal CommandChunk? Previous { get; set; }

    /// <summary>Whether its list no longer holds the chunk, so the owner thread may reuse it.</summary>
    internal bool IsReleased => Volatile.Read(ref _released);

    /// <summary>The commands recorded, oldest first.</summary>
    internal ReadOnlyMemory<MutationCommand> Recorded => new(Commands, 0, Count);

    internal void Open(MutationCommandList owner)
    {
        Owner = owner;
        Count = 0;
        Limit = Capacity;
        _released = false;
    }

    /// <summary>Stops the owner thread recording into the chunk.</summary>
    internal void Close() => Volatile.Write(ref Limit, 0);

    internal void Release()
    {
        Previous = null;
        Volatile.Write(ref _released, true);
    }
}
