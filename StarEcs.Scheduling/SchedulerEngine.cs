using System.Runtime.CompilerServices;

namespace StarEcs.Scheduling;

internal sealed unsafe class SchedulerEngine : IDisposable
{
    /// <summary>The most work items the shared concurrent queue holds; a producer that finds it full runs the work itself (lock-free job completion spec C7, D18).</summary>
    internal const int ConcurrentQueueCapacity = 4_096;

    private readonly SchedulerAffinityPlan? _affinityPlan;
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

    internal SchedulerEngine(SchedulerThreadingMode mode, int workerCount = 0, int directQueueCapacity = DirectMailboxStorage.DefaultCapacity)
    {
        if (mode is not SchedulerThreadingMode.SingleThreaded and not SchedulerThreadingMode.MultiThreaded)
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var singleThreaded = mode == SchedulerThreadingMode.SingleThreaded;
        if (singleThreaded)
        {
            workerCount = 0;
        }
        else if (workerCount == 0)
        {
            workerCount = Environment.ProcessorCount;
        }
        else if (workerCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount));
        }

        _mode = mode;
        _producerThreadId = Environment.CurrentManagedThreadId;
        _affinityPlan = singleThreaded ? null : SchedulerAffinityDetector.DetectPlan();
        DirectWorkerCount = singleThreaded ? 0 : GetDirectWorkerCount(workerCount, _affinityPlan);
        ConcurrentOnlyWorkerCount = singleThreaded ? 0 : _affinityPlan?.ConcurrentWorkerTarget is { } target
            ? Math.Min(workerCount - DirectWorkerCount, target.LogicalProcessorCount)
            : 0;
        _concurrentJobs = singleThreaded ? null : new BoundedQueue<SchedulerWorkItem>(ConcurrentQueueCapacity);
        _directStorage = DirectWorkerCount == 0
            ? null
            : new DirectMailboxStorage(DirectWorkerCount, directQueueCapacity);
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
                    SelectWorkerAffinity(_affinityPlan?.DirectWorkerTarget, workerIndex));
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
                    SelectWorkerAffinity(_affinityPlan?.ConcurrentWorkerTarget, concurrentIndex));
                createdWorkerCount++;
            }

            _concurrentWakeWorkers = CreateConcurrentWakeWorkers(
                _workers,
                DirectWorkerCount,
                ConcurrentOnlyWorkerCount,
                _concurrentJobs is not null);

            if (_affinityPlan is { } affinityPlan)
            {
                _previousMainAffinity = SchedulerAffinity.ApplyToCurrentThread(affinityPlan.MainThreadTarget);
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

    internal bool Is3dCacheRestricted => _affinityPlan.HasValue;

    internal int DirectAffinityLogicalProcessorCount =>
        _affinityPlan?.DirectWorkerTarget.LogicalProcessorCount ?? Environment.ProcessorCount;

    internal nuint MainAffinityProcessorMask => _affinityPlan?.MainThreadTarget.ProcessorMask ?? 0;

    internal ushort MainAffinityProcessorGroup => _affinityPlan?.MainThreadTarget.Group ?? 0;

    internal nuint DirectAffinityProcessorMask => _affinityPlan?.DirectWorkerTarget.ProcessorMask ?? 0;

    internal string AffinityDescription
    {
        get
        {
            if (_mode == SchedulerThreadingMode.SingleThreaded)
            {
                return "Single-threaded inline execution";
            }

            if (_affinityPlan is not { } plan)
            {
                return "Unrestricted: all workers use direct mailboxes";
            }
            var direct = $"3D cache CCD: L3 {plan.Cache.CacheSizeInBytes / (1_024 * 1_024)} MiB, group {plan.Cache.Group}, " +
                $"main mask 0x{plan.MainThreadTarget.ProcessorMask:X}, direct mask 0x{plan.DirectWorkerTarget.ProcessorMask:X}";
            return ConcurrentOnlyWorkerCount != 0 && plan.ConcurrentWorkerTarget is { } concurrent
                ? $"{direct}; concurrent group {concurrent.Group}, mask 0x{concurrent.ProcessorMask:X}"
                : direct;
        }
    }

    /// <summary>
    /// Publishes a job's indices as <see cref="GetInitialRangeCount"/> initial ranges, sized by <paramref name="granularity"/>. A job left with one range runs
    /// here, on the calling thread, without stealing, so it has finished when this returns (lock-free job completion spec C11, D10), as every job does in
    /// single-threaded mode (C9).
    /// </summary>
    internal void PublishRange(int start, int end, delegate* managed<int, int, nint, void> execute, nint context, JobGranularity granularity)
    {
        if (execute == null)
        {
            throw new ArgumentNullException(nameof(execute));
        }

        if (end <= start)
        {
            throw new ArgumentOutOfRangeException(nameof(end));
        }

        if (granularity.BlockSize <= 0 || granularity.MinimumRangeLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(granularity));
        }

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        var rangeLength = (long)end - start;
        var initialRangeCount = _workers.Length == 0 ? 1 : GetInitialRangeCount(rangeLength, granularity.MinimumRangeLength, _workers.Length);
        if (initialRangeCount == 1)
        {
            new JobState(unchecked((ulong)context)).RetainRange();
            Execute(new SchedulerWorkItem(start, end, execute, context));
            return;
        }

        var rangeSize = rangeLength / initialRangeCount;
        var largerRangeCount = rangeLength % initialRangeCount;
        var useDirectQueues = Environment.CurrentManagedThreadId == _producerThreadId;
        long nextStart = start;

        for (var rangeIndex = 0; rangeIndex < initialRangeCount; rangeIndex++)
        {
            var nextEnd = nextStart + rangeSize + (rangeIndex < largerRangeCount ? 1 : 0);
            var item = new SchedulerWorkItem((int)nextStart, (int)nextEnd, execute, context, granularity.BlockSize);
            new JobState(unchecked((ulong)context)).RetainRange();
            try
            {
                SchedulePublishedRange(item, rangeIndex, useDirectQueues);
            }
            catch
            {
                new JobState(unchecked((ulong)context)).CompleteRange(null);
                throw;
            }

            nextStart = nextEnd;
        }
    }

    /// <summary>How many ranges a job of <paramref name="length"/> indices starts with: one per <paramref name="minimumRangeLength"/>, from one up to one per worker.</summary>
    internal static int GetInitialRangeCount(long length, int minimumRangeLength, int workerCount) => (int)Math.Clamp(length / minimumRangeLength, 1, workerCount);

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

    internal bool IsWorkerWaiting(int workerIndex) => _workers[workerIndex].IsWaiting;

    internal long GetWorkerWakeSignalCount(int workerIndex) => _workers[workerIndex].WakeSignalCount;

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

    internal bool TryExecuteConcurrentForCompletion() => TryExecuteConcurrent();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute(SchedulerWorkItem item)
    {
        Exception? failure = null;
        try
        {
            if (item.StealPollInterval == 0) item.Execute();
            else ExecuteStealable(item);
        }
        catch (Exception exception) { failure = exception; }
        finally { new JobState(unchecked((ulong)item.Context)).CompleteRange(failure); }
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void DonateTail(SchedulerWorkItem item, int start, ref int end)
    {
        var remainingLength = (long)end - start;
        if (remainingLength < 2)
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
    private bool TryExecuteConcurrent()
    {
        if (!TryTakeConcurrent(out var item))
        {
            return false;
        }

        Execute(item);
        return true;
    }

    private void SchedulePublishedRange(SchedulerWorkItem item, int rangeIndex, bool useDirectQueues)
    {
        if (useDirectQueues)
        {
            ScheduleInitialRange(item, rangeIndex);
            return;
        }

        if (_concurrentJobs is null)
        {
            ThrowWrongProducerThread();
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

    private void ScheduleInitialRange(SchedulerWorkItem item, int rangeIndex)
    {
        var directWorkerIndex = -1;
        if (rangeIndex < DirectWorkerCount &&
            _directDispatcher is not null &&
            _directDispatcher.TryEnqueue(item, out directWorkerIndex))
        {
            _workers[directWorkerIndex].SignalIfWaiting();
            return;
        }

        if (_concurrentJobs is not null)
        {
            EnqueueConcurrentOrRun(item);
            return;
        }

        while (!_directDispatcher!.TryEnqueue(item, out directWorkerIndex))
        {
            WorkerIdleBackoff.LowPowerPause();
        }

        _workers[directWorkerIndex].SignalIfWaiting();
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
    {
        throw new ObjectDisposedException(nameof(Scheduler));
    }


}
