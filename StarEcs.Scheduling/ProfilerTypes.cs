using System.Runtime.InteropServices;

namespace StarEcs.Scheduling;

/// <summary>A name registered with <see cref="SchedulerProfiler.RegisterName"/>; events and markers carry its id (scheduler profiler spec D1).</summary>
public readonly record struct ProfilerName(int Id);

/// <summary>What a <see cref="ProfileEvent"/> timed (scheduler profiler spec D1, P12).</summary>
public enum ProfileEventKind : byte
{
    Range = 0,
    Wait = 1,
    Span = 2,
    UpdateMethod = 3,
    NetworkHandler = 4,
    Spinning = 5,
    Sleeping = 6,
}

/// <summary>
/// One timed interval on one worker, written once when it ends: <see cref="System.Diagnostics.Stopwatch"/> timestamps, a name id, a kind, and how many
/// events on that worker were open around it (scheduler profiler spec D1). Blittable and 24 bytes, so arrays of it can be sent as raw bytes.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct ProfileEvent(long start, long end, int nameId, ProfileEventKind kind, byte depth)
{
    public long Start { get; } = start;

    public long End { get; } = end;

    public int NameId { get; } = nameId;

    public ProfileEventKind Kind { get; } = kind;

    public byte Depth { get; } = depth;
}

/// <summary>What a <see cref="ProfileMarker"/> marks (scheduler profiler spec D1, P14).</summary>
public enum ProfileMarkerKind : byte
{
    TickStart = 0,
    TickEnd = 1,
    StageStart = 2,
    StageEnd = 3,
}

/// <summary>An instant shared by all lanes: a tick or stage boundary, with the rules' or stage's name and, for ticks, the tick number (scheduler profiler spec D1).</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct ProfileMarker(long timestamp, long value, int nameId, ProfileMarkerKind kind)
{
    public long Timestamp { get; } = timestamp;

    public long Value { get; } = value;

    public int NameId { get; } = nameId;

    public ProfileMarkerKind Kind { get; } = kind;
}

/// <summary>
/// How far a reader of the live recording has read: one write sequence per worker lane, the marker sequence and the number of names it knows. A reader
/// passes the cursor of its last <see cref="ProfileWindow"/> to get only newer data (scheduler profiler spec D3, D5).
/// </summary>
public sealed class ProfileCursor(long[] laneSequences, long markerSequence, int nameCount)
{
    /// <summary>A cursor that has read nothing: the next read starts at the beginning of the live session.</summary>
    public static ProfileCursor Start { get; } = new([], 0, 0);

    public IReadOnlyList<long> LaneSequences { get; } = laneSequences;

    public long MarkerSequence { get; } = markerSequence;

    public int NameCount { get; } = nameCount;
}

/// <summary>What a live read returns: events and markers newer than the reader's cursor, names registered since, loss counts and the next cursor.</summary>
public sealed class ProfileWindow(
    long timestampFrequency,
    int firstNameId,
    string[] newNames,
    ProfileEvent[][] lanes,
    long[] lostEvents,
    ProfileMarker[] markers,
    long lostMarkers,
    ProfileCursor next)
{
    public long TimestampFrequency { get; } = timestampFrequency;

    /// <summary>The id of the first entry of <see cref="NewNames"/>.</summary>
    public int FirstNameId { get; } = firstNameId;

    public IReadOnlyList<string> NewNames { get; } = newNames;

    /// <summary>One array per worker, in the order the worker wrote them, which is by end time.</summary>
    public IReadOnlyList<ProfileEvent[]> Lanes { get; } = lanes;

    /// <summary>Per worker, the events overwritten before this read could copy them.</summary>
    public IReadOnlyList<long> LostEvents { get; } = lostEvents;

    public IReadOnlyList<ProfileMarker> Markers { get; } = markers;

    public long LostMarkers { get; } = lostMarkers;

    public ProfileCursor Next { get; } = next;
}

/// <summary>A finished capture of whole ticks (scheduler profiler spec D3, P5). Immutable.</summary>
public sealed class ProfileCapture(
    long timestampFrequency,
    long startTimestamp,
    long endTimestamp,
    string[] names,
    ReadOnlyMemory<ProfileEvent>[] lanes,
    ProfileMarker[] markers)
{
    public long TimestampFrequency { get; } = timestampFrequency;

    public long StartTimestamp { get; } = startTimestamp;

    public long EndTimestamp { get; } = endTimestamp;

    /// <summary>Every registered name, indexed by name id.</summary>
    public IReadOnlyList<string> Names { get; } = names;

    /// <summary>One lane per worker, sorted by start time.</summary>
    public IReadOnlyList<ReadOnlyMemory<ProfileEvent>> Lanes { get; } = lanes;

    public ReadOnlyMemory<ProfileMarker> Markers { get; } = markers;
}

/// <summary>The caller's handle on a capture started by <see cref="SchedulerProfiler.CaptureTicks"/> (scheduler profiler spec D3).</summary>
public sealed class ProfileCaptureHandle
{
    private ProfileCapture? _capture;
    private Exception? _failure;
    private int _complete;

    /// <summary>True once the capture has finished or failed.</summary>
    public bool IsComplete => Volatile.Read(ref _complete) != 0;

    /// <summary>The finished capture. Throws before it finishes, and rethrows a failure recorded during it (scheduler profiler spec Q3).</summary>
    public ProfileCapture GetCapture()
    {
        if (!IsComplete)
        {
            throw new InvalidOperationException("The capture has not finished.");
        }

        if (_failure is { } failure)
        {
            throw new InvalidOperationException("The capture failed.", failure);
        }

        return _capture!;
    }

    internal void Finish(ProfileCapture capture)
    {
        _capture = capture;
        Volatile.Write(ref _complete, 1);
    }

    internal void Fail(Exception failure)
    {
        _failure = failure;
        Volatile.Write(ref _complete, 1);
    }
}
