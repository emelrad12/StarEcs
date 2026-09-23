using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace StarEcs.Scheduling;

internal sealed unsafe class SchedulerEngine : IDisposable
{
    internal const int DefaultStealPollInterval = 32;

    private readonly SchedulerAffinityPlan? _affinityPlan;
    private readonly ConcurrentQueue<SchedulerWorkItem>? _concurrentJobs;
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
        _concurrentJobs = singleThreaded ? null : new ConcurrentQueue<SchedulerWorkItem>();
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

    internal void PublishRange(
        int start,
        int end,
        delegate* managed<int, int, nint, void> execute,
        nint context,
        int stealPollInterval = DefaultStealPollInterval)
    {
        if (execute == null)
        {
            throw new ArgumentNullException(nameof(execute));
        }

        if (end <= start)
        {
            throw new ArgumentOutOfRangeException(nameof(end));
        }

        if (stealPollInterval <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stealPollInterval));
        }

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        if (_workers.Length == 0)
        {
            new JobState(unchecked((ulong)context)).RetainRange();
            var item = new SchedulerWorkItem(start, end, execute, context);
            Execute(item);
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
            var item = new SchedulerWorkItem((int)nextStart, (int)nextEnd, execute, context, effectiveStealPollInterval);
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

        var concurrentJobs = _concurrentJobs!;
        var previousEnd = end;
        var split = (int)(start + (remainingLength / 2));
        end = split;
        new JobState(unchecked((ulong)item.Context)).RetainRange();

        try
        {
            concurrentJobs.Enqueue(item.Slice(split, previousEnd));
        }
        catch
        {
            end = previousEnd;
            new JobState(unchecked((ulong)item.Context)).CompleteRange(null);

            throw;
        }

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
