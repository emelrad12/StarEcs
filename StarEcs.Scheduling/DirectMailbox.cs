using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Scheduling;

/// <summary>
/// The mailboxes of the direct workers, one row of slots each. The producer hands its ranges to the workers in turn, one position further each time: position
/// <c>p</c> is worker <c>p % workers</c>, slot <c>p / workers</c>. Positions count every slot it has tried, so a job can find the slots it published to again.
/// </summary>
internal sealed unsafe class DirectMailboxes : IDisposable
{
    /// <summary>The slots in each worker's mailbox; a power of two.</summary>
    internal const int Capacity = 8;
    private const int CacheLineSizeInBytes = 64;

    private readonly int _positionCount;
    private readonly int _workerCount;
    private DirectJobSlot* _slots;

    internal DirectMailboxes(int workerCount)
    {
        _workerCount = workerCount;
        _positionCount = checked(Capacity * workerCount);
        var sizeInBytes = checked((nuint)workerCount * WorkerStrideInBytes);
        _slots = (DirectJobSlot*)NativeMemory.AlignedAlloc(sizeInBytes, CacheLineSizeInBytes);
        NativeMemory.Clear(_slots, sizeInBytes);
    }

    ~DirectMailboxes() => ReleaseSlots();

    /// <summary>The position <see cref="TryEnqueue"/> tries next.</summary>
    internal int NextPosition { get; private set; }

    /// <summary>The bytes from one worker's slots to the next's: whole cache lines, so workers share none.</summary>
    private static nuint WorkerStrideInBytes => ((nuint)(Capacity * sizeof(DirectJobSlot)) + CacheLineSizeInBytes - 1) & ~(nuint)(CacheLineSizeInBytes - 1);

    /// <summary>The mailbox that worker <paramref name="workerIndex"/> takes its ranges from.</summary>
    internal DirectMailboxSlice GetWorkerSlice(int workerIndex) => new(SlotAt(workerIndex));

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

    /// <summary>The slot <paramref name="offset"/> positions after <paramref name="first"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal DirectJobSlot* SlotAt(int first, int offset = 0)
    {
        var position = (first + offset) % _positionCount;
        return (DirectJobSlot*)((byte*)(_slots + (position / _workerCount)) + ((nuint)(position % _workerCount) * WorkerStrideInBytes));
    }

    public void Dispose()
    {
        ReleaseSlots();
        GC.SuppressFinalize(this);
    }

    private void ReleaseSlots()
    {
        NativeMemory.AlignedFree(_slots);
        _slots = null;
    }
}

/// <summary>One worker's mailbox, which it scans from the slot after the last one it took.</summary>
internal unsafe struct DirectMailboxSlice
{
    private const int IndexMask = DirectMailboxes.Capacity - 1;

    private readonly DirectJobSlot* _slots;
    private int _nextSlotIndex;

    internal DirectMailboxSlice(DirectJobSlot* slots) => _slots = slots;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryDequeue(out SchedulerWorkItem item)
    {
        var slotIndex = _nextSlotIndex;

        for (var scannedSlots = 0; scannedSlots < DirectMailboxes.Capacity; scannedSlots++)
        {
            if (_slots[slotIndex].TryTake(out item))
            {
                _nextSlotIndex = (slotIndex + 1) & IndexMask;
                return true;
            }

            slotIndex = (slotIndex + 1) & IndexMask;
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
        if (Volatile.Read(ref _context) != 0) return false;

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
