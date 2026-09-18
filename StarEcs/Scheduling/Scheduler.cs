using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace StarEcs.Scheduling;

internal sealed unsafe class Scheduler : IDisposable
{
    internal const int DefaultStealPollInterval = 32;
    private const SchedulerFeatures SupportedFeatures =
        SchedulerFeatures.Direct | SchedulerFeatures.Concurrent | SchedulerFeatures.SingleThreaded;

    private readonly SchedulerAffinityPlan? _affinityPlan;
    private readonly ConcurrentQueue<SchedulerWorkItem>? _concurrentJobs;
    private readonly SchedulerWorker[] _concurrentWakeWorkers;
    private readonly DirectRoundRobinDispatcher? _directDispatcher;
    private readonly DirectMailboxStorage? _directStorage;
    private readonly ExceptionRegistry _exceptions = new();
    private readonly SchedulerFeatures _features;
    private readonly int _producerThreadId;
    private readonly SchedulerWorker[] _workers;
    private int _disposeState;
    private bool _mainAffinityApplied;
    private int _nextConcurrentWakeWorker = -1;
    private int _rangeState;
    private int _stealRequested;
    private SchedulerAffinity.WindowsGroupAffinity _previousMainAffinity;

    internal Scheduler(
        SchedulerFeatures features,
        int workerCount = 0,
        int directQueueCapacity = DirectMailboxStorage.DefaultCapacity)
    {
        var singleThreaded = (features & SchedulerFeatures.SingleThreaded) != 0;
        if (features == SchedulerFeatures.None ||
            (features & ~SupportedFeatures) != 0 ||
            (singleThreaded && features != SchedulerFeatures.SingleThreaded))
        {
            throw new ArgumentOutOfRangeException(
                nameof(features),
                features,
                "Enable single-threaded, direct, concurrent, or direct with concurrent overflow.");
        }

        var directEnabled = (features & SchedulerFeatures.Direct) != 0;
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
            if (directEnabled)
            {
                throw new ArgumentOutOfRangeException(nameof(workerCount), workerCount, "Direct scheduling requires at least one worker.");
            }

            workerCount = 0;
        }

        _features = features;
        _producerThreadId = Environment.CurrentManagedThreadId;
        _affinityPlan = directEnabled ? SchedulerAffinityDetector.DetectPlan() : null;

        DirectWorkerCount = GetDirectWorkerCount(workerCount, directEnabled, _affinityPlan);
        ConcurrentOnlyWorkerCount = GetConcurrentOnlyWorkerCount(
            workerCount,
            DirectWorkerCount,
            features,
            _affinityPlan);

        _concurrentJobs = (features & SchedulerFeatures.Concurrent) != 0
            ? new ConcurrentQueue<SchedulerWorkItem>()
            : null;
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

    internal int PendingConcurrentJobCount => _concurrentJobs?.Count ?? 0;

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
            if (_features == SchedulerFeatures.SingleThreaded)
            {
                return "Single-threaded inline execution";
            }

            if (_affinityPlan is not { } plan)
            {
                return (_features & SchedulerFeatures.Direct) != 0
                    ? "Unrestricted: all workers use direct mailboxes"
                    : "Unrestricted: all workers use the concurrent queue";
            }

            var direct = $"3D cache CCD: L3 {plan.Cache.CacheSizeInBytes / (1_024 * 1_024)} MiB, group {plan.Cache.Group}, " +
                $"main mask 0x{plan.MainThreadTarget.ProcessorMask:X}, direct mask 0x{plan.DirectWorkerTarget.ProcessorMask:X}";
            return ConcurrentOnlyWorkerCount != 0 && plan.ConcurrentWorkerTarget is { } concurrent
                ? $"{direct}; concurrent group {concurrent.Group}, mask 0x{concurrent.ProcessorMask:X}"
                : direct;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TrySchedule(
        int start,
        int end,
        delegate* managed<int, int, nint, void> execute,
        nint context,
        int* remainingJobs)
    {
        if (execute == null)
        {
            ThrowNullCallback();
        }

        if (remainingJobs == null)
        {
            ThrowNullCompletionPointer();
        }

        if (end <= start)
        {
            ThrowInvalidRange(start, end);
        }

        EnsureProducerThreadForDirect();

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        var item = new SchedulerWorkItem(start, end, execute, context, remainingJobs);
        if (_features == SchedulerFeatures.SingleThreaded)
        {
            var completionBatcher = new CompletionBatcher();
            Execute(item, ref completionBatcher);
            completionBatcher.Flush();
            return true;
        }

        if (_directDispatcher is not null &&
            _directDispatcher.TryEnqueue(item, out var directWorkerIndex))
        {
            _workers[directWorkerIndex].SignalIfWaiting();
            return true;
        }

        var concurrentJobs = _concurrentJobs;
        if (concurrentJobs is null)
        {
            return false;
        }

        concurrentJobs.Enqueue(item);
        SignalConcurrentWorker();
        return true;
    }

