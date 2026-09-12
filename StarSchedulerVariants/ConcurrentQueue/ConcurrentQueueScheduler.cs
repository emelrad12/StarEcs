using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using StarEcs.StarSchedulerVariants.DirectThread;

namespace StarEcs.StarSchedulerVariants.ConcurrentQueue;

/// <summary>
/// Experimental scheduler used to isolate the cost of a single
/// <see cref="ConcurrentQueue{T}"/> with no local queues or work stealing.
/// </summary>
internal sealed unsafe class ConcurrentQueueScheduler : IDisposable
{
    private const int WorkerEventSpinCount = 2_047;
    private const int WorkerWaitMilliseconds = 100;

    private readonly ExceptionRegistry _exceptions = new();
    private readonly ConcurrentQueue<QueuedJob> _jobs = new();
    private readonly ManualResetEventSlim _workAvailable = new(false, WorkerEventSpinCount);
    private readonly Worker[] _workers;
    private int _disposeState;

    internal ConcurrentQueueScheduler(int workerCount = 0, ThreadAffinityTarget? affinityTarget = null)
    {
        if (workerCount == 0)
        {
            workerCount = Environment.ProcessorCount;
        }
        else if (workerCount < 0)
        {
            workerCount = 0;
        }

        if (affinityTarget is { } target)
        {
            workerCount = Math.Min(workerCount, target.LogicalProcessorCount);
        }

        _workers = new Worker[workerCount];
        var startedWorkerCount = 0;

        try
        {
            for (var workerIndex = 0; workerIndex < workerCount; workerIndex++)
            {
                _workers[workerIndex] = new(this, workerIndex, affinityTarget);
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

            _workAvailable.Set();

            for (var workerIndex = 0; workerIndex < startedWorkerCount; workerIndex++)
            {
                _workers[workerIndex].Join();
            }

            foreach (var worker in _workers)
            {
                worker?.Dispose();
            }

            _workAvailable.Dispose();
            throw;
        }
    }

    internal int WorkerCount => _workers.Length;

    internal int PendingJobCount => _jobs.Count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryExecuteOne(ref CompletionBatcher completionBatcher)
    {
        if (!_jobs.TryDequeue(out var job))
        {
            completionBatcher.Flush();
            return false;
        }

        Execute(job, ref completionBatcher);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Schedule(int start, int end, delegate* managed<int, int, nint, void> execute, nint context, int* remainingJobs)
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

        _jobs.Enqueue(new(start, end, execute, context, remainingJobs));
        _workAvailable.Set();
    }

    internal void Complete(int* remainingJobs)
    {
        if (remainingJobs == null)
        {
            ThrowNullCompletionPointer();
        }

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

                if (TryExecuteOne(ref completionBatcher))
                {
                    continue;
                }

                Thread.Yield();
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
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        foreach (var worker in _workers)
        {
            worker.RequestStop();
        }

        _workAvailable.Set();

        var completionBatcher = new CompletionBatcher();
        while (TryExecuteOne(ref completionBatcher))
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
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Execute(QueuedJob job, ref CompletionBatcher completionBatcher)
    {
        completionBatcher.Prepare(job.RemainingJobs);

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
            completionBatcher.RecordCompletion();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDisposed()
    {
        throw new ObjectDisposedException(nameof(ConcurrentQueueScheduler));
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

    private sealed class Worker
    {
        private readonly ConcurrentQueueScheduler _scheduler;
        private readonly ThreadAffinityTarget? _affinityTarget;
        private readonly ManualResetEventSlim _startupComplete = new(false, spinCount: 0);
        private readonly Thread _thread;
        private Exception? _startupException;
        private int _stopRequested;

        internal Worker(
            ConcurrentQueueScheduler scheduler,
            int workerIndex,
            ThreadAffinityTarget? affinityTarget)
        {
            _scheduler = scheduler;
            _affinityTarget = affinityTarget;
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = $"ConcurrentQueueScheduler Worker {workerIndex}",
            };
        }

        internal void Start()
        {
            _thread.Start();
        }

        internal void RequestStop()
        {
            Volatile.Write(ref _stopRequested, 1);
        }

        internal void WaitForStartup()
        {
            _startupComplete.Wait();
            if (Volatile.Read(ref _startupException) is { } exception)
            {
                throw new InvalidOperationException($"{_thread.Name} could not apply its processor affinity.", exception);
            }
        }

        internal void Join()
        {
            _thread.Join();
        }

        internal void Dispose()
        {
            _startupComplete.Dispose();
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void Run()
        {
            try
            {
                if (_affinityTarget is { } affinityTarget)
                {
                    DirectThreadAffinity.ApplyToCurrentThread(affinityTarget);
                }
            }
            catch (Exception exception)
            {
                Volatile.Write(ref _startupException, exception);
                _startupComplete.Set();
                return;
            }

            _startupComplete.Set();
            var completionBatcher = new CompletionBatcher();

            try
            {
                while (true)
                {
                    if (_scheduler.TryExecuteOne(ref completionBatcher))
                    {
                        continue;
                    }

                    if (Volatile.Read(ref _stopRequested) != 0)
                    {
                        return;
                    }

                    _scheduler._workAvailable.Reset();

                    if (_scheduler.TryExecuteOne(ref completionBatcher))
                    {
                        _scheduler._workAvailable.Set();
                        continue;
                    }

                    if (Volatile.Read(ref _stopRequested) != 0)
                    {
                        return;
                    }

                    _scheduler._workAvailable.Wait(WorkerWaitMilliseconds);
                }
            }
            finally
            {
                completionBatcher.Flush();
            }
        }
    }
}
