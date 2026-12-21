using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Scheduling;

/// <summary>
/// One worker's live events (scheduler profiler spec D1): a single-producer ring that overwrites its oldest events, with a write sequence that counts every
/// event ever written. Readers copy without locking and discard whatever the writer may have overwritten while they copied.
/// </summary>
internal sealed class ProfilerEventRing
{
    private readonly ProfileEvent[] _slots;
    private readonly long _mask;
    private long _sequence;

    internal ProfilerEventRing(int capacity)
    {
        if (capacity <= 1 || !int.IsPow2(capacity))
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "The capacity must be a power of two above one.");
        }

        _slots = new ProfileEvent[capacity];
        _mask = capacity - 1;
    }

    internal int Capacity => _slots.Length;

    /// <summary>The number of events ever written.</summary>
    internal long Sequence => Volatile.Read(ref _sequence);

    /// <summary>Writes one event. Only the owning worker calls this.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Write(in ProfileEvent profileEvent)
    {
        var sequence = _sequence;
        _slots[sequence & _mask] = profileEvent;
        Volatile.Write(ref _sequence, sequence + 1);
    }

    /// <summary>
    /// Copies the events from sequence <paramref name="from"/> to the current sequence, which becomes <paramref name="next"/>. The writer may be writing the
    /// slot of the current sequence, which shares its slot with the event one capacity older, so that event is never kept; nor is any the writer passed while
    /// this copied. <paramref name="lost"/> counts the events from <paramref name="from"/> that were not kept.
    /// </summary>
    internal ProfileEvent[] Read(long from, out long next, out long lost) => Read(from, int.MaxValue, out next, out lost);

    /// <summary>
    /// Copies at most <paramref name="maxEvents"/> newest events from sequence <paramref name="from"/> to the current sequence, which becomes
    /// <paramref name="next"/>. Older events beyond <paramref name="maxEvents"/> or overwritten by the writer count in <paramref name="lost"/>.
    /// </summary>
    internal ProfileEvent[] Read(long from, int maxEvents, out long next, out long lost)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxEvents);
        var end = Volatile.Read(ref _sequence);
        from = Math.Clamp(from, 0, end);
        var keep = Math.Min(_slots.Length - 1, maxEvents);
        var first = Math.Max(from, end - keep);
        var copy = new ProfileEvent[end - first];
        for (var sequence = first; sequence < end; sequence++)
        {
            copy[sequence - first] = _slots[sequence & _mask];
        }

        Interlocked.MemoryBarrier();
        var safeFirst = Math.Max(first, Volatile.Read(ref _sequence) - _slots.Length + 1);
        var discarded = (int)Math.Min(safeFirst - first, copy.Length);
        next = end;
        lost = first - from + discarded;
        return discarded == 0 ? copy : copy[discarded..];
    }
}

/// <summary>
/// Tick and stage markers (scheduler profiler spec D1, P14). They come from the ticking thread and thread-pool threads, so writers reserve a position with
/// one atomic increment and publish each slot with its own sequence, as <see cref="BoundedQueue{T}"/> does. A live buffer overwrites its oldest markers; a
/// capture buffer refuses a marker once it is full.
/// </summary>
internal sealed class ProfilerMarkerBuffer
{
    private readonly Slot[] _slots;
    private readonly long _mask;
    private readonly bool _overwrite;
    private long _head;

