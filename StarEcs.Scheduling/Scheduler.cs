namespace StarEcs.Scheduling;

public static unsafe partial class Scheduler
{
    // The lifecycle word (lock-free job completion spec C13): a phase in the low two bits and the count of open job groups above them.
    private const int PhaseMask = 0b11;
    private const int Stopped = 0;
    private const int Starting = 1;
    private const int Running = 2;
    private const int Stopping = 3;
    private const int OneGroup = 1 << 2;

    private static int _lifecycle;
    private static SchedulerEngine? _engine;
    private static JobGroup? _defaultGroup;
    private static int _ownerThreadId;

    public static void Initialize() => Initialize(SchedulerThreadingMode.MultiThreaded);

    /// <summary>Starts the scheduler. A machine without the x86-64-v3 baseline is refused first, before anything starts (platform baseline spec C3).</summary>
    public static void Initialize(SchedulerThreadingMode mode)
    {
        PlatformBaseline.EnsureSupported();
        if (mode is not SchedulerThreadingMode.MultiThreaded and not SchedulerThreadingMode.SingleThreaded)
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (Interlocked.CompareExchange(ref _lifecycle, Starting, Stopped) != Stopped)
        {
            throw new InvalidOperationException("The scheduler is already initialized.");
        }

        try
        {
            var engine = new SchedulerEngine(mode);
            _ownerThreadId = Environment.CurrentManagedThreadId;
            Volatile.Write(ref _defaultGroup, new JobGroup(engine, isDefault: true));
            Volatile.Write(ref _engine, engine);
        }
        catch
        {
            Volatile.Write(ref _lifecycle, Stopped);
            throw;
        }

        Volatile.Write(ref _lifecycle, Running);
    }

    public static void Dispose()
    {
        var state = Volatile.Read(ref _lifecycle);
        while (true)
        {
            if ((state & PhaseMask) != Running)
            {
                throw new InvalidOperationException("The scheduler is not initialized.");
            }

            if (Environment.CurrentManagedThreadId != _ownerThreadId)
            {
                throw new InvalidOperationException("The scheduler must be disposed on its initializing thread.");
            }

            if (state != Running)
            {
                throw new InvalidOperationException("Close all scheduler job groups before disposing the scheduler.");
            }

            var observed = Interlocked.CompareExchange(ref _lifecycle, Stopping, Running);
            if (observed == Running)
            {
                break;
            }

            state = observed;
        }

        var engine = _engine!;
        var defaultGroup = _defaultGroup!;
        Volatile.Write(ref _engine, null);
        Volatile.Write(ref _defaultGroup, null);
        try
        {
            defaultGroup.CompleteAndClose();
        }
        finally
        {
            try
            {
                engine.Dispose();
            }
            finally
            {
                Volatile.Write(ref _lifecycle, Stopped);
            }
        }
    }

    public static JobGroup CreateJobGroup()
    {
        var state = Volatile.Read(ref _lifecycle);
        while (true)
        {
            if ((state & PhaseMask) != Running)
            {
                throw new InvalidOperationException("The scheduler is not initialized.");
            }

            var observed = Interlocked.CompareExchange(ref _lifecycle, state + OneGroup, state);
            if (observed == state)
            {
                return new JobGroup(Volatile.Read(ref _engine)!, isDefault: false);
            }

            state = observed;
        }
    }

    /// <summary>
    /// Schedules <paramref name="job"/> over indices <paramref name="start"/> to <paramref name="end"/> in <paramref name="group"/>. <paramref name="weight"/> says how heavy one
    /// index is, which sets how the job is cut up; a job left with one range runs on the calling thread before this returns (lock-free job completion spec C11).
    /// </summary>
    public static JobHandle ScheduleRange<TJob>(JobGroup group, TJob job, int start, int end, JobWeightHint weight = JobWeightHint.Medium) where TJob : struct, IRangeJob =>
        ScheduleRange(group, job, start, end, JobGranularity.For(weight));

    internal static JobHandle ScheduleRange<TJob>(JobGroup group, TJob job, int start, int end, JobGranularity granularity) where TJob : struct, IRangeJob
    {
        ArgumentNullException.ThrowIfNull(group);
        if (end <= start)
        {
            throw new ArgumentOutOfRangeException(nameof(end));
        }

        var engine = Engine;
        if (!ReferenceEquals(group.Engine, engine))
        {
            throw new ObjectDisposedException(nameof(JobGroup));
        }

        group.ThrowPendingFailures();
        var state = JobState.Rent(group, job);
        try
        {
            group.Register();
        }
        catch
        {
            state.ReleaseUnregistered();
            throw;
        }

        try
        {
            engine.PublishRange(start, end, &ExecuteRange, unchecked((nint)state.Id), granularity);
        }
        catch (Exception exception)
        {
            state.RecordFailure(exception);
            state.CompleteRange(null);
            new JobHandle(state).Complete();
            throw;
        }

        state.CompleteRange(null);
        return new JobHandle(state);
    }

    internal static SchedulerEngine Engine => Volatile.Read(ref _engine) ?? throw new InvalidOperationException("The scheduler is not initialized.");

    /// <summary>The running engine, or null while the scheduler is stopped or stopping; waiters use it to help with queued work.</summary>
    internal static SchedulerEngine? CurrentEngine => Volatile.Read(ref _engine);

    internal static JobGroup DefaultGroup => Volatile.Read(ref _defaultGroup) ?? throw new InvalidOperationException("The scheduler is not initialized.");

    internal static void GroupClosed(JobGroup group)
    {
        if (!group.IsDefault)
        {
            Interlocked.Add(ref _lifecycle, -OneGroup);
        }
    }

    private static void ExecuteRange(int start, int end, nint context) => new JobState(unchecked((ulong)context)).ExecuteRange(start, end);
}
