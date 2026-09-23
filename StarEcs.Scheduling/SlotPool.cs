using System.Runtime.CompilerServices;

namespace StarEcs.Scheduling;

internal static class SlotPool<T> where T : struct
{
    private const int BlockSize = 256;
    private static readonly Lock Sync = new();
    private static readonly Stack<int> Free = new();
    private static T[][] _blocks = [];
    private static int _count;

    internal static int Rent()
    {
        // ponytail: one rent/return lock per stored type; shard only if submission contention is measured.
        lock (Sync)
        {
            if (Free.TryPop(out var index))
            {
                return index;
            }

            index = _count;
            var nextCount = checked(index + 1);
            Free.EnsureCapacity(nextCount);
            if (index % BlockSize == 0)
            {
                Volatile.Write(ref _blocks, [.. _blocks, new T[BlockSize]]);
            }

            _count = nextCount;
            return index;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref T Get(int index) => ref Volatile.Read(ref _blocks)[index / BlockSize][index % BlockSize];

    // The owner clears references before return; metadata such as a slot's generation may persist across rentals.
    internal static void Return(int index)
    {
        lock (Sync)
        {
            Free.Push(index);
        }
    }
}
