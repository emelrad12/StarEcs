namespace StarEcs.Scheduling;

public static unsafe partial class Scheduler
{
    private static readonly Lock Sync = new();
    private static SchedulerEngine? _engine;
    private static JobGroup? _defaultGroup;
    private static int _ownerThreadId;
    private static int _openGroups;

    public static void Initialize() => Initialize(SchedulerThreadingMode.MultiThreaded);

    /// <summary>Starts the scheduler. A machine without the x86-64-v3 baseline is refused first, before anything starts (platform baseline spec C3).</summary>
    public static void Initialize(SchedulerThreadingMode mode)
    {
        PlatformBaseline.EnsureSupported();
        if (mode is not SchedulerThreadingMode.MultiThreaded and not SchedulerThreadingMode.SingleThreaded)
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        lock (Sync)
        {
            if (_engine is not null)
            {
                throw new InvalidOperationException("The scheduler is already initialized.");
            }

            _engine = new SchedulerEngine(mode);
            _ownerThreadId = Environment.CurrentManagedThreadId;
            _defaultGroup = new JobGroup(_engine, isDefault: true);
        }
    }

    public static void Dispose()
    {
        SchedulerEngine engine;
        JobGroup defaultGroup;
        lock (Sync)
        {
            engine = _engine ?? throw new InvalidOperationException("The scheduler is not initialized.");
            if (Environment.CurrentManagedThreadId != _ownerThreadId)
            {
                throw new InvalidOperationException("The scheduler must be disposed on its initializing thread.");
            }

            if (_openGroups != 0)
            {
                throw new InvalidOperationException("Close all scheduler job groups before disposing the scheduler.");
            }

            defaultGroup = _defaultGroup!;
            _engine = null;
            _defaultGroup = null;
        }

        try
        {
            defaultGroup.CompleteAndClose();
        }
        finally
        {
            engine.Dispose();
        }
    }

    public static JobGroup CreateJobGroup()
    {
        lock (Sync)
        {
            var engine = _engine ?? throw new InvalidOperationException("The scheduler is not initialized.");
            _openGroups++;
            return new JobGroup(engine, isDefault: false);
        }
    }

    public static JobHandle ScheduleRange<TJob>(JobGroup group, TJob job, int start, int end) where TJob : struct, IRangeJob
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

        var state = JobState.Rent(group, job);
        try
        {
            group.Register(state);
        }
        catch
        {
            state.ReleaseUnpublished();
            throw;
        }

        try
        {
            engine.PublishRange(start, end, &ExecuteRange, unchecked((nint)state.Id));
        }
        catch (Exception exception)
        {
            state.RecordFailure(exception);
            state.CompleteRange(null);
            if (state.Consume(onlyUnobserved: false, ignoreReleased: true) is { } failure)
            {
                throw failure;
            }

            throw;
        }

        state.CompleteRange(null);
        return new JobHandle(state);
    }

    internal static SchedulerEngine Engine => Volatile.Read(ref _engine) ?? throw new InvalidOperationException("The scheduler is not initialized.");

    internal static JobGroup DefaultGroup => Volatile.Read(ref _defaultGroup) ?? throw new InvalidOperationException("The scheduler is not initialized.");

    internal static void GroupClosed(JobGroup group)
    {
        if (group.IsDefault)
        {
            return;
        }

        lock (Sync)
        {
            _openGroups--;
        }
    }

    private static void ExecuteRange(int start, int end, nint context) => new JobState(unchecked((ulong)context)).ExecuteRange(start, end);
}
