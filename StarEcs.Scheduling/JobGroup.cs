namespace StarEcs.Scheduling;

public sealed class JobGroup
{
    private readonly Lock _sync = new();
    private JobState _activeJobs;
    private JobState _failedJobs;
    private bool _closed;

    internal JobGroup(SchedulerEngine engine, bool isDefault)
    {
        Engine = engine;
        IsDefault = isDefault;
    }

    internal SchedulerEngine Engine { get; }

    internal bool IsDefault { get; }

    internal void Register(JobState job)
    {
        ThrowPendingFailures();
        lock (_sync)
        {
            if (_closed)
            {
                throw new ObjectDisposedException(nameof(JobGroup));
            }

            job.ActiveNext = _activeJobs;
            if (!_activeJobs.IsNull)
            {
                _activeJobs.ActivePrevious = job;
            }

            _activeJobs = job;
            job.IsActiveTracked = true;
        }
    }

    internal void JobFinishing(JobState job)
    {
        lock (_sync)
        {
            if (job.IsFailureObserved)
            {
                return;
            }

            job.FailedNext = _failedJobs;
            if (!_failedJobs.IsNull)
            {
                _failedJobs.FailedPrevious = job;
            }

            _failedJobs = job;
            job.IsFailureTracked = true;
        }
    }

    internal void JobReleased(JobState job)
    {
        lock (_sync)
        {
            if (job.IsActiveTracked)
            {
                if (job.ActivePrevious.IsNull)
                {
                    _activeJobs = job.ActiveNext;
                }
                else
                {
                    job.ActivePrevious.ActiveNext = job.ActiveNext;
                }

                if (!job.ActiveNext.IsNull)
                {
                    job.ActiveNext.ActivePrevious = job.ActivePrevious;
                }

                job.ActivePrevious = default;
                job.ActiveNext = default;
                job.IsActiveTracked = false;
            }

            RemoveFailedJob(job);
        }
    }

    internal void FailureObserved(JobState job)
    {
        lock (_sync)
        {
            RemoveFailedJob(job);
        }
    }

    public void ThrowPendingFailures()
    {
        List<Exception>? failures = null;
        while (true)
        {
            JobState job;
            lock (_sync)
            {
                job = _failedJobs;
            }

            if (job.IsNull)
            {
                break;
            }

            if (job.ObservePendingFailure() is { } failure)
            {
                (failures ??= []).AddRange(failure.InnerExceptions);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException(failures);
        }
    }

    public void CompleteAndClose()
    {
        lock (_sync)
        {
            if (_closed)
            {
                throw new ObjectDisposedException(nameof(JobGroup));
            }

            _closed = true;
        }

        try
        {
            Complete();
        }
        finally
        {
            Scheduler.GroupClosed(this);
        }
    }

    public void Complete()
    {
        List<Exception>? failures = null;
        while (true)
        {
            JobState job;
            lock (_sync)
            {
                job = _activeJobs;
            }

            if (job.IsNull)
            {
                break;
            }

            if (job.Consume(onlyUnobserved: true, ignoreReleased: true) is { } failure)
            {
                (failures ??= []).AddRange(failure.InnerExceptions);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException(failures);
        }
    }

    private void RemoveFailedJob(JobState job)
    {
        if (!job.IsFailureTracked)
        {
            return;
        }

        if (job.FailedPrevious.IsNull)
        {
            _failedJobs = job.FailedNext;
        }
        else
        {
            job.FailedPrevious.FailedNext = job.FailedNext;
        }

        if (!job.FailedNext.IsNull)
        {
            job.FailedNext.FailedPrevious = job.FailedPrevious;
        }

        job.FailedPrevious = default;
        job.FailedNext = default;
        job.IsFailureTracked = false;
    }
}
