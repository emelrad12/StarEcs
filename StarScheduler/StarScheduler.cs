using System.Runtime.CompilerServices;
using StarEcs.StarSchedulerInternals;

namespace StarEcs;

/// <summary>
/// A bounded, allocation-free job scheduler for independent range jobs. Producers
/// own completion counters; there are no job handles or execution graphs.
/// </summary>
public sealed unsafe class StarScheduler : IDisposable
{
    private const int DefaultIncomingQueueCapacity = 65_536;
    private const int DefaultWorkerQueueCapacity = 32;
    private const int WorkerEventSpinCount = 2_047;
    private const int WorkerWaitMilliseconds = 100;

    private readonly ExceptionRegistry _exceptions = new();
    private readonly BoundedMpmcQueue _incomingQueue;
    private readonly ManualResetEventSlim _workAvailable = new(false, WorkerEventSpinCount);
    private readonly StarSchedulerWorker[] _workers;
    private int _disposeState;

    /// <summary>
    /// Creates the scheduler. Zero workers selects one worker per logical processor;
    /// a negative value creates no workers, which is useful for deterministic testing.
    /// Queue capacities must be powers of two.
    /// </summary>
    public StarScheduler(int workerCount = 0, int incomingQueueCapacity = DefaultIncomingQueueCapacity, int workerQueueCapacity = DefaultWorkerQueueCapacity)
    {
        if (workerCount == 0)
        {
            workerCount = Environment.ProcessorCount;
        }
        else if (workerCount < 0)
        {
            workerCount = 0;
        }

        ValidateQueueCapacity(workerQueueCapacity, nameof(workerQueueCapacity));

        _incomingQueue = new(incomingQueueCapacity);
        _workers = new StarSchedulerWorker[workerCount];
        var startedWorkerCount = 0;

        try
        {
            for (var workerIndex = 0; workerIndex < workerCount; workerIndex++)
            {
                _workers[workerIndex] = new(this, workerIndex, workerQueueCapacity);
            }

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

            _workAvailable.Set();

            for (var workerIndex = 0; workerIndex < startedWorkerCount; workerIndex++)
            {
                _workers[workerIndex].Join();
            }

            foreach (var worker in _workers)
            {
                worker?.Dispose();
            }

            _incomingQueue.Dispose();
            _workAvailable.Dispose();
            throw;
        }
    }

    /// <summary>The number of dedicated worker threads.</summary>
    public int WorkerCount => _workers.Length;

    /// <summary>
    /// Schedules one job. If the shared incoming queue is saturated, the calling
    /// producer executes the job synchronously instead. The completion counter must
    /// already include this job and remain valid until completion.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Schedule(int start, int end, delegate* managed<int, int, nint, void> execute, nint context, int* remainingJobs)
    {
        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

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

        var job = new QueuedJob(start, end, execute, context, remainingJobs);
        if (_incomingQueue.TryEnqueue(job))
        {
            _workAvailable.Set();
            return;
        }

        Execute(job);
    }

    /// <summary>
    /// Waits for the caller-owned counter to reach zero. While waiting, this thread
    /// executes incoming work and steals from worker-local queues. After all jobs
    /// finish, any exceptions associated with this counter are thrown together.
    /// </summary>
    public void Complete(int* remainingJobs)
    {
        if (remainingJobs == null)
        {
            ThrowNullCompletionPointer();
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

            if (!TryExecuteJobCore())
            {
                Thread.Yield();
            }
        }

        _exceptions.ThrowIfAny((nint)remainingJobs);
    }

    /// <summary>
    /// Executes one incoming or stolen job on the calling thread, if available.
    /// </summary>
    public bool TryExecuteJob()
    {
        if (Volatile.Read(ref _disposeState) != 0)
        {
            ThrowDisposed();
        }

        return TryExecuteJobCore();
    }

    /// <summary>
    /// Stops publication, drains available jobs, joins workers, and releases the
    /// preallocated queues. Callers must keep completion pointers valid until return.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        foreach (var worker in _workers)
        {
            worker.RequestStop();
        }

        _workAvailable.Set();

        while (TryExecuteJobCore())
        {
        }

        foreach (var worker in _workers)
        {
            worker.Join();
        }

        foreach (var worker in _workers)
        {
            worker.Dispose();
        }

        _workAvailable.Dispose();
        _incomingQueue.Dispose();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryTakeIncoming(out QueuedJob job)
    {
        return _incomingQueue.TryDequeue(out job);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TrySteal(int excludedWorkerIndex, out QueuedJob job)
    {
        var workers = _workers;
        for (var workerIndex = 0; workerIndex < workers.Length; workerIndex++)
        {
            if (workerIndex == excludedWorkerIndex)
            {
                continue;
            }

            if (workers[workerIndex].LocalQueue.TrySteal(out job))
            {
                return true;
            }
        }

        job = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute(QueuedJob job)
    {
        try
        {
            job.Execute();
        }
        catch (Exception exception)
        {
            _exceptions.Record((nint)job.RemainingJobs, exception);
        }
        finally
        {
            Interlocked.Decrement(ref *job.RemainingJobs);
        }
    }

    internal void ResetWorkAvailable()
    {
        _workAvailable.Reset();
    }

    internal void SignalWorkAvailable()
    {
        _workAvailable.Set();
    }

    internal void WaitForWork()
    {
        _workAvailable.Wait(WorkerWaitMilliseconds);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryExecuteJobCore()
    {
        if (_incomingQueue.TryDequeue(out var job) || TrySteal(-1, out job))
        {
            Execute(job);
            return true;
        }

        return false;
    }

    private static void ValidateQueueCapacity(int capacity, string parameterName)
    {
        if (capacity < 2 || (capacity & (capacity - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, capacity, "Queue capacity must be a power of two greater than or equal to two.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
    {
        throw new ObjectDisposedException(nameof(StarScheduler));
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
}
