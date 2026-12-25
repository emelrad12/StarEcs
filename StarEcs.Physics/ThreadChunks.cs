namespace StarEcs.Physics;

/// <summary>A fixed-size piece of a list that one thread at a time appends to.</summary>
internal interface IThreadChunk<TSelf> where TSelf : class, IThreadChunk<TSelf>
{
    int Count { get; set; }

    static abstract TSelf Create(int capacity);
}

/// <summary>
/// Fixed-size chunks that the threads of a step call fill without locking. Each thread fills a chunk of its own and takes a fresh one from the pool when it is
/// full; every step call frees them all again. The pool keeps a spare chunk for every thread that might join, so which threads do the work, and how it is
/// shared out, does not change what is allocated: a step call allocates only when it finds more than any call before it.
/// </summary>
internal sealed class ThreadChunks<TChunk> where TChunk : class, IThreadChunk<TChunk>
{
    /// <summary>The items a chunk holds.</summary>
    internal const int ChunkSize = 256;

    private static long s_calls;

    /// <summary>The call whose chunk the thread is filling, and that chunk's index in the pool.</summary>
    [ThreadStatic]
    private static long t_call;

    [ThreadStatic]
    private static int t_chunk;

    private readonly Lock _gate = new();
    private TChunk[] _chunks = [];
    private int _used;
    private long _call;

    /// <summary>The chunks taken in this call, in the order they were taken. Read them only while no thread is adding.</summary>
    internal ReadOnlySpan<TChunk> Used => _chunks.AsSpan(0, _used);

    /// <summary>The number of chunks the pool holds.</summary>
    internal int Capacity => _chunks.Length;

    /// <summary>The chunk the calling thread adds to, with room for at least one more item.</summary>
    internal TChunk Current
    {
        get
        {
            TChunk chunk = t_call == _call ? Volatile.Read(ref _chunks)[t_chunk] : Take();
            return chunk.Count == ChunkSize ? Take() : chunk;
        }
    }

    /// <summary>Starts a step call: every chunk is free and empty again.</summary>
    internal void Reset()
    {
        foreach (TChunk chunk in Used) chunk.Count = 0;
        _used = 0;
        _call = Interlocked.Increment(ref s_calls);
    }

    private TChunk Take()
    {
        int index = Interlocked.Increment(ref _used) - 1;
        TChunk[] chunks = Volatile.Read(ref _chunks);
        TChunk chunk = index < chunks.Length ? chunks[index] : Grow(index);
        (t_call, t_chunk) = (_call, index);
        return chunk;
    }

    /// <summary>
    /// Makes room for chunk <paramref name="index"/>, and for a spare chunk beyond it for every thread that might yet join, so a later call that finds no more
    /// than this one never grows the pool again however its work is shared out.
    /// </summary>
    private TChunk Grow(int index)
    {
        lock (_gate)
        {
            TChunk[] chunks = _chunks;
            if (index < chunks.Length) return chunks[index];

            var grown = new TChunk[Math.Max(chunks.Length * 2, index + Environment.ProcessorCount + 2)];
            chunks.CopyTo(grown, 0);
            for (int added = chunks.Length; added < grown.Length; added++) grown[added] = TChunk.Create(ChunkSize);
            Volatile.Write(ref _chunks, grown);
            return grown[index];
        }
    }
}
