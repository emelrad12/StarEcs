using System.Runtime.CompilerServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

/// <summary>
/// Historical direct-dispatch scheduler: the creating thread publishes round-robin
/// into one fixed eight-item SPSC ring per worker.
/// </summary>
internal sealed unsafe class DirectThreadScheduler : IDisposable
{
    private readonly DirectRoundRobinDispatcher _dispatcher;
    private readonly int _producerThreadId;
    private readonly DirectSpscJobQueue[] _queues;
    private readonly DirectThreadWorker[] _workers;
    private int _disposeState;

    internal DirectThreadScheduler(int workerCount = 0)
    {
        if (workerCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount), workerCount, "Worker count must be positive.");
        }

        _producerThreadId = Environment.CurrentManagedThreadId;
        _queues = new DirectSpscJobQueue[workerCount];
        _workers = new DirectThreadWorker[workerCount];
        var startedWorkerCount = 0;

        try
        {
            for (var workerIndex = 0; workerIndex < workerCount; workerIndex++)
            {
                var queue = new DirectSpscJobQueue();
                _queues[workerIndex] = queue;
                _workers[workerIndex] = new(workerIndex, queue);
            }

            _dispatcher = new(_queues);

            foreach (var worker in _workers)
            {
                worker.Start();
                startedWorkerCount++;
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

            throw;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TrySchedule(delegate* managed<nint, void> callback, nint state = default)
    {
        if (callback == null)
        {
            throw new ArgumentNullException(nameof(callback));
        }

        if (Environment.CurrentManagedThreadId != _producerThreadId)
        {
            ThrowWrongProducerThread();
        }

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        if (!_dispatcher.TryEnqueue(new(callback, state), out var workerIndex))
        {
            return false;
        }

        _workers[workerIndex].SignalIfWaiting();
        return true;
    }

    internal void CompleteAllScheduled()
    {
        if (Environment.CurrentManagedThreadId != _producerThreadId)
        {
            ThrowWrongProducerThread();
        }

        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        foreach (var queue in _queues)
        {
            var targetSequence = queue.PublishedSequence;
            while (queue.CompletedSequence < targetSequence)
            {
                DirectWorkerIdleBackoff.LowPowerPause();
            }
        }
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

    internal bool IsWorkerWaiting(int workerIndex)
    {
        return _workers[workerIndex].IsWaiting;
    }

    internal long GetWorkerWakeSignalCount(int workerIndex)
    {
        return _workers[workerIndex].WakeSignalCount;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowWrongProducerThread()
    {
        throw new InvalidOperationException("DirectThreadScheduler is single-producer; use only its creating thread.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
    {
        throw new ObjectDisposedException(nameof(DirectThreadScheduler));
    }
}
