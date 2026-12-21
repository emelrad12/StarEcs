using System.Runtime.CompilerServices;

namespace StarEcs.Scheduling;

internal sealed unsafe class SchedulerEngine : IDisposable
{
    /// <summary>The most work items the shared concurrent queue holds; a producer that finds it full runs the work itself (lock-free job completion spec C7, D18).</summary>
    internal const int ConcurrentQueueCapacity = 4_096;

    private readonly BoundedQueue<SchedulerWorkItem>? _concurrentJobs;
    private readonly SchedulerWorker[] _concurrentWakeWorkers;
    private readonly DirectRoundRobinDispatcher? _directDispatcher;
    private readonly DirectMailboxStorage? _directStorage;
    private readonly SchedulerThreadingMode _mode;
    private readonly int _producerThreadId;
    private readonly SchedulerWorker[] _workers;
    private int _disposeState;
    private bool _mainAffinityApplied;
    private int _nextConcurrentWakeWorker = -1;
    private int _stealRequested;
    private SchedulerAffinity.WindowsGroupAffinity _previousMainAffinity;

    /// <summary>Starts one worker per logical processor, or none in single-threaded mode. <see cref="Scheduler.Initialize(SchedulerThreadingMode)"/> validates the mode.</summary>
    internal SchedulerEngine(SchedulerThreadingMode mode)
    {
        var singleThreaded = mode == SchedulerThreadingMode.SingleThreaded;
        var workerCount = singleThreaded ? 0 : Environment.ProcessorCount;
        _mode = mode;
        _producerThreadId = Environment.CurrentManagedThreadId;
        var affinityPlan = singleThreaded ? null : SchedulerAffinityDetector.DetectPlan();
        DirectWorkerCount = singleThreaded ? 0 : GetDirectWorkerCount(workerCount, affinityPlan);
        ConcurrentOnlyWorkerCount = singleThreaded ? 0 : affinityPlan?.ConcurrentWorkerTarget is { } target
            ? Math.Min(workerCount - DirectWorkerCount, target.LogicalProcessorCount)
            : 0;
        _concurrentJobs = singleThreaded ? null : new BoundedQueue<SchedulerWorkItem>(ConcurrentQueueCapacity);
        _directStorage = DirectWorkerCount == 0
            ? null
            : new DirectMailboxStorage(DirectWorkerCount);
        _directDispatcher = _directStorage is null
            ? null
            : new DirectRoundRobinDispatcher(_directStorage);

        _workers = new SchedulerWorker[DirectWorkerCount + ConcurrentOnlyWorkerCount];
        var createdWorkerCount = 0;
        var startedWorkerCount = 0;

        try
        {
            for (var workerIndex = 0; workerIndex < DirectWorkerCount; workerIndex++)
            {
                _workers[workerIndex] = new(
                    this,
                    workerIndex,
                    hasDirectQueue: true,
                    _directStorage!.GetWorkerSlice(workerIndex),
                    SelectWorkerAffinity(affinityPlan?.DirectWorkerTarget, workerIndex));
                createdWorkerCount++;
            }

            for (var concurrentIndex = 0; concurrentIndex < ConcurrentOnlyWorkerCount; concurrentIndex++)
            {
                var workerIndex = DirectWorkerCount + concurrentIndex;
                _workers[workerIndex] = new(
                    this,
                    workerIndex,
                    hasDirectQueue: false,
                    default,
                    SelectWorkerAffinity(affinityPlan?.ConcurrentWorkerTarget, concurrentIndex));
                createdWorkerCount++;
            }

            _concurrentWakeWorkers = CreateConcurrentWakeWorkers(
                _workers,
                DirectWorkerCount,
                ConcurrentOnlyWorkerCount,
                _concurrentJobs is not null);

            if (affinityPlan is { } plan)
            {
                _previousMainAffinity = SchedulerAffinity.ApplyToCurrentThread(plan.MainThreadTarget);
                _mainAffinityApplied = true;
            }

            foreach (var worker in _workers)
            {
                worker.Start();
                startedWorkerCount++;
            }

            foreach (var worker in _workers)
            {
                worker.WaitForStartup();
            }
        }
        catch
        {
            for (var workerIndex = 0; workerIndex < startedWorkerCount; workerIndex++)
            {
                _workers[workerIndex].RequestStop();
            }

            for (var workerIndex = 0; workerIndex < startedWorkerCount; workerIndex++)
            {
                _workers[workerIndex].Join();
            }

            for (var workerIndex = 0; workerIndex < createdWorkerCount; workerIndex++)
            {
                _workers[workerIndex].Dispose();
            }

            _directStorage?.Dispose();
            RestoreMainThreadAffinity();
            throw;
        }
    }

    internal int WorkerCount => _workers.Length;

    internal int DirectWorkerCount { get; }

    internal int ConcurrentOnlyWorkerCount { get; }

    /// <summary>
    /// The threads that can run a job scheduled from the calling thread: every worker, plus the calling thread unless it is a worker itself (runtime weight
    /// hints spec C3, D10). One in single-threaded mode.
    /// </summary>
    internal int AvailableThreads => _workers.Length + (SchedulerWorker.IsWorkerOf(this) ? 0 : 1);

