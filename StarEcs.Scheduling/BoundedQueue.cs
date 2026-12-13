using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Scheduling;

/// <summary>
/// A bounded, lock-free, multi-producer multi-consumer FIFO ring (lock-free job completion spec C2, C7). It never grows: a full queue refuses the item, and
/// the caller decides what to do instead.
/// </summary>
/// <remarks>
/// Each cell carries a sequence number that says whose turn it is: a producer may fill cell <c>p % capacity</c> when its sequence is <c>p</c>, and a consumer
/// may empty it when its sequence is <c>p + 1</c>. Producers and consumers each claim a position with one compare-exchange, so neither side takes a lock.
/// </remarks>
internal sealed class BoundedQueue<T>
{
    private readonly Cell[] _cells;
    private readonly long _mask;
    private PaddedQueuePosition _enqueue;
    private PaddedQueuePosition _dequeue;

    internal BoundedQueue(int capacity)
    {
        if (capacity <= 0 || !BitOperations.IsPow2(capacity))
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Capacity must be a positive power of two.");
        }

        _cells = new Cell[capacity];
        for (var index = 0; index < capacity; index++)
        {
            _cells[index].Sequence = index;
        }

        _mask = capacity - 1;
    }

    internal int Capacity => _cells.Length;

    /// <summary>Adds <paramref name="item"/> at the tail, or returns false when the queue is full.</summary>
    internal bool TryEnqueue(T item)
    {
        var position = Volatile.Read(ref _enqueue.Value);
        while (true)
        {
            ref var cell = ref _cells[(int)(position & _mask)];
            var turn = Volatile.Read(ref cell.Sequence) - position;
            if (turn == 0)
            {
                var observed = Interlocked.CompareExchange(ref _enqueue.Value, position + 1, position);
                if (observed == position)
                {
                    cell.Item = item;
                    Volatile.Write(ref cell.Sequence, position + 1);
                    return true;
                }

                position = observed;
            }
            else if (turn < 0)
            {
                return false;
            }
            else
            {
                position = Volatile.Read(ref _enqueue.Value);
            }
        }
    }

    /// <summary>Takes the item at the head, or returns false when the queue is empty.</summary>
    internal bool TryDequeue(out T item)
    {
        var position = Volatile.Read(ref _dequeue.Value);
        while (true)
        {
            ref var cell = ref _cells[(int)(position & _mask)];
            var turn = Volatile.Read(ref cell.Sequence) - (position + 1);
            if (turn == 0)
            {
                var observed = Interlocked.CompareExchange(ref _dequeue.Value, position + 1, position);
                if (observed == position)
                {
                    item = cell.Item;
                    if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                    {
                        cell.Item = default!;
                    }

                    Volatile.Write(ref cell.Sequence, position + _cells.Length);
                    return true;
                }

                position = observed;
            }
            else if (turn < 0)
            {
                item = default!;
                return false;
            }
            else
            {
                position = Volatile.Read(ref _dequeue.Value);
            }
        }
    }

    private struct Cell
    {
        internal long Sequence;
        internal T Item;
    }
}

/// <summary>A queue position on a cache line of its own, so producers and consumers do not share a line. Not nested: a type nested in a generic class is
/// generic, and a generic type cannot have an explicit layout.</summary>
[StructLayout(LayoutKind.Explicit, Size = 128)]
internal struct PaddedQueuePosition
{
    [FieldOffset(64)]
    internal long Value;
}
