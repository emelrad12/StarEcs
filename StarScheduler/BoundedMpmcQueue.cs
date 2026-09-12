using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerInternals;

/// <summary>
/// A bounded multi-producer/multi-consumer ring based on per-slot sequences.
/// Storage is allocated once and queue operations never allocate or block.
/// </summary>
internal sealed unsafe class BoundedMpmcQueue : IDisposable
{
    private const int CacheLineSizeInBytes = 64;

    private readonly int _capacity;
    private readonly int _indexMask;
    private QueuePositions* _positions;
    private QueueSlot* _slots;

    internal BoundedMpmcQueue(int capacity)
    {
        ValidateCapacity(capacity);

        _capacity = capacity;
        _indexMask = capacity - 1;
        _positions = (QueuePositions*)NativeMemory.AlignedAlloc((nuint)sizeof(QueuePositions), CacheLineSizeInBytes);

        var slotBytes = checked((nuint)(sizeof(QueueSlot) * capacity));
        var allocationBytes = AlignUp(slotBytes, CacheLineSizeInBytes);
        _slots = (QueueSlot*)NativeMemory.AlignedAlloc(allocationBytes, CacheLineSizeInBytes);

        if (_positions == null || _slots == null)
        {
            ReleaseStorage();
            throw new OutOfMemoryException("Could not allocate the incoming job queue.");
        }

        NativeMemory.Clear(_positions, (nuint)sizeof(QueuePositions));
        NativeMemory.Clear(_slots, allocationBytes);

        for (var index = 0; index < capacity; index++)
        {
            _slots[index].Sequence = index;
        }
    }

    internal int Capacity => _capacity;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryEnqueue(QueuedJob job)
    {
        var position = Volatile.Read(ref _positions->EnqueuePosition);
        QueueSlot* slot;

        while (true)
        {
            slot = &_slots[position & _indexMask];
            var sequence = Volatile.Read(ref slot->Sequence);
            var difference = sequence - position;

            if (difference == 0)
            {
                if (Interlocked.CompareExchange(ref _positions->EnqueuePosition, position + 1, position) == position)
                {
                    break;
                }
            }
            else if (difference < 0)
            {
                return false;
            }

            position = Volatile.Read(ref _positions->EnqueuePosition);
        }

        slot->Job = job;
        Volatile.Write(ref slot->Sequence, position + 1);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryDequeue(out QueuedJob job)
    {
        var position = Volatile.Read(ref _positions->DequeuePosition);
        QueueSlot* slot;

        while (true)
        {
            slot = &_slots[position & _indexMask];
            var sequence = Volatile.Read(ref slot->Sequence);
            var difference = sequence - (position + 1);

            if (difference == 0)
            {
                if (Interlocked.CompareExchange(ref _positions->DequeuePosition, position + 1, position) == position)
                {
                    break;
                }
            }
            else if (difference < 0)
            {
                job = default;
                return false;
            }

            position = Volatile.Read(ref _positions->DequeuePosition);
        }

        job = slot->Job;
        Volatile.Write(ref slot->Sequence, position + _capacity);
        return true;
    }

    public void Dispose()
    {
        ReleaseStorage();
        GC.SuppressFinalize(this);
    }

    ~BoundedMpmcQueue()
    {
        ReleaseStorage();
    }

    private static nuint AlignUp(nuint value, nuint alignment)
    {
        return (value + alignment - 1) & ~(alignment - 1);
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
        var slots = _slots;
        _positions = null;
        _slots = null;

        if (positions != null)
        {
            NativeMemory.AlignedFree(positions);
        }

        if (slots != null)
        {
            NativeMemory.AlignedFree(slots);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = CacheLineSizeInBytes * 2)]
    private struct QueuePositions
    {
        [FieldOffset(0)]
        public long EnqueuePosition;

        [FieldOffset(CacheLineSizeInBytes)]
        public long DequeuePosition;
    }

    [StructLayout(LayoutKind.Explicit, Size = sizeof(long) + 32)]
    private struct QueueSlot
    {
        [FieldOffset(0)]
        public long Sequence;

        [FieldOffset(sizeof(long))]
        public QueuedJob Job;
    }
}