    /// <summary>
    /// Publishes a job's indices as <see cref="JobSplit.GetRangeCount"/> ranges for <paramref name="nanoseconds"/> of work (runtime weight hints spec C3).
    /// The calling thread runs the first range before this returns and publishes the rest first, so the workers start meanwhile (C5). A job left with one
    /// range runs that way without stealing, so it has finished when this returns (lock-free job completion spec D10), as every job does in single-threaded
    /// mode (C9). <see cref="Scheduler.ScheduleRange{TJob}(JobGroup, TJob, int, int, long)"/> has checked the range and that this engine is running.
    /// </summary>
    internal void PublishRange(int start, int end, delegate* managed<int, int, nint, void> execute, nint context, long nanoseconds)
    {
        var rangeLength = (long)end - start;
        var rangeCount = JobSplit.GetRangeCount(rangeLength, nanoseconds, AvailableThreads);
        var job = new JobState(unchecked((ulong)context));
        if (rangeCount == 1)
        {
            job.RetainRange();
            Execute(new SchedulerWorkItem(start, end, execute, context));
            return;
        }

        var pollInterval = JobSplit.GetStealPollInterval(rangeLength, nanoseconds);
        var rangeSize = rangeLength / rangeCount;
        var largerRangeCount = rangeLength % rangeCount;
        var firstEnd = start + rangeSize + (largerRangeCount > 0 ? 1 : 0);
        var useDirectQueues = Environment.CurrentManagedThreadId == _producerThreadId;
        if (useDirectQueues && _directDispatcher is { } dispatcher)
        {
            job.RecordDirectRanges(dispatcher.NextPosition, Math.Min(rangeCount - 1, DirectWorkerCount));
        }

        var nextStart = firstEnd;
        for (var rangeIndex = 1; rangeIndex < rangeCount; rangeIndex++)
        {
            var nextEnd = nextStart + rangeSize + (rangeIndex < largerRangeCount ? 1 : 0);
            job.RetainRange();
            SchedulePublishedRange(new SchedulerWorkItem((int)nextStart, (int)nextEnd, execute, context, pollInterval), rangeIndex - 1, useDirectQueues);
            nextStart = nextEnd;
        }

        job.RetainRange();
        Execute(new SchedulerWorkItem(start, (int)firstEnd, execute, context, pollInterval));
    }

    /// <summary>
    /// Runs the ranges of <paramref name="job"/> that this producer put in worker mailboxes and no worker has started, while it waits for the job (runtime
    /// weight hints spec C5, D10). Only the producer publishes to mailboxes, and it is busy here, so no slot changes hands except by a claim; a slot holding
    /// another job's range, from a later rental of the same record, is left alone.
    /// </summary>
    internal void RunUnstartedDirectRanges(JobState job, int firstPosition, int count)
    {
        if (count == 0 || _directDispatcher is not { } dispatcher || Environment.CurrentManagedThreadId != _producerThreadId)
        {
            return;
        }

        var context = unchecked((nint)job.Id);
        for (var offset = 0; offset < count; offset++)
        {
            if (dispatcher.SlotAt(firstPosition, offset)->TryClaim(context, out var item))
            {
                Execute(item);
            }
        }
    }

