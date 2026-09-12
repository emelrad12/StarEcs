using System.Runtime.CompilerServices;
using StarEcs.StarSchedulerInternals;

namespace StarEcs;

/// <summary>
/// A proof-of-concept, allocation-free dispatcher with one fixed SPSC queue per worker.
/// Scheduling is intentionally restricted to the thread that creates this instance.
/// </summary>
public sealed unsafe class StarScheduler : IDisposable
{
    /// <summary>The exact number of queued work items available to each worker.</summary>
    public const int QueueCapacityPerWorker = SpscJobQueue.Capacity;

    private readonly RoundRobinDispatcher _dispatcher;
    private readonly int _producerThreadId;
    private readonly SpscJobQueue[] _queues;
    private readonly StarSchedulerWorker[] _workers;
    private int _disposeState;

    /// <summary>
    /// Creates and starts the workers. Passing zero reserves the creating thread and
    /// creates one worker per remaining logical processor (or one on a single-core host).
    /// </summary>
    public StarScheduler(int workerCount = 0)
    {
        if (workerCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount), workerCount, "Worker count cannot be negative.");
        }

        if (workerCount == 0)
        {
            workerCount = Math.Max(1, Environment.ProcessorCount - 1);
        }

        _producerThreadId = Environment.CurrentManagedThreadId;
        _queues = new SpscJobQueue[workerCount];
        _workers = new StarSchedulerWorker[workerCount];
        var startedWorkerCount = 0;

        try
        {
            for (var workerIndex = 0; workerIndex < workerCount; workerIndex++)
            {
                var queue = new SpscJobQueue();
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

            throw;
        }
    }

    /// <summary>The number of dedicated worker threads.</summary>
    public int WorkerCount => _workers.Length;

    /// <summary>
    /// Returns the first exception thrown by a work item, if any. A fault does not stop
    /// a worker or prevent later work items from running.
    /// </summary>
    public Exception? FirstUnhandledWorkItemException
    {
        get
        {
            foreach (var worker in _workers)
            {
                if (worker.UnhandledException is { } exception)
                {
                    return exception;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Tries to publish a work item to the workers in round-robin order.
    /// Returns false when all eight slots on every worker are occupied.
    /// </summary>
    /// <remarks>
    /// The callback and state must remain valid until the callback has finished. The
    /// callback must be a managed static method. Only the creating thread may call this method.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TrySchedule(delegate* managed<nint, void> callback, nint state = default)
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

        return _dispatcher.TryEnqueue(new(callback, state));
    }

    /// <summary>
    /// Waits until every work item published before this call has finished executing.
    /// </summary>
    /// <remarks>
    /// Only the creating thread may call this method. Because that thread is the sole
    /// producer and is blocked here, each queue's published sequence remains stable
    /// while it is being awaited; no per-call snapshot allocation is required.
    /// </remarks>
    public void CompleteAllScheduled()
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
                WorkerIdleBackoff.LowPowerPause();
            }
        }
    }

    /// <summary>
    /// Stops accepting work, drains every per-worker queue, and joins all workers.
    /// A currently executing callback must return before this method can complete.
    /// </summary>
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

        foreach (var queue in _queues)
        {
            queue.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowWrongProducerThread()
    {
        throw new InvalidOperationException("StarScheduler has a single producer; schedule work only from the thread that created it.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
    {
        throw new ObjectDisposedException(nameof(StarScheduler));
    }
}
