using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

internal sealed class DirectThreadWorker
{
    private readonly DirectSpscJobQueue _queue;
    private readonly Thread _thread;
    private Exception? _unhandledException;
    private int _stopRequested;

    internal DirectThreadWorker(int workerIndex, DirectSpscJobQueue queue)
    {
        _queue = queue;
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = $"DirectThreadScheduler Worker {workerIndex}",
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
        var idleBackoff = DirectWorkerIdleBackoff.CreateForCurrentPlatform();
        idleBackoff.Begin(Stopwatch.GetTimestamp());

        var timestampChecksRemaining = DirectWorkerIdleBackoff.TimestampCheckInterval;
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

            if (Volatile.Read(ref _stopRequested) != 0)
            {
                return;
            }

            if (executedWork)
            {
                idleBackoff.Begin(Stopwatch.GetTimestamp());
                timestampChecksRemaining = DirectWorkerIdleBackoff.TimestampCheckInterval;
                sleeping = false;
                executedWork = false;
            }

            if (sleeping)
            {
                Thread.Sleep(DirectWorkerIdleBackoff.SleepMilliseconds);
                continue;
            }

            DirectWorkerIdleBackoff.LowPowerPause();
            timestampChecksRemaining--;

            if (timestampChecksRemaining != 0)
            {
                continue;
            }

            timestampChecksRemaining = DirectWorkerIdleBackoff.TimestampCheckInterval;
            sleeping = idleBackoff.ShouldSleep(Stopwatch.GetTimestamp());
        }
    }
}
