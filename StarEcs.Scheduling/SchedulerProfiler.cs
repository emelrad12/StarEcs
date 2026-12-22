using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Scheduling;

/// <summary>
/// Records what the scheduler's threads do. Each worker has a lane, in worker order, and the main thread, which initialized the scheduler, has the last
/// one; anything recorded on another thread is dropped. Live mode keeps a ring per lane that readers poll with a cursor; a capture records whole ticks of
/// one update profile into flat buffers and fails when one fills. The two never run together. With recording off, every recording point costs one read of a static word. Nothing here locks.
/// </summary>
public static class SchedulerProfiler
{
    /// <summary>A live ring's events per lane: about 2 s at 65k events per second.</summary>
    internal const int LiveEventsPerWorker = 131_072;

    internal const int LiveMarkerCapacity = 16_384;

    internal const int NameCapacity = 65_536;

    private const int NameBucketCount = NameCapacity * 2;
    private const int NameBucketMask = NameBucketCount - 1;

    /// <summary>The largest power-of-two marker buffer capacity that fits in a signed 32-bit integer.</summary>
    internal const int MaxCaptureEventsPerWorker = 1 << 30;

    private const int Off = 0;
    private const int Live = 1;
    private const int Capturing = 2;

    private const int ControlOff = 0;
    private const int ControlStartingLive = 1;
    private const int ControlLive = 2;
    private const int ControlStoppingLive = 3;
    private const int ControlStartingCapture = 4;
    private const int ControlCapturing = 5;

    private static readonly string?[] s_names = CreateNameTable();
    private static readonly NameBucket[] s_nameBuckets = CreateNameBuckets();
    private static int s_nameCount = 1;
    private static readonly ProfilerName s_spinning = RegisterName("Spinning");
    private static readonly ProfilerName s_sleeping = RegisterName("Sleeping");
    private static readonly ProfilerName s_jobGroup = RegisterName("JobGroup");

    /// <summary>Whether and how the hot paths record: <see cref="Off"/>, <see cref="Live"/> or <see cref="Capturing"/>.</summary>
    private static int s_session;

    /// <summary>Who owns recording: nobody, live mode or a capture. Claimed with one compare-exchange.</summary>
    private static int s_control;

    /// <summary>When the current session began; events and markers older than this were begun in an earlier session and are dropped.</summary>
    private static long s_sessionStart;

    private static ProfilerLane[] s_lanes = [];
    private static ProfilerMarkerBuffer? s_liveMarkers;
    private static long s_liveMarkerStart;
    private static CaptureSession? s_capture;

    /// <summary>The calling thread's lane index plus one, or zero on a thread that has no lane.</summary>
    [ThreadStatic]
    private static int t_laneSlot;

    /// <summary>True while live mode is on.</summary>
    public static bool IsLive => Volatile.Read(ref s_control) == ControlLive;

    /// <summary>True while a capture waits for its first tick or records.</summary>
    public static bool IsCapturing => Volatile.Read(ref s_control) == ControlCapturing;

    /// <summary>
    /// Registers a name for events and markers. Never locks; the same text registered more than once returns the same id. Throws once
    /// <see cref="NameCapacity"/> distinct names exist.
    /// </summary>
    public static ProfilerName RegisterName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var slot = HashName(name) & NameBucketMask;
        for (var probe = 0; probe < NameBucketCount; probe++)
        {
            ref var bucket = ref s_nameBuckets[(slot + probe) & NameBucketMask];
            var existing = Volatile.Read(ref bucket.Name);
            if (existing is null)
            {
                if (Volatile.Read(ref s_nameCount) >= NameCapacity) throw new InvalidOperationException($"The profiler cannot register more than {NameCapacity} names.");

                existing = Interlocked.CompareExchange(ref bucket.Name, name, null);
                if (existing is null)
                {
                    var id = Interlocked.Increment(ref s_nameCount) - 1;
                    if (id >= NameCapacity)
                    {
                        Volatile.Write(ref bucket.IdPlusOne, -1);
                        throw new InvalidOperationException($"The profiler cannot register more than {NameCapacity} names.");
                    }

                    Volatile.Write(ref s_names[id], name);
                    Volatile.Write(ref bucket.IdPlusOne, id + 1);
                    return new ProfilerName(id);
                }
            }

            if (string.Equals(existing, name, StringComparison.Ordinal))
            {
                int idPlusOne;
                while ((idPlusOne = Volatile.Read(ref bucket.IdPlusOne)) == 0) X86Base.Pause();
                if (idPlusOne < 0) throw new InvalidOperationException($"The profiler cannot register more than {NameCapacity} names.");
                return new ProfilerName(idPlusOne - 1);
            }
        }