    internal ProfilerMarkerBuffer(int capacity, bool overwrite)
    {
        if (capacity <= 1 || !int.IsPow2(capacity))
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "The capacity must be a power of two above one.");
        }

        _slots = new Slot[capacity];
        _mask = capacity - 1;
        _overwrite = overwrite;
    }

    /// <summary>The number of positions ever reserved.</summary>
    internal long Sequence => Volatile.Read(ref _head);

    /// <summary>
    /// Writes one marker, or returns false when a capture buffer is full. Each slot's sequence is strictly monotonic (odd while writing, even once published),
    /// so a stale writer that resumes after a full wrap never clobbers a newer marker or stalls readers.
    /// </summary>
    internal bool TryWrite(in ProfileMarker marker)
    {
        var position = Interlocked.Increment(ref _head) - 1;
        if (!_overwrite && position >= _slots.Length)
        {
            return false;
        }

        ref var slot = ref _slots[position & _mask];
        var writing = (position + 1) * 2 - 1;
        var published = writing + 1;
        while (true)
        {
            var current = Volatile.Read(ref slot.Sequence);
            if (current >= writing)
            {
                return true;
            }

            if ((current & 1) != 0)
            {
                X86Base.Pause();
                continue;
            }

            if (Interlocked.CompareExchange(ref slot.Sequence, writing, current) == current)
            {
                break;
            }
        }

        slot.Marker = marker;
        Volatile.Write(ref slot.Sequence, published);
        return true;
    }

    /// <summary>
    /// Copies the published markers from position <paramref name="from"/>. It stops at the first position whose writer has not published yet, which becomes
    /// <paramref name="next"/> so the next read retries it; a slot a later writer has taken over counts in <paramref name="lost"/>.
    /// </summary>
    internal ProfileMarker[] Read(long from, out long next, out long lost)
    {
        var head = Math.Min(Volatile.Read(ref _head), _overwrite ? long.MaxValue : _slots.Length);
        from = Math.Clamp(from, 0, head);
        var first = Math.Max(from, head - _slots.Length);
        lost = first - from;
        var markers = new List<ProfileMarker>((int)(head - first));
        var position = first;
        for (; position < head; position++)
        {
            ref var slot = ref _slots[position & _mask];
            var expected = (position + 1) * 2;
            var before = Volatile.Read(ref slot.Sequence);
            if (before < expected)
            {
                break;
            }

            var marker = slot.Marker;
            Interlocked.MemoryBarrier();
            if (before != expected || Volatile.Read(ref slot.Sequence) != expected)
            {
                lost++;
                continue;
            }

            markers.Add(marker);
        }

        next = position;
        return [.. markers];
    }

    /// <summary>
    /// Copies every marker reserved so far in a capture buffer, waiting for any concurrent writer that already reserved its slot to finish publishing so
    /// trailing markers such as <see cref="ProfileMarkerKind.TickEnd"/> are never truncated.
    /// </summary>
    internal ProfileMarker[] ReadCapture()
    {
        var head = (int)Math.Min(Volatile.Read(ref _head), _slots.Length);
        var markers = new ProfileMarker[head];
        for (var position = 0; position < head; position++)
        {
            ref var slot = ref _slots[position];
            var expected = (position + 1L) * 2;
            while (Volatile.Read(ref slot.Sequence) != expected)
            {
                X86Base.Pause();
            }

            markers[position] = slot.Marker;
        }

        return markers;
    }

    private struct Slot
    {
        internal long Sequence;
        internal ProfileMarker Marker;
    }
}

/// <summary>One worker's events during a capture: a flat single-producer array that refuses events once full (scheduler profiler spec D1, P6).</summary>
internal sealed class ProfilerCaptureBuffer(int capacity)
{
    private readonly ProfileEvent[] _events = new ProfileEvent[capacity];
    private int _count;

    /// <summary>Adds one event, or returns false when full. Only the owning worker calls this.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryAdd(in ProfileEvent profileEvent)
    {
        var count = _count;
        if (count == _events.Length)
        {
            return false;
        }

        _events[count] = profileEvent;
        Volatile.Write(ref _count, count + 1);
        return true;
    }

    /// <summary>The events published so far that started at or after <paramref name="since"/>, sorted by start.</summary>
    internal ProfileEvent[] Snapshot(long since)
    {
        var count = Volatile.Read(ref _count);
        var events = _events.AsSpan(0, count).ToArray().Where(profileEvent => profileEvent.Start >= since).ToArray();
        Array.Sort(events, static (left, right) => left.Start.CompareTo(right.Start));
        return events;
    }
}
