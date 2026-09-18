using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Scheduling;

internal sealed unsafe class DirectMailboxStorage : IDisposable
{
    internal const int DefaultCapacity = 8;
    internal const int CacheLineSizeInBytes = 64;

    private readonly nuint _allocationSizeInBytes;
    private DirectJobSlot* _storage;

    internal DirectMailboxStorage(int workerCount, int queueCapacity = DefaultCapacity)
    {
        if (workerCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount), workerCount, "Worker count must be positive.");
        }

        if (queueCapacity <= 0 || !BitOperations.IsPow2((uint)queueCapacity))
        {
            throw new ArgumentOutOfRangeException(nameof(queueCapacity), queueCapacity, "Queue capacity must be a positive power of two.");
        }

        WorkerCount = workerCount;
        QueueCapacity = queueCapacity;
        WorkerStrideInBytes = AlignUpToCacheLine(checked((nuint)queueCapacity * (nuint)sizeof(DirectJobSlot)));
        _allocationSizeInBytes = checked((nuint)workerCount * WorkerStrideInBytes);
        _storage = (DirectJobSlot*)NativeMemory.AlignedAlloc(_allocationSizeInBytes, CacheLineSizeInBytes);
        if (_storage == null)
        {
            throw new OutOfMemoryException($"Could not allocate {_allocationSizeInBytes} bytes for direct worker mailboxes.");
        }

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

    internal nuint StartAddress => (nuint)_slots;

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

[StructLayout(LayoutKind.Explicit, Size = 40)]
internal unsafe struct DirectJobSlot
{
    [FieldOffset(0)]
    private int _start;

    [FieldOffset(4)]
    private int _end;

    [FieldOffset(8)]
    private nint _execute;

    [FieldOffset(16)]
    private nint _context;

    [FieldOffset(24)]
    private int* _remainingJobs;

    [FieldOffset(32)]
    private int _stealPollInterval;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryPublish(SchedulerWorkItem item)
    {
        if (Volatile.Read(ref _execute) != 0)
        {
            return false;
        }

        _start = item.Start;
        _end = item.End;
        _context = item.Context;
        _remainingJobs = item.RemainingJobs;
        _stealPollInterval = item.StealPollInterval;
        Volatile.Write(ref _execute, (nint)item.ExecutePointer);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryTake(out SchedulerWorkItem item)
    {
        var execute = Volatile.Read(ref _execute);
        if (execute == 0)
        {
            item = default;
            return false;
        }

        item = new(
            _start,
            _end,
            (delegate* managed<int, int, nint, void>)execute,
            _context,
            _remainingJobs,
            _stealPollInterval);
        Volatile.Write(ref _execute, 0);
        return true;
    }
}

internal sealed unsafe class DirectRoundRobinDispatcher
{
    private readonly DirectJobSlot* _firstSlot;
    private readonly int _queueCapacityMask;
    private readonly int _workerCount;
    private readonly nuint _workerStrideInBytes;
    private DirectJobSlot* _nextSlot;
    private int _nextSlotOffset;
    private int _nextWorkerIndex;

    internal DirectRoundRobinDispatcher(DirectMailboxStorage storage)
    {
        _firstSlot = storage.FirstSlot;
        _nextSlot = _firstSlot;
        _queueCapacityMask = storage.QueueCapacity - 1;
        _workerCount = storage.WorkerCount;
        _workerStrideInBytes = storage.WorkerStrideInBytes;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryEnqueue(SchedulerWorkItem item, out int acceptedWorkerIndex)
    {
        var slot = _nextSlot;
        var workerIndex = _nextWorkerIndex;
        Advance(slot, workerIndex);

        if (!slot->TryPublish(item))
        {
            acceptedWorkerIndex = -1;
            return false;
        }

        acceptedWorkerIndex = workerIndex;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Advance(DirectJobSlot* currentSlot, int currentWorkerIndex)
    {
        var nextWorkerIndex = currentWorkerIndex + 1;
        if (nextWorkerIndex != _workerCount)
        {
            _nextWorkerIndex = nextWorkerIndex;
            _nextSlot = (DirectJobSlot*)((byte*)currentSlot + _workerStrideInBytes);
            return;
        }

        _nextWorkerIndex = 0;
        _nextSlotOffset = (_nextSlotOffset + 1) & _queueCapacityMask;
        _nextSlot = _firstSlot + _nextSlotOffset;
    }
}