    internal void RunRange(
        int start,
        int end,
        delegate* managed<int, int, nint, void> execute,
        nint context,
        int stealPollInterval = DefaultStealPollInterval)
    {
        if (execute == null)
        {
            ThrowNullCallback();
        }

        if (end <= start)
        {
            ThrowInvalidRange(start, end);
        }

        if (stealPollInterval <= 0)
        {
            ThrowInvalidStealPollInterval(stealPollInterval);
        }

        EnsureProducerThreadForDirect();

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        if (_workers.Length == 0)
        {
            var remainingJob = 1;
            TrySchedule(start, end, execute, context, &remainingJob);
            Complete(&remainingJob);
            return;
        }

        if (Interlocked.CompareExchange(ref _rangeState, 1, 0) != 0)
        {
            ThrowRangeAlreadyRunning();
        }

        var rangeLength = (long)end - start;
        var initialRangeCount = (int)Math.Min(rangeLength, _workers.Length);
        var remainingJobs = initialRangeCount;
        var scheduledRangeCount = 0;
        var effectiveStealPollInterval = _concurrentJobs is null ? 0 : stealPollInterval;

        try
        {
            Volatile.Write(ref _stealRequested, 0);
            var rangeSize = rangeLength / initialRangeCount;
            var largerRangeCount = rangeLength % initialRangeCount;
            long nextStart = start;

            for (var rangeIndex = 0; rangeIndex < initialRangeCount; rangeIndex++)
            {
                var nextEnd = nextStart + rangeSize + (rangeIndex < largerRangeCount ? 1 : 0);
                var item = new SchedulerWorkItem(
                    (int)nextStart,
                    (int)nextEnd,
                    execute,
                    context,
                    &remainingJobs,
                    effectiveStealPollInterval);
                ScheduleInitialRange(item, rangeIndex);
                scheduledRangeCount++;
                nextStart = nextEnd;
            }

            Volatile.Write(ref _rangeState, 2);
            Complete(&remainingJobs);
        }
        catch
        {
            var unscheduledRangeCount = initialRangeCount - scheduledRangeCount;
            if (unscheduledRangeCount != 0)
            {
                Interlocked.Add(ref remainingJobs, -unscheduledRangeCount);
            }

            Volatile.Write(ref _rangeState, 2);
            Complete(&remainingJobs);
            throw;
        }
        finally
        {
            Volatile.Write(ref _rangeState, 0);
            Volatile.Write(ref _stealRequested, 0);
        }
    }

    internal void PublishRange(
        int start,
        int end,
        delegate* managed<int, int, nint, void> execute,
        nint context,
        int stealPollInterval = DefaultStealPollInterval)
    {
        if (execute == null)
        {
            ThrowNullCallback();
        }

        if (end <= start)
        {
            ThrowInvalidRange(start, end);
        }

        if (stealPollInterval <= 0)
        {
            ThrowInvalidStealPollInterval(stealPollInterval);
        }

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        if (_workers.Length == 0)
        {
            global::StarEcs.JobScheduler.RetainRange(context);
            var item = new SchedulerWorkItem(start, end, execute, context, null);
            var completionBatcher = new CompletionBatcher();
            Execute(item, ref completionBatcher);
            return;
        }

        var rangeLength = (long)end - start;
        var initialRangeCount = (int)Math.Min(rangeLength, _workers.Length);
        var rangeSize = rangeLength / initialRangeCount;
        var largerRangeCount = rangeLength % initialRangeCount;
        var effectiveStealPollInterval = _concurrentJobs is null ? 0 : stealPollInterval;
        var useDirectQueues = Environment.CurrentManagedThreadId == _producerThreadId;
        long nextStart = start;

        for (var rangeIndex = 0; rangeIndex < initialRangeCount; rangeIndex++)
        {
            var nextEnd = nextStart + rangeSize + (rangeIndex < largerRangeCount ? 1 : 0);
            var item = new SchedulerWorkItem((int)nextStart, (int)nextEnd, execute, context, null, effectiveStealPollInterval);
            global::StarEcs.JobScheduler.RetainRange(context);
            try
            {
                SchedulePublishedRange(item, rangeIndex, useDirectQueues);
            }
            catch
            {
                global::StarEcs.JobScheduler.CompleteRange(context, null);
                throw;
            }

            nextStart = nextEnd;
        }
    }

