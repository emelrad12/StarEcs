using System.Runtime.CompilerServices;

namespace StarEcs.StarSchedulerInternals;

internal sealed class StarSchedulerWorker : IDisposable
{
    private readonly int _workerIndex;
    private readonly StarScheduler _scheduler;
    private readonly Thread _thread;
    private int _stopRequested;

    internal StarSchedulerWorker(StarScheduler scheduler, int workerIndex, int queueCapacity)
    {
        _scheduler = scheduler;
        _workerIndex = workerIndex;
        LocalQueue = new(queueCapacity);
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = $"StarScheduler Worker {workerIndex}",
        };
    }

    internal FixedWorkStealingQueue LocalQueue { get; }

    internal void Start()
    {
        _thread.Start();
    }

    internal void RequestStop()
    {
        Volatile.Write(ref _stopRequested, 1);
    }

    internal void Join()
    {
        _thread.Join();
    }

    public void Dispose()
    {
        LocalQueue.Dispose();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Run()
    {
        while (true)
        {
            if (TryAcquireJob(out var job))
            {
                _scheduler.Execute(job);
                continue;
            }

            if (Volatile.Read(ref _stopRequested) != 0)
            {
                return;
            }

            // Reset before the second check. A producer racing after the check sets
            // the event; work found by this worker sets it again for other workers.
            _scheduler.ResetWorkAvailable();

            if (TryAcquireJob(out job))
            {
                _scheduler.SignalWorkAvailable();
                _scheduler.Execute(job);
                continue;
            }

            if (Volatile.Read(ref _stopRequested) != 0)
            {
                return;
            }

            _scheduler.WaitForWork();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryAcquireJob(out QueuedJob job)
    {
        while (LocalQueue.HasCapacity && _scheduler.TryTakeIncoming(out var incomingJob))
        {
            if (!LocalQueue.TryPushBottom(incomingJob))
            {
                job = incomingJob;
                return true;
            }
        }

        if (LocalQueue.TryPopBottom(out job))
        {
            return true;
        }

        return _scheduler.TrySteal(_workerIndex, out job);
    }
}
