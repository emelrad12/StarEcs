using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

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
    internal bool TryDequeue(out DirectWorkItem item)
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