    internal void Complete(int* remainingJobs)
    {
        if (remainingJobs == null)
        {
            ThrowNullCompletionPointer();
        }

        EnsureProducerThreadForDirect();

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        var completionBatcher = new CompletionBatcher();
        try
        {
            while (true)
            {
                var remaining = Volatile.Read(ref *remainingJobs);
                if (remaining == 0)
                {
                    break;
                }

                if (remaining < 0)
                {
                    ThrowNegativeCompletionCount(remaining);
                }

                if (TryExecuteConcurrent(ref completionBatcher))
                {
                    continue;
                }

                completionBatcher.Flush();
                RequestSteal();
                WorkerIdleBackoff.LowPowerPause();
            }
        }
        finally
        {
            completionBatcher.Flush();
        }

        _exceptions.ThrowIfAny((nint)remainingJobs);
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

            var completionBatcher = new CompletionBatcher();
            try
            {
                while (TryExecuteConcurrent(ref completionBatcher))
                {
                }
            }
            finally
            {
                completionBatcher.Flush();
            }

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

    internal bool TryExecuteConcurrentForCompletion()
    {
        var completionBatcher = new CompletionBatcher();
        try
        {
            return TryExecuteConcurrent(ref completionBatcher);
        }
        finally
        {
            completionBatcher.Flush();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute(SchedulerWorkItem item, ref CompletionBatcher completionBatcher)
    {
        if (item.RemainingJobs == null)
        {
            Exception? failure = null;
            try
            {
                if (item.StealPollInterval == 0)
                {
                    item.Execute();
                }
                else
                {
                    ExecuteStealable(item);
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                global::StarEcs.JobScheduler.CompleteRange(item.Context, failure);
            }

            return;
        }

        completionBatcher.Prepare(item.RemainingJobs);

        try
        {
            if (item.StealPollInterval == 0)
            {
                item.Execute();
            }
            else
            {
                ExecuteStealable(item);
            }
        }
        catch (Exception exception)
        {
            _exceptions.Record((nint)item.RemainingJobs, exception);
        }
        finally
        {
            completionBatcher.RecordCompletion();
        }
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

        var concurrentJobs = _concurrentJobs!;
        var previousEnd = end;
        var split = (int)(start + (remainingLength / 2));
        end = split;
        if (item.RemainingJobs == null)
        {
            global::StarEcs.JobScheduler.RetainRange(item.Context);
        }
        else
        {
            Interlocked.Increment(ref *item.RemainingJobs);
        }

        try
        {
            concurrentJobs.Enqueue(item.Slice(split, previousEnd));
        }
        catch
        {
            end = previousEnd;
            if (item.RemainingJobs == null)
            {
                global::StarEcs.JobScheduler.CompleteRange(item.Context, null);
            }
            else
            {
                Interlocked.Decrement(ref *item.RemainingJobs);
            }

            throw;
        }

        SignalConcurrentWorker();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryExecuteConcurrent(ref CompletionBatcher completionBatcher)
    {
        if (!TryTakeConcurrent(out var item))
        {
            return false;
        }

        Execute(item, ref completionBatcher);
        return true;
    }

    private void SchedulePublishedRange(SchedulerWorkItem item, int rangeIndex, bool useDirectQueues)
    {
        if (useDirectQueues)
        {
            ScheduleInitialRange(item, rangeIndex);
            return;
        }

        var concurrentJobs = _concurrentJobs;
        if (concurrentJobs is null)
        {
            ThrowWrongProducerThread();
            return;
        }

        concurrentJobs.Enqueue(item);
        SignalConcurrentWorker();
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

        var concurrentJobs = _concurrentJobs;
        if (concurrentJobs is not null)
        {
            concurrentJobs.Enqueue(item);
            SignalConcurrentWorker();
            return;
        }

        while (!_directDispatcher!.TryEnqueue(item, out directWorkerIndex))
        {
            WorkerIdleBackoff.LowPowerPause();
        }

        _workers[directWorkerIndex].SignalIfWaiting();
    }

    private static int GetDirectWorkerCount(
        int workerCount,
        bool directEnabled,
        SchedulerAffinityPlan? affinityPlan)
    {
        if (!directEnabled)
        {
            return 0;
        }

        return affinityPlan is { } plan
            ? Math.Min(workerCount, plan.DirectWorkerTarget.LogicalProcessorCount)
            : workerCount;
    }

    private static int GetConcurrentOnlyWorkerCount(
        int workerCount,
        int directWorkerCount,
        SchedulerFeatures features,
        SchedulerAffinityPlan? affinityPlan)
    {
        if ((features & SchedulerFeatures.Concurrent) == 0)
        {
            return 0;
        }

        if ((features & SchedulerFeatures.Direct) == 0)
        {
            return workerCount;
        }

        return affinityPlan?.ConcurrentWorkerTarget is { } target
            ? Math.Min(workerCount - directWorkerCount, target.LogicalProcessorCount)
            : 0;
    }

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
        if ((_features & SchedulerFeatures.Direct) != 0 &&
            Environment.CurrentManagedThreadId != _producerThreadId)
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
    private static void ThrowNullCallback()
    {
        throw new ArgumentNullException("execute");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNullCompletionPointer()
    {
        throw new ArgumentNullException("remainingJobs");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidRange(int start, int end)
    {
        throw new ArgumentOutOfRangeException(nameof(end), end, $"End must be greater than start ({start}).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidStealPollInterval(int stealPollInterval)
    {
        throw new ArgumentOutOfRangeException(
            nameof(stealPollInterval),
            stealPollInterval,
            "The steal poll interval must be positive.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNegativeCompletionCount(int remaining)
    {
        throw new InvalidOperationException($"The completion counter became negative ({remaining}). It must equal the exact number of scheduled jobs.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
    {
        throw new ObjectDisposedException(nameof(Scheduler));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowRangeAlreadyRunning()
    {
        throw new InvalidOperationException("Only one RunRange operation may execute at a time.");
    }
}
