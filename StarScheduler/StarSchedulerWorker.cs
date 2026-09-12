using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace StarEcs.StarSchedulerInternals;

internal sealed class StarSchedulerWorker
{
    private readonly SpscJobQueue _queue;
    private readonly Thread _thread;
    private Exception? _unhandledException;
    private int _stopRequested;

    internal StarSchedulerWorker(int workerIndex, SpscJobQueue queue)
    {
        _queue = queue;
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = $"StarScheduler Worker {workerIndex}",
        };
    }

    internal Exception? UnhandledException => Volatile.Read(ref _unhandledException);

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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Run()
    {
        var idleBackoff = WorkerIdleBackoff.CreateForCurrentPlatform();
        idleBackoff.Begin(Stopwatch.GetTimestamp());

        var timestampChecksRemaining = WorkerIdleBackoff.TimestampCheckInterval;
        var sleeping = false;
        var executedWork = false;

        while (true)
        {
            if (_queue.TryDequeue(out var item))
            {
                try
                {
                    item.Execute();
                }
                catch (Exception exception)
                {
                    Interlocked.CompareExchange(ref _unhandledException, exception, null);
                }

                _queue.MarkCompleted();
                executedWork = true;
                continue;
            }

            // Stop only after the producer has been closed and this queue is drained.
            if (Volatile.Read(ref _stopRequested) != 0)
            {
                return;
            }

            if (executedWork)
            {
                idleBackoff.Begin(Stopwatch.GetTimestamp());
                timestampChecksRemaining = WorkerIdleBackoff.TimestampCheckInterval;
                sleeping = false;
                executedWork = false;
            }

            if (sleeping)
            {
                Thread.Sleep(WorkerIdleBackoff.SleepMilliseconds);
                continue;
            }

            WorkerIdleBackoff.LowPowerPause();
            timestampChecksRemaining--;

            if (timestampChecksRemaining != 0)
            {
                continue;
            }

            timestampChecksRemaining = WorkerIdleBackoff.TimestampCheckInterval;
            sleeping = idleBackoff.ShouldSleep(Stopwatch.GetTimestamp());
        }
    }
}