    public void Dispose()
    {
        EnsureProducerThreadForDirect();

        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        try
        {
            foreach (var worker in _workers)
            {
                worker.RequestStop();
            }

            while (TryExecuteConcurrent()) { }

            foreach (var worker in _workers)
            {
                worker.Join();
            }

            foreach (var worker in _workers)
            {
                worker.Dispose();
            }

            _directStorage?.Dispose();
        }
        finally
        {
            RestoreMainThreadAffinity();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void RequestSteal()
    {
        if (_concurrentJobs is null)
        {
            return;
        }

        if (Volatile.Read(ref _stealRequested) == 0)
        {
            Volatile.Write(ref _stealRequested, 1);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryTakeConcurrent(out SchedulerWorkItem item)
    {
        var jobs = _concurrentJobs;
        if (jobs is not null)
        {
            return jobs.TryDequeue(out item);
        }

        item = default;
        return false;
    }

    /// <summary>
    /// Queues a detached item for any thread (worker-only threading spec C4): to the shared queue, or on this thread when the queue is full or the engine is
    /// single-threaded.
    /// </summary>
    internal void QueueDetached(delegate* managed<nint, void> run, nint context)
    {
        var item = SchedulerWorkItem.Detached(run, context);
        if (_concurrentJobs is null)
        {
            item.ExecuteDetached();
            return;
        }

        EnqueueConcurrentOrRun(item);
    }

    /// <summary>Runs one range and completes it, timing it as a <see cref="ProfileEventKind.Range"/> event when a worker records (scheduler profiler spec D2).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute(SchedulerWorkItem item)
    {
        if (item.IsDetached)
        {
            item.ExecuteDetached();
            return;
        }

        Exception? failure = null;
        var job = new JobState(unchecked((ulong)item.Context));
        var profile = SchedulerProfiler.Begin();
        try
        {
            try
            {
                if (item.StealPollInterval == 0) item.Execute();
                else ExecuteStealable(item);
            }
            finally
            {
                if (profile.IsActive) profile.End(ProfileEventKind.Range, job.NameId);
            }
        }
        catch (Exception exception) { failure = exception; }
        finally { job.CompleteRange(failure); }
    }
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ExecuteStealable(SchedulerWorkItem item)
    {
        var start = item.Start;
        var end = item.End;
        var pollInterval = item.StealPollInterval;

        while (start < end)
        {
            var blockEnd = (int)Math.Min((long)start + pollInterval, end);
            item.Execute(start, blockEnd);
            start = blockEnd;

            if (start != end && Volatile.Read(ref _stealRequested) != 0)
            {
                DonateTail(item, start, ref end);
            }
        }
    }

    /// <summary>
    /// Gives half of this range's remaining indices to a steal request, but only when at least two poll intervals remain: a smaller tail would hand over less
    /// than a poll interval of work, about what the handoff itself costs (runtime weight hints spec D14). The request stays set for a range that can give more.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void DonateTail(SchedulerWorkItem item, int start, ref int end)
    {
        var remainingLength = (long)end - start;
        if (remainingLength < 2L * item.StealPollInterval)
        {
            return;
        }

        if (Interlocked.Exchange(ref _stealRequested, 0) == 0)
        {
            return;
        }

        var split = (int)(start + (remainingLength / 2));
        var job = new JobState(unchecked((ulong)item.Context));
        job.RetainRange();
        if (!_concurrentJobs!.TryEnqueue(item.Slice(split, end)))
        {
            // A full queue keeps the tail with this worker (lock-free job completion spec C7); the range this worker still runs keeps the job alive.
            job.CompleteRange(null);
            return;
        }

        end = split;
        SignalConcurrentWorker();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryExecuteConcurrent()
    {
        if (!TryTakeConcurrent(out var item))
        {
            return false;
        }

        Execute(item);
        return true;
    }

    /// <summary>
    /// Hands one initial range to the workers: on the producer thread to the next direct mailbox while the ranges last and it has room, otherwise to the
    /// shared queue. Only a multi-threaded engine gets here, because a single-threaded job always has one range, so the shared queue exists.
    /// </summary>
    private void SchedulePublishedRange(SchedulerWorkItem item, int rangeIndex, bool useDirectQueues)
    {
        if (useDirectQueues && rangeIndex < DirectWorkerCount && _directDispatcher!.TryEnqueue(item, out var directWorkerIndex))
        {
            _workers[directWorkerIndex].SignalIfWaiting();
            return;
        }

        EnqueueConcurrentOrRun(item);
    }

    /// <summary>Queues <paramref name="item"/> for any thread, or runs it here when the queue is full (lock-free job completion spec C7).</summary>
    private void EnqueueConcurrentOrRun(SchedulerWorkItem item)
    {
        if (_concurrentJobs!.TryEnqueue(item))
        {
            SignalConcurrentWorker();
            return;
        }

        Execute(item);
    }

    private static int GetDirectWorkerCount(int workerCount, SchedulerAffinityPlan? affinityPlan) =>
        affinityPlan is { } plan ? Math.Min(workerCount, plan.DirectWorkerTarget.LogicalProcessorCount) : workerCount;

    private static SchedulerWorker[] CreateConcurrentWakeWorkers(
        SchedulerWorker[] workers,
        int directWorkerCount,
        int concurrentOnlyWorkerCount,
        bool concurrentEnabled)
    {
        if (!concurrentEnabled || workers.Length == 0)
        {
            return [];
        }

        return concurrentOnlyWorkerCount == 0
            ? workers
            : workers[directWorkerCount..];
    }

    private static ThreadAffinityTarget? SelectWorkerAffinity(
        ThreadAffinityTarget? target,
        int workerIndex)
    {
        return target is { } affinity
            ? SchedulerAffinityDetector.SelectLogicalProcessor(affinity, workerIndex)
            : null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SignalConcurrentWorker()
    {
        var workers = _concurrentWakeWorkers;
        if (workers.Length == 0)
        {
            return;
        }

        var next = unchecked((uint)Interlocked.Increment(ref _nextConcurrentWakeWorker));
        workers[(int)(next % (uint)workers.Length)].SignalIfWaiting();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureProducerThreadForDirect()
    {
        if (_mode == SchedulerThreadingMode.MultiThreaded && Environment.CurrentManagedThreadId != _producerThreadId)
        {
            ThrowWrongProducerThread();
        }
    }
    private void RestoreMainThreadAffinity()
    {
        if (!_mainAffinityApplied)
        {
            return;
        }

        SchedulerAffinity.RestoreCurrentThread(_previousMainAffinity);
        _mainAffinityApplied = false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowWrongProducerThread()
    {
        throw new InvalidOperationException("Direct scheduling is single-producer; use only the scheduler's creating thread.");
    }
}
