using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace StarEcs.Scheduling;

internal sealed unsafe class Scheduler : IDisposable
{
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

            var direct = $"3D cache CCD: L3 {plan.Cache.CacheSizeInBytes / (1_024 * 1_024)} MiB, group {plan.Cache.Group}, main mask 0x{plan.MainThreadTarget.ProcessorMask:X}, direct mask 0x{plan.DirectWorkerTarget.ProcessorMask:X}";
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute(SchedulerWorkItem item, ref CompletionBatcher completionBatcher)
    {
        completionBatcher.Prepare(item.RemainingJobs);

        try
        {
            item.Execute();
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
    private static void ThrowNegativeCompletionCount(int remaining)
    {
        throw new InvalidOperationException($"The completion counter became negative ({remaining}). It must equal the exact number of scheduled jobs.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
    {
        throw new ObjectDisposedException(nameof(Scheduler));
    }
}
