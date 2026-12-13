using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Scheduling;

/// <summary>
/// A fixed-capacity pool of slots for one type, with no lock (lock-free job completion spec C2, D7, D15, D17). Free indices sit in a lock-free ring that every
/// thread rents from and returns to. Slots are created in blocks of 256 on first use and published with a compare-exchange; a thread that loses the race drops
/// its block.
/// </summary>
internal static class SlotPool<T> where T : struct
{
    /// <summary>The most slots a pool holds; it never grows past this, because that many jobs in flight is a bug in the caller.</summary>
    internal const int Capacity = 4_096;

    private const int BlockShift = 8;
    private const int BlockSize = 1 << BlockShift;
    private static readonly T[]?[] Blocks = new T[Capacity / BlockSize][];
    private static readonly BoundedQueue<int> Free = CreateFreeIndices();

    /// <summary>Rents a free slot, or returns false when all <see cref="Capacity"/> slots are rented.</summary>
    internal static bool TryRent(out int index)
    {
        if (!Free.TryDequeue(out index))
        {
            return false;
        }

        if (Volatile.Read(ref Blocks[index >> BlockShift]) is null)
        {
            CreateBlock(index >> BlockShift);
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref T Get(int index) => ref Blocks[index >> BlockShift]![index & (BlockSize - 1)];

    // The owner clears references before return; metadata such as a slot's generation may persist across rentals.
    internal static void Return(int index)
    {
        // The ring holds every index, so it cannot really be full here. A refusal means a renter on another thread has claimed the cell this return needs
        // but has not finished taking its index out; that takes a few instructions unless the renter is preempted, so keep trying.
        var attempts = 0;
        while (!Free.TryEnqueue(index))
        {
            if (++attempts < 64)
            {
                X86Base.Pause();
            }
            else
            {
                Thread.Yield();
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateBlock(int block) => Interlocked.CompareExchange(ref Blocks[block], new T[BlockSize], null);

    private static BoundedQueue<int> CreateFreeIndices()
    {
        var free = new BoundedQueue<int>(Capacity);
        for (var index = 0; index < Capacity; index++)
        {
            free.TryEnqueue(index);
        }

        return free;
    }
}
