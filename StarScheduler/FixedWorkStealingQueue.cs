using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerInternals;

/// <summary>
/// A fixed-capacity Chase-Lev deque. Its owner alone pushes and pops at the
/// bottom; any number of other threads may steal from the top.
/// </summary>
internal sealed unsafe class FixedWorkStealingQueue : IDisposable
{
    private const int CacheLineSizeInBytes = 64;

    private readonly int _capacity;
    private readonly int _indexMask;
    private QueuePositions* _positions;
    private QueuedJob* _jobs;

    internal FixedWorkStealingQueue(int capacity)
    {
        ValidateCapacity(capacity);

        _capacity = capacity;
        _indexMask = capacity - 1;
        _positions = (QueuePositions*)NativeMemory.AlignedAlloc((nuint)sizeof(QueuePositions), CacheLineSizeInBytes);
        var jobBytes = checked((nuint)sizeof(QueuedJob) * (nuint)capacity);
        _jobs = (QueuedJob*)NativeMemory.AlignedAlloc(jobBytes, CacheLineSizeInBytes);

        if (_positions == null || _jobs == null)
        {
            ReleaseStorage();
            throw new OutOfMemoryException("Could not allocate a worker job queue.");
        }

        NativeMemory.Clear(_positions, (nuint)sizeof(QueuePositions));
        NativeMemory.Clear(_jobs, jobBytes);
    }

    internal int Capacity => _capacity;

    internal bool HasCapacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var bottom = Volatile.Read(ref _positions->Bottom);
            var cachedTop = _positions->CachedTop;

            if (bottom - cachedTop < _capacity)
            {
                return true;
            }

            cachedTop = Interlocked.Read(ref _positions->Top);
            _positions->CachedTop = cachedTop;
            return bottom - cachedTop < _capacity;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryPushBottom(QueuedJob job)
    {
        var bottom = Volatile.Read(ref _positions->Bottom);
        var cachedTop = _positions->CachedTop;

        if (bottom - cachedTop >= _capacity)
        {
            cachedTop = Interlocked.Read(ref _positions->Top);
            _positions->CachedTop = cachedTop;

            if (bottom - cachedTop >= _capacity)
            {
                return false;
            }
        }

        _jobs[bottom & _indexMask] = job;
        Volatile.Write(ref _positions->Bottom, bottom + 1);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryPopBottom(out QueuedJob job)
    {
        var bottom = Volatile.Read(ref _positions->Bottom) - 1;
        Volatile.Write(ref _positions->Bottom, bottom);

        var top = Interlocked.Read(ref _positions->Top);
        var size = bottom - top;

        if (size < 0)
        {
            Volatile.Write(ref _positions->Bottom, top);
            job = default;
            return false;
        }

        job = _jobs[bottom & _indexMask];
        if (size > 0)
        {
            return true;
        }

        if (Interlocked.CompareExchange(ref _positions->Top, top + 1, top) != top)
        {
            Volatile.Write(ref _positions->Bottom, top + 1);
            job = default;
            return false;
        }

        Volatile.Write(ref _positions->Bottom, top + 1);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TrySteal(out QueuedJob job)
    {
        var top = Interlocked.Read(ref _positions->Top);
        var bottom = Volatile.Read(ref _positions->Bottom);

        if (bottom - top <= 0)
        {
            job = default;
            return false;
        }

        job = _jobs[top & _indexMask];
        if (Interlocked.CompareExchange(ref _positions->Top, top + 1, top) == top)
        {
            return true;
        }

        job = default;
        return false;
    }

    public void Dispose()
    {
        ReleaseStorage();
        GC.SuppressFinalize(this);
    }

    ~FixedWorkStealingQueue()
    {
        ReleaseStorage();
    }

    private static void ValidateCapacity(int capacity)
    {
        if (capacity < 2 || (capacity & (capacity - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Queue capacity must be a power of two greater than or equal to two.");
        }
    }

    private void ReleaseStorage()
    {
        var positions = _positions;
        var jobs = _jobs;
        _positions = null;
        _jobs = null;

        if (positions != null)
        {
            NativeMemory.AlignedFree(positions);
        }

        if (jobs != null)
        {
            NativeMemory.AlignedFree(jobs);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = CacheLineSizeInBytes * 2)]
    private struct QueuePositions
    {
        [FieldOffset(0)]
        public long Top;

        [FieldOffset(CacheLineSizeInBytes)]
        public long Bottom;

        [FieldOffset(CacheLineSizeInBytes + sizeof(long))]
        public long CachedTop;
    }
}
