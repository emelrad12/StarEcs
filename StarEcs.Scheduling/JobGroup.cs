namespace StarEcs.Scheduling;

/// <summary>
/// The jobs of one owner, such as a world, so that it can wait for them and report their failures (lock-free job completion spec C8). A group has no lock:
/// one state word holds its active job count and a closed bit, and failed jobs wait on a lock-free stack until one observer reports them.
/// </summary>
public sealed class JobGroup
{
    private const int ClosedBit = int.MinValue;
    private const int ActiveMask = int.MaxValue;

    private int _state;
    private FailedJob? _failedJobs;
    private AggregateException? _firstFailure;

    internal JobGroup(SchedulerEngine engine, bool isDefault)
    {
        Engine = engine;
        IsDefault = isDefault;
    }

    internal SchedulerEngine Engine { get; }

    internal bool IsDefault { get; }

    /// <summary>
    /// The failure of the first job of this group that failed, kept whether or not a handle has reported it, so an owner such as a world can treat any
    /// failed job as the end of its use.
    /// </summary>
    internal AggregateException? FirstFailure => Volatile.Read(ref _firstFailure);

    /// <summary>Throws when the group is closed, so scheduling can refuse a job before it changes anything.</summary>
    internal void ThrowIfClosed() => ObjectDisposedException.ThrowIf((Volatile.Read(ref _state) & ClosedBit) != 0, this);

    /// <summary>Counts a new job, unless the group is closed (C3).</summary>
    internal void Register()
    {
        var state = Volatile.Read(ref _state);
        while (true)
        {
            ObjectDisposedException.ThrowIf((state & ClosedBit) != 0, this);
            var observed = Interlocked.CompareExchange(ref _state, state + 1, state);
            if (observed == state) return;
            state = observed;
        }
    }

    /// <summary>A job finished and was recycled; called last, so a completed group has no job still touching its state (C4).</summary>
    internal void JobFinished() => Interlocked.Decrement(ref _state);

    /// <summary>A job failed: its failure waits on the group's stack for one observer to report it, and only then does the job stop counting (C4).</summary>
    internal void JobFailed(JobState job, AggregateException failure)
    {
        Interlocked.CompareExchange(ref _firstFailure, failure, null);
        var node = new FailedJob(job);
        while (true)
        {
            var head = Volatile.Read(ref _failedJobs);
            node.Next = head;
            if (Interlocked.CompareExchange(ref _failedJobs, node, head) == head) break;
        }

        Interlocked.Decrement(ref _state);
    }

    /// <summary>Reports the failures of finished jobs that no handle has reported yet; with none, this is one read.</summary>
    public void ThrowPendingFailures()
    {
        if (Volatile.Read(ref _failedJobs) is null) return;
        if (TakeFailures() is { } failures) throw new AggregateException(failures);
    }

    /// <summary>Closes the group to new jobs, waits for the jobs it has and reports their failures. Closing a closed group throws.</summary>
    public void CompleteAndClose()
    {
        ObjectDisposedException.ThrowIf((Interlocked.Or(ref _state, ClosedBit) & ClosedBit) != 0, this);

        try
        {
            Complete();
        }
        finally
        {
            Scheduler.GroupClosed(this);
        }
    }

    /// <summary>Waits until no job of the group is running, helping with queued work as a job handle does, then reports the failures not yet reported.</summary>
    public void Complete()
    {
        var waiter = CompletionWaiter.Create();
        var profile = SchedulerProfiler.Begin();
        var waited = false;
        try
        {
            while ((Volatile.Read(ref _state) & ActiveMask) != 0)
            {
                waited = true;
                waiter.Wait();
            }
        }
        finally
        {
            profile.End(ProfileEventKind.Wait, SchedulerProfiler.JobGroupNameId, waited);
        }

        if (TakeFailures() is { } failures) throw new AggregateException(failures);
    }

    /// <summary>Takes the whole failed stack and reports every job whose failure no handle has claimed; claimed ones are skipped.</summary>
    private List<Exception>? TakeFailures()
    {
        List<Exception>? failures = null;
        for (var node = Interlocked.Exchange(ref _failedJobs, null); node is not null; node = node.Next)
            if (node.Job.TryClaimFailure(out var failure)) (failures ??= []).AddRange(failure!.InnerExceptions);
        return failures;
    }

    /// <summary>One failed job on the group's stack. Nodes are allocated per failure and never reused, so the stack has no ABA problem.</summary>
    private sealed class FailedJob(JobState job)
    {
        internal JobState Job { get; } = job;

        internal FailedJob? Next { get; set; }
    }
}
