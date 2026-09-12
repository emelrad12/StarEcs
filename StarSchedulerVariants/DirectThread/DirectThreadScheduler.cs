using System.Runtime.CompilerServices;
using StarEcs.StarSchedulerVariants.ConcurrentQueue;

namespace StarEcs.StarSchedulerVariants.DirectThread;

/// <summary>
/// Historical direct-dispatch scheduler: the creating thread publishes round-robin
/// into one fixed eight-item SPSC ring per worker.
/// </summary>
internal sealed unsafe class DirectThreadScheduler : IDisposable
{
    private readonly DirectThreadAffinityPlan? _affinityPlan;
    private readonly DirectRoundRobinDispatcher _dispatcher;
    private readonly DirectExceptionRegistry _exceptions = new();
    private readonly int _producerThreadId;
    private readonly DirectSpscJobQueue[] _queues;
    private readonly DirectThreadWorker[] _workers;
    private int _disposeState;
    private bool _mainAffinityApplied;
    private DirectThreadAffinity.WindowsGroupAffinity _previousMainAffinity;

    internal DirectThreadScheduler(
        int workerCount = 0,
        int queueCapacity = DirectSpscJobQueue.DefaultCapacity)
    {
        if (workerCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount), workerCount, "Worker count must be positive.");
        }

        _affinityPlan = DirectThreadAffinityDetector.DetectPlan();
        if (_affinityPlan is { } affinityPlan)
        {
            workerCount = Math.Min(workerCount, affinityPlan.WorkerTarget.LogicalProcessorCount);
        }

        _producerThreadId = Environment.CurrentManagedThreadId;
        _queues = new DirectSpscJobQueue[workerCount];
        _workers = new DirectThreadWorker[workerCount];
        var startedWorkerCount = 0;

        try
        {
            for (var workerIndex = 0; workerIndex < workerCount; workerIndex++)
            {
                var queue = new DirectSpscJobQueue(queueCapacity);
                _queues[workerIndex] = queue;
                _workers[workerIndex] = new(workerIndex, queue, _exceptions, _affinityPlan?.WorkerTarget);
            }

            _dispatcher = new(_queues);

            if (_affinityPlan is { } mainAffinityPlan)
            {
                _previousMainAffinity = DirectThreadAffinity.ApplyToCurrentThread(mainAffinityPlan.MainThreadTarget);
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

            foreach (var queue in _queues)
            {
                queue?.Dispose();
            }

            foreach (var worker in _workers)
            {
                worker?.Dispose();
            }

            RestoreMainThreadAffinity();

            throw;
        }
    }

    internal int WorkerCount => _workers.Length;

    internal int QueueCapacity => _queues[0].Capacity;

    internal bool Is3dCacheRestricted => _affinityPlan.HasValue;

    internal int WorkerAffinityLogicalProcessorCount => _affinityPlan?.WorkerTarget.LogicalProcessorCount ?? Environment.ProcessorCount;

    internal ThreadAffinityTarget? OverflowAffinityTarget => _affinityPlan?.OverflowWorkerTarget;

    internal nuint MainAffinityProcessorMask => _affinityPlan?.MainThreadTarget.ProcessorMask ?? 0;

    internal ushort MainAffinityProcessorGroup => _affinityPlan?.MainThreadTarget.Group ?? 0;

    internal nuint WorkerAffinityProcessorMask => _affinityPlan?.WorkerTarget.ProcessorMask ?? 0;

    internal string AffinityDescription => _affinityPlan is { } plan
        ? $"3D cache CCD: L3 {plan.Cache.CacheSizeInBytes / (1_024 * 1_024)} MiB, group {plan.Cache.Group}, main mask 0x{plan.MainThreadTarget.ProcessorMask:X}, worker mask 0x{plan.WorkerTarget.ProcessorMask:X}"
        : "Unrestricted: no asymmetric AMD 3D cache CCD detected";

    internal void AttachOverflow(ConcurrentQueueScheduler overflow)
    {
        ArgumentNullException.ThrowIfNull(overflow);

        foreach (var worker in _workers)
        {
            worker.AttachOverflow(overflow);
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

        if (Environment.CurrentManagedThreadId != _producerThreadId)
        {
            ThrowWrongProducerThread();
        }

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        if (!_dispatcher.TryEnqueue(new(start, end, execute, context, remainingJobs), out var workerIndex))
        {
            return false;
        }

        _workers[workerIndex].SignalIfWaiting();
        return true;
    }

    internal void Complete(int* remainingJobs)
    {
        if (remainingJobs == null)
        {
            ThrowNullCompletionPointer();
        }

        if (Environment.CurrentManagedThreadId != _producerThreadId)
        {
            ThrowWrongProducerThread();
        }

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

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

            DirectWorkerIdleBackoff.LowPowerPause();
        }

        _exceptions.ThrowIfAny((nint)remainingJobs);
    }

    public void Dispose()
    {
        if (Environment.CurrentManagedThreadId != _producerThreadId)
        {
            ThrowWrongProducerThread();
        }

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

            foreach (var worker in _workers)
            {
                worker.Join();
            }

            foreach (var worker in _workers)
            {
                worker.Dispose();
            }

            foreach (var queue in _queues)
            {
                queue.Dispose();
            }
        }
        finally
        {
            RestoreMainThreadAffinity();
        }
    }

    internal bool IsWorkerWaiting(int workerIndex)
    {
        return _workers[workerIndex].IsWaiting;
    }

    internal long GetWorkerWakeSignalCount(int workerIndex)
    {
        return _workers[workerIndex].WakeSignalCount;
    }

    private void RestoreMainThreadAffinity()
    {
        if (!_mainAffinityApplied)
        {
            return;
        }

        DirectThreadAffinity.RestoreCurrentThread(_previousMainAffinity);
        _mainAffinityApplied = false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowWrongProducerThread()
    {
        throw new InvalidOperationException("DirectThreadScheduler is single-producer; use only its creating thread.");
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
        throw new ObjectDisposedException(nameof(DirectThreadScheduler));
    }
}
