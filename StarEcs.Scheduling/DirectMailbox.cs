using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Scheduling;

internal sealed unsafe class DirectMailboxStorage : IDisposable
{
    /// <summary>The slots in each worker's mailbox; a power of two.</summary>
    internal const int Capacity = 8;
    internal const int CacheLineSizeInBytes = 64;

    private readonly nuint _allocationSizeInBytes;
    private DirectJobSlot* _storage;

    internal DirectMailboxStorage(int workerCount)
    {
        if (workerCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount), workerCount, "Worker count must be positive.");
        }

        WorkerCount = workerCount;
        QueueCapacity = Capacity;
        WorkerStrideInBytes = AlignUpToCacheLine(checked((nuint)Capacity * (nuint)sizeof(DirectJobSlot)));
        _allocationSizeInBytes = checked((nuint)workerCount * WorkerStrideInBytes);
        _storage = (DirectJobSlot*)NativeMemory.AlignedAlloc(_allocationSizeInBytes, CacheLineSizeInBytes);
        NativeMemory.Clear(_storage, _allocationSizeInBytes);
    }

    internal int WorkerCount { get; }

    internal int QueueCapacity { get; }

    internal nuint WorkerStrideInBytes { get; }

    internal DirectJobSlot* FirstSlot => _storage;

    internal DirectMailboxSlice GetWorkerSlice(int workerIndex)
    {
        if ((uint)workerIndex >= (uint)WorkerCount)
        {
            throw new ArgumentOutOfRangeException(nameof(workerIndex));
        }

        var workerStart = (DirectJobSlot*)((byte*)_storage + ((nuint)workerIndex * WorkerStrideInBytes));
        return new(workerStart, QueueCapacity);
    }

    public void Dispose()
    {
        ReleaseStorage();
        GC.SuppressFinalize(this);
    }

    ~DirectMailboxStorage()
    {
        ReleaseStorage();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static nuint AlignUpToCacheLine(nuint byteCount)
    {
        return checked((byteCount + CacheLineSizeInBytes - 1) & ~(nuint)(CacheLineSizeInBytes - 1));
    }

    private void ReleaseStorage()
    {
        var storage = _storage;
        _storage = null;

        if (storage != null)
        {
            NativeMemory.AlignedFree(storage);
        }
    }
}

internal unsafe struct DirectMailboxSlice
{
    private readonly int _capacity;
    private readonly int _indexMask;
    private readonly DirectJobSlot* _slots;
    private int _nextSlotIndex;

    internal DirectMailboxSlice(DirectJobSlot* slots, int capacity)
    {
        _slots = slots;
        _capacity = capacity;
        _indexMask = capacity - 1;
        _nextSlotIndex = 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryDequeue(out SchedulerWorkItem item)
    {
        var slotIndex = _nextSlotIndex;

        for (var scannedSlots = 0; scannedSlots < _capacity; scannedSlots++)
        {
            if (_slots[slotIndex].TryTake(out item))
            {
                _nextSlotIndex = (slotIndex + 1) & _indexMask;
                return true;
            }

            slotIndex = (slotIndex + 1) & _indexMask;
        }

        item = default;
        return false;
    }
}

/// <summary>
/// One mailbox slot. Only the producer thread publishes (<see cref="SchedulerEngine"/> sends to mailboxes only from it), and the slot's worker or that producer
/// takes the item by swapping its context, the job's id, back to zero (runtime weight hints spec C5). A job puts at most one range in a slot, so a context
/// names one publication and a stale claim cannot take a later one.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 40)]
internal unsafe struct DirectJobSlot
{
    [FieldOffset(0)]
    private int _start;

    [FieldOffset(4)]
    private int _end;

    [FieldOffset(8)]
    private nint _execute;

    /// <summary>The job's id while the slot holds one of its ranges; zero while it is empty. Job ids are never zero.</summary>
    [FieldOffset(16)]
    private nint _context;

    [FieldOffset(32)]
    private int _stealPollInterval;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryPublish(SchedulerWorkItem item)
    {
        if (Volatile.Read(ref _context) != 0)
        {
            return false;
        }

        _start = item.Start;
        _end = item.End;
        _execute = (nint)item.ExecutePointer;
        _stealPollInterval = item.StealPollInterval;
        Volatile.Write(ref _context, item.Context);
        return true;
    }

    /// <summary>Takes whatever range the slot holds; the slot's worker calls it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryTake(out SchedulerWorkItem item) => TryClaim(Volatile.Read(ref _context), out item);

    /// <summary>Takes the slot's range if it belongs to the job <paramref name="context"/> and nobody has taken it yet.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryClaim(nint context, out SchedulerWorkItem item)
    {
        // Read before the claim: once the context is zero, the producer may publish over these fields. Until then nobody writes them, so a successful
        // claim of this context means they are the ones published with it.
        if (context == 0 || Volatile.Read(ref _context) != context)
        {
            item = default;
            return false;
        }

        item = new(_start, _end, (delegate* managed<int, int, nint, void>)_execute, context, _stealPollInterval);
        if (Interlocked.CompareExchange(ref _context, 0, context) != context)
        {
            item = default;
            return false;
        }

        return true;
    }
}

/// <summary>
/// Hands the producer's ranges to the direct workers in turn, one slot further each time. Positions count every slot it has tried, so a job can find the
/// slots it published to again (runtime weight hints spec C5).
/// </summary>
internal sealed unsafe class DirectRoundRobinDispatcher
{
    private readonly DirectJobSlot* _firstSlot;
    private readonly int _positionCount;
    private readonly int _workerCount;
    private readonly nuint _workerStrideInBytes;

    internal DirectRoundRobinDispatcher(DirectMailboxStorage storage)
    {
        _firstSlot = storage.FirstSlot;
        _workerCount = storage.WorkerCount;
        _positionCount = storage.QueueCapacity * _workerCount;
        _workerStrideInBytes = storage.WorkerStrideInBytes;
    }

    /// <summary>The position <see cref="TryEnqueue"/> tries next.</summary>
    internal int NextPosition { get; private set; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryEnqueue(SchedulerWorkItem item, out int acceptedWorkerIndex)
    {
        var position = NextPosition;
        NextPosition = position + 1 == _positionCount ? 0 : position + 1;
        if (!SlotAt(position)->TryPublish(item))
        {
            acceptedWorkerIndex = -1;
            return false;
        }

        acceptedWorkerIndex = position % _workerCount;
        return true;
    }

    /// <summary>The slot <paramref name="offset"/> positions after <paramref name="first"/>: worker <c>position % workers</c>, slot <c>position / workers</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal DirectJobSlot* SlotAt(int first, int offset = 0)
    {
        var position = (first + offset) % _positionCount;
        return (DirectJobSlot*)((byte*)(_firstSlot + (position / _workerCount)) + ((nuint)(position % _workerCount) * _workerStrideInBytes));
    }
}
