using System.Runtime.CompilerServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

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
    internal bool TryEnqueue(DirectWorkItem item, out int acceptedWorkerIndex)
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