        throw new InvalidOperationException($"The profiler cannot register more than {NameCapacity} names.");
    }

    /// <summary>Times the code until the span is disposed, as a <see cref="ProfileEventKind.Span"/> event when the calling thread has a lane.</summary>
    public static ProfileSpan Span(ProfilerName name) => Span(name, ProfileEventKind.Span);

    /// <summary>Times the code until the span is disposed as an event of <paramref name="kind"/>, when the calling thread has a lane.</summary>
    public static ProfileSpan Span(ProfilerName name, ProfileEventKind kind) => new(Begin(), name.Id, kind);

    /// <summary>Starts live recording. Throws when the scheduler is not running, when live mode is already on or while a capture runs.</summary>
    public static void StartLive()
    {
        var engine = Scheduler.CurrentEngine ?? throw new InvalidOperationException("The scheduler is not initialized.");
        ClaimControl(ControlStartingLive);
        try
        {
            var lanes = EnsureLanes(engine.WorkerCount);
            foreach (var lane in lanes)
            {
                lane.Ring ??= new ProfilerEventRing(LiveEventsPerWorker);
                lane.LiveStart = lane.Ring.Sequence;
            }

            s_liveMarkers ??= new ProfilerMarkerBuffer(LiveMarkerCapacity, overwrite: true);
            s_liveMarkerStart = s_liveMarkers.Sequence;
            Volatile.Write(ref s_sessionStart, Stopwatch.GetTimestamp());
        }
        catch
        {
            Volatile.Write(ref s_control, ControlOff);
            throw;
        }

        Volatile.Write(ref s_session, Live);
        Volatile.Write(ref s_control, ControlLive);
    }

    /// <summary>Stops live recording. Throws when live mode is not on.</summary>
    public static void StopLive()
    {
        if (!TryStopLive()) throw new InvalidOperationException("Live profiling is not on.");
    }

    /// <summary>
    /// Copies the live events, markers and names newer than <paramref name="since"/>. A cursor from an earlier session, or one ahead of the recording,
    /// reads from the start of the current session. Throws when live mode is not on.
    /// </summary>
    public static ProfileWindow ReadLive(ProfileCursor since) => ReadLive(since, int.MaxValue);

    /// <summary>
    /// Copies at most <paramref name="maxTotalEvents"/> newest live events across all lanes (split evenly per lane), plus markers and names newer than
    /// <paramref name="since"/>. Events skipped to stay within the budget count in <see cref="ProfileWindow.LostEvents"/>. Throws when live mode is not on.
    /// </summary>
    public static ProfileWindow ReadLive(ProfileCursor since, int maxTotalEvents)
    {
        ArgumentNullException.ThrowIfNull(since);
        ArgumentOutOfRangeException.ThrowIfNegative(maxTotalEvents);
        if (!IsLive) throw new InvalidOperationException("Live profiling is not on.");

        var sessionStart = Volatile.Read(ref s_sessionStart);
        var lanes = Volatile.Read(ref s_lanes);
        var maxEventsPerLane = lanes.Length > 0 ? maxTotalEvents / lanes.Length : 0;
        var events = new ProfileEvent[lanes.Length][];
        var lost = new long[lanes.Length];
        var sequences = new long[lanes.Length];
        for (var index = 0; index < lanes.Length; index++)
        {
            var lane = lanes[index];
            var ring = Volatile.Read(ref lane.Ring) ?? throw new InvalidOperationException("Live profiling is not on.");
            var from = index < since.LaneSequences.Count ? since.LaneSequences[index] : lane.LiveStart;
            if (from < lane.LiveStart || from > ring.Sequence) from = lane.LiveStart;
            events[index] = ring.Read(from, maxEventsPerLane, out sequences[index], out lost[index]).Where(profileEvent => profileEvent.Start >= sessionStart).ToArray();
        }

        var markerBuffer = Volatile.Read(ref s_liveMarkers) ?? throw new InvalidOperationException("Live profiling is not on.");
        var markerFrom = since.MarkerSequence;
        if (markerFrom < s_liveMarkerStart || markerFrom > markerBuffer.Sequence) markerFrom = s_liveMarkerStart;
        var markers = markerBuffer.Read(markerFrom, out var markerNext, out var lostMarkers).Where(marker => marker.Timestamp >= sessionStart).ToArray();
        var currentNameCount = Math.Min(Volatile.Read(ref s_nameCount), NameCapacity);
        var firstNameId = since.NameCount < 0 || since.NameCount > currentNameCount ? 0 : since.NameCount;
        var names = SnapshotNames(firstNameId);
        return new ProfileWindow(Stopwatch.Frequency, firstNameId, names, events, lost, markers, lostMarkers, new ProfileCursor(sequences, markerNext, firstNameId + names.Length));
    }

    /// <summary>
    /// Captures the next <paramref name="ticks"/> ticks of the update profile named <paramref name="rules"/>: recording starts at its next tick start
    /// and the capture completes at the tick end of its last tick. Ticks of other profiles inside the window are recorded too. Each lane holds at most
    /// <paramref name="eventsPerWorker"/> events, and the markers at least as many; running out fails the capture. Throws when the scheduler is not
    /// running, while live mode is on or while another capture runs.
    /// </summary>
    public static ProfileCaptureHandle CaptureTicks(ProfilerName rules, int ticks, int eventsPerWorker)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(eventsPerWorker);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(eventsPerWorker, MaxCaptureEventsPerWorker);
        var engine = Scheduler.CurrentEngine ?? throw new InvalidOperationException("The scheduler is not initialized.");
        ClaimControl(ControlStartingCapture);
        CaptureSession capture;
        try
        {
            var lanes = EnsureLanes(engine.WorkerCount);
            capture = new CaptureSession(rules.Id, ticks, eventsPerWorker, lanes);
        }
        catch
        {
            Volatile.Write(ref s_control, ControlOff);
            throw;
        }

        Volatile.Write(ref s_capture, capture);
        Volatile.Write(ref s_control, ControlCapturing);
        return capture.Handle;
    }

    /// <summary>Marks the start of a tick of the update profile <paramref name="rules"/>; starts a capture waiting for that profile.</summary>
    public static void MarkTickStart(ProfilerName rules, long tick)
    {
        if (Volatile.Read(ref s_capture) is { } capture && capture.RulesId == rules.Id
            && Interlocked.CompareExchange(ref capture.State, CaptureSession.Recording, CaptureSession.Pending) == CaptureSession.Pending)
        {
            var now = Stopwatch.GetTimestamp();
            capture.Start = now;
            Volatile.Write(ref s_sessionStart, now);
            Volatile.Write(ref s_session, Capturing);
        }

        RecordMarker(ProfileMarkerKind.TickStart, rules.Id, tick);
    }

    /// <summary>Marks the end of a tick of the update profile <paramref name="rules"/>; completes a capture whose last tick this is.</summary>
    public static void MarkTickEnd(ProfilerName rules, long tick)
    {
        RecordMarker(ProfileMarkerKind.TickEnd, rules.Id, tick);
        if (Volatile.Read(ref s_capture) is { } capture && capture.RulesId == rules.Id && Volatile.Read(ref capture.State) == CaptureSession.Recording
            && Interlocked.Increment(ref capture.TicksDone) == capture.Ticks)
            Finish(capture);
    }

    /// <summary>Marks the start or end of an update stage.</summary>
    public static void MarkStage(ProfilerName stage, bool start) => RecordMarker(start ? ProfileMarkerKind.StageStart : ProfileMarkerKind.StageEnd, stage.Id, 0);

    /// <summary>Gives the calling thread the lane of worker <paramref name="workerIndex"/>; each worker calls this once when it starts.</summary>
    internal static void AttachWorker(int workerIndex) => t_laneSlot = workerIndex + 1;

    /// <summary>Gives the calling thread, which has initialized the scheduler, the main lane, after those of the <paramref name="workerCount"/> workers.</summary>
    internal static void AttachMain(int workerCount) => t_laneSlot = workerCount + 1;

    /// <summary>Takes the main lane from the calling thread when it disposes the scheduler, because another thread may initialize the next one.</summary>
    internal static void DetachMain() => t_laneSlot = 0;

    /// <summary>Opens an event on the calling thread's lane, or returns an inactive scope when recording is off or the thread has no lane.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ProfileScope Begin() => Volatile.Read(ref s_session) == Off ? default : BeginRecording();

    /// <summary>
    /// Ends the calling worker's idle state, if one is open, and opens a <paramref name="kind"/> state (<see cref="ProfileEventKind.Spinning"/> or
    /// <see cref="ProfileEventKind.Sleeping"/>). The open state lives in the worker's lane, so the worker loop keeps no profiler state of its own.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void BeginIdle(ProfileEventKind kind)
    {
        if (Volatile.Read(ref s_session) != Off) SwitchIdle(kind, open: true);
    }

    /// <summary>Ends the calling worker's idle state, if one is open, because it took work.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void EndIdle()
    {
        if (Volatile.Read(ref s_session) != Off) SwitchIdle(ProfileEventKind.Spinning, open: false);
    }

    /// <summary>
    /// Records the lane's open idle state, if any, and opens the next one when <paramref name="open"/> is set. A state opened in an earlier session is
    /// dropped by the readers, which keep only events that start inside the current one. An idle state has no job to fail, so running out of capture space
    /// only fails the capture.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SwitchIdle(ProfileEventKind next, bool open)
    {
        if (CurrentLane() is not { } lane) return;
        var now = Stopwatch.GetTimestamp();
        if (lane.IdleSince != 0)
        {
            var name = lane.IdleKind == ProfileEventKind.Sleeping ? s_sleeping : s_spinning;
            Write(lane, new ProfileEvent(lane.IdleSince, now, name.Id, lane.IdleKind, 0), throwOnOverflow: false);
        }

        lane.IdleSince = open ? now : 0;
        lane.IdleKind = next;
    }

    /// <summary>The name of a wait for a whole job group.</summary>
    internal static int JobGroupNameId => s_jobGroup.Id;

    /// <summary>Ends any session because the scheduler is stopping: live mode turns off and a capture fails.</summary>
    internal static void OnSchedulerStopped()
    {
        FailCapture(new InvalidOperationException("The scheduler stopped before the capture finished."));
        TryStopLive();
        if (Interlocked.CompareExchange(ref s_control, ControlOff, ControlCapturing) == ControlCapturing)
        {
            Volatile.Write(ref s_session, Off);
        }
    }

    private static bool TryStopLive()
    {
        if (Interlocked.CompareExchange(ref s_control, ControlStoppingLive, ControlLive) != ControlLive) return false;
        Volatile.Write(ref s_session, Off);
        Volatile.Write(ref s_control, ControlOff);
        return true;
    }

    /// <summary>
    /// Writes an event to its lane's live ring or capture buffer. A full capture buffer fails the capture, and throws when the event belongs to a job, a wait
    /// or a span, whose code then fails as usual.
    /// </summary>
    internal static void Write(ProfilerLane lane, in ProfileEvent profileEvent, bool throwOnOverflow)
    {
        if (profileEvent.Start < Volatile.Read(ref s_sessionStart)) return;
        switch (Volatile.Read(ref s_session))
        {
            case Live:
                lane.Ring?.Write(profileEvent);
                return;
            case Capturing when Volatile.Read(ref lane.Capture) is { } buffer && !buffer.TryAdd(profileEvent):
                var failure = new InvalidOperationException("A profiler capture ran out of event space; pass a larger eventsPerWorker.");
                FailCapture(failure);
                if (throwOnOverflow) throw failure;
                return;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ProfileScope BeginRecording()
    {
        if (CurrentLane() is not { } lane) return default;
        var depth = lane.Depth++;
        return new ProfileScope(lane, Stopwatch.GetTimestamp(), (byte)Math.Min(depth, byte.MaxValue));
    }

    private static ProfilerLane? CurrentLane()
    {
        var slot = t_laneSlot - 1;
        var lanes = Volatile.Read(ref s_lanes);
        return (uint)slot < (uint)lanes.Length ? lanes[slot] : null;
    }

    private static void ClaimControl(int startingState)
    {
        var observed = Interlocked.CompareExchange(ref s_control, startingState, ControlOff);
        if (observed != ControlOff)
            throw new InvalidOperationException(observed is ControlStartingLive or ControlLive or ControlStoppingLive ? "Live profiling is on." : "A profiler capture is running.");
    }

    /// <summary>Gives each of the engine's workers and the main thread a lane, keeping the existing lanes while the worker count is unchanged. Called only by the owner of control.</summary>
    private static ProfilerLane[] EnsureLanes(int workerCount)
    {
        var lanes = Volatile.Read(ref s_lanes);
        var laneCount = workerCount + 1;
        if (lanes.Length == laneCount) return lanes;
        lanes = new ProfilerLane[laneCount];
        for (var index = 0; index < laneCount; index++) lanes[index] = new ProfilerLane();
        Volatile.Write(ref s_lanes, lanes);
        return lanes;
    }

    private static void RecordMarker(ProfileMarkerKind kind, int nameId, long value)
    {
        switch (Volatile.Read(ref s_session))
        {
            case Live:
                s_liveMarkers!.TryWrite(new ProfileMarker(Stopwatch.GetTimestamp(), value, nameId, kind));
                return;
            case Capturing when Volatile.Read(ref s_capture) is { } capture && !capture.Markers.TryWrite(new ProfileMarker(Stopwatch.GetTimestamp(), value, nameId, kind)):
                FailCapture(new InvalidOperationException("A profiler capture ran out of marker space; pass a larger eventsPerWorker."));
                return;
        }
    }

    private static void Finish(CaptureSession capture)
    {
        if (Interlocked.CompareExchange(ref capture.State, CaptureSession.Done, CaptureSession.Recording) != CaptureSession.Recording) return;

        var end = Stopwatch.GetTimestamp();
        Volatile.Write(ref s_session, Off);
        var lanes = Array.ConvertAll(capture.Buffers, buffer => (ReadOnlyMemory<ProfileEvent>)buffer.Snapshot(capture.Start));
        var markers = capture.Markers.ReadCapture().Where(marker => marker.Timestamp >= capture.Start).ToArray();
        var names = SnapshotNames(0);
        Release(capture);
        capture.Handle.Finish(new ProfileCapture(Stopwatch.Frequency, capture.Start, end, names, lanes, markers));
    }

    /// <summary>Fails the running capture, if any, once: recording stops, control is released and the handle rethrows <paramref name="failure"/>.</summary>
    private static void FailCapture(Exception failure)
    {
        if (Volatile.Read(ref s_capture) is not { } capture) return;
        var state = Volatile.Read(ref capture.State);
        while (state != CaptureSession.Done)
        {
            var observed = Interlocked.CompareExchange(ref capture.State, CaptureSession.Done, state);
            if (observed == state)
            {
                Volatile.Write(ref s_session, Off);
                Release(capture);
                capture.Handle.Fail(failure);
                return;
            }

            state = observed;
        }
    }

    /// <summary>Detaches a finished capture's buffers and gives up control, so the next session can start as soon as the handle completes.</summary>
    private static void Release(CaptureSession capture)
    {
        foreach (var lane in Volatile.Read(ref s_lanes))
            if (capture.Buffers.Contains(Volatile.Read(ref lane.Capture))) Volatile.Write(ref lane.Capture, null);
        Interlocked.CompareExchange(ref s_capture, null, capture);
        Interlocked.CompareExchange(ref s_control, ControlOff, ControlCapturing);
    }

    /// <summary>The published names from id <paramref name="first"/> up to the first one still being registered.</summary>
    private static string[] SnapshotNames(int first)
    {
        var count = Math.Min(Volatile.Read(ref s_nameCount), NameCapacity);
        var names = new List<string>();
        for (var id = first; id < count; id++)
        {
            if (Volatile.Read(ref s_names[id]) is not { } name) break;
            names.Add(name);
        }

        return [.. names];
    }

    private static string?[] CreateNameTable()
    {
        var names = new string?[NameCapacity];
        names[0] = "Unnamed";
        return names;
    }

    private static NameBucket[] CreateNameBuckets()
    {
        var buckets = new NameBucket[NameBucketCount];
        var slot = HashName("Unnamed") & NameBucketMask;
        buckets[slot].Name = "Unnamed";
        buckets[slot].IdPlusOne = 1;
        return buckets;
    }

    private static int HashName(string name) => name.GetHashCode(StringComparison.Ordinal);

    private struct NameBucket
    {
        internal string? Name;
        internal int IdPlusOne;
    }

    private sealed class CaptureSession
    {
        internal const int Pending = 0;
        internal const int Recording = 1;
        internal const int Done = 2;

        internal int State;
        internal int TicksDone;
        internal long Start;

        internal CaptureSession(int rulesId, int ticks, int eventsPerWorker, ProfilerLane[] lanes)
        {
            RulesId = rulesId;
            Ticks = ticks;
            Buffers = new ProfilerCaptureBuffer[lanes.Length];
            for (var index = 0; index < lanes.Length; index++) Buffers[index] = new ProfilerCaptureBuffer(eventsPerWorker);
            Markers = new ProfilerMarkerBuffer((int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(2, eventsPerWorker)), overwrite: false);
            for (var index = 0; index < lanes.Length; index++) Volatile.Write(ref lanes[index].Capture, Buffers[index]);
        }

        internal int RulesId { get; }

        internal int Ticks { get; }

        internal ProfilerCaptureBuffer[] Buffers { get; }

        internal ProfilerMarkerBuffer Markers { get; }

        internal ProfileCaptureHandle Handle { get; } = new();
    }
}

/// <summary>One thread's recording state. Only that thread writes events and its depth; a session's owner sets the buffers before recording starts.</summary>
internal sealed class ProfilerLane
{
    internal ProfilerEventRing? Ring;
    internal long LiveStart;
    internal ProfilerCaptureBuffer? Capture;
    internal int Depth;

    /// <summary>When the worker's open idle state began, or zero when none is open.</summary>
    internal long IdleSince;

    internal ProfileEventKind IdleKind;
}

/// <summary>An open event on a lane, or an inactive one; <see cref="End"/> closes it and writes it unless told not to.</summary>
internal readonly struct ProfileScope(ProfilerLane lane, long start, byte depth)
{
    private readonly ProfilerLane? _lane = lane;

    internal bool IsActive => _lane is not null;

    internal void End(ProfileEventKind kind, int nameId, bool record = true)
    {
        if (_lane is not { } lane) return;
        lane.Depth--;
        if (record) SchedulerProfiler.Write(lane, new ProfileEvent(start, Stopwatch.GetTimestamp(), nameId, kind, depth), throwOnOverflow: true);
    }
}

/// <summary>A span opened by <see cref="SchedulerProfiler.Span(ProfilerName)"/>; disposing it records the event. Does nothing on a thread without a lane.</summary>
public ref struct ProfileSpan
{
    private ProfileScope _scope;
    private readonly int _nameId;
    private readonly ProfileEventKind _kind;

    internal ProfileSpan(ProfileScope scope, int nameId, ProfileEventKind kind)
    {
        _scope = scope;
        _nameId = nameId;
        _kind = kind;
    }

    public void Dispose()
    {
        var scope = _scope;
        _scope = default;
        scope.End(_kind, _nameId);
    }
}
