using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace StarEcs.Scheduling;

internal sealed unsafe class SchedulerWorker
{
    private readonly ThreadAffinityTarget? _affinityTarget;
    private DirectMailboxSlice _directQueue;
    private readonly bool _hasDirectQueue;
    private readonly Scheduler _scheduler;
    private readonly ManualResetEventSlim _startupComplete = new(false, spinCount: 0);
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _workAvailable = new(false, spinCount: 0);
    private int _isWaiting;
    private Exception? _startupException;
    private int _stopRequested;
    private long _wakeSignalCount;

    internal SchedulerWorker(
        Scheduler scheduler,
        int workerIndex,
        bool hasDirectQueue,
        DirectMailboxSlice directQueue,
        ThreadAffinityTarget? affinityTarget)
    {
        _scheduler = scheduler;
        _hasDirectQueue = hasDirectQueue;
        _directQueue = directQueue;
        _affinityTarget = affinityTarget;
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = $"Scheduler Worker {workerIndex}",
        };
    }

    internal bool IsWaiting => Volatile.Read(ref _isWaiting) != 0;

    internal long WakeSignalCount => Volatile.Read(ref _wakeSignalCount);

    internal void Start() => _thread.Start();

    internal void RequestStop()
    {
        Volatile.Write(ref _stopRequested, 1);
        _workAvailable.Set();
    }

    internal void Join() => _thread.Join();

    internal void WaitForStartup()
    {
        _startupComplete.Wait();
        if (Volatile.Read(ref _startupException) is { } exception)
        {
            throw new InvalidOperationException($"{_thread.Name} could not apply its processor affinity.", exception);
        }
    }

    internal void SignalIfWaiting()
    {
        if (Volatile.Read(ref _isWaiting) == 0)
        {
            return;
        }

        Interlocked.Increment(ref _wakeSignalCount);
        _workAvailable.Set();
    }

    internal void Dispose()
    {
        _startupComplete.Dispose();
        _workAvailable.Dispose();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Run()
    {
        try
        {
            if (_affinityTarget is { } affinityTarget)
            {
                SchedulerAffinity.ApplyToCurrentThread(affinityTarget);
            }
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _startupException, exception);
            _startupComplete.Set();
            return;
        }

        _startupComplete.Set();
        RunScheduler();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void RunScheduler()
    {
        var completionBatcher = new CompletionBatcher();
        var idleBackoff = WorkerIdleBackoff.CreateForCurrentPlatform();
        idleBackoff.Begin(Stopwatch.GetTimestamp());

        var timestampChecksRemaining = WorkerIdleBackoff.TimestampCheckInterval;
        var sleeping = false;
        var executedWork = false;

        try
        {
            while (true)
            {
                if (TryTakeWork(out var item))
                {
                    _scheduler.Execute(item, ref completionBatcher);
                    executedWork = true;
                    continue;
                }

                completionBatcher.Flush();

                if (Volatile.Read(ref _stopRequested) != 0)
                {
                    return;
                }

                _scheduler.RequestSteal();

                if (executedWork)
                {
                    idleBackoff.Begin(Stopwatch.GetTimestamp());
                    timestampChecksRemaining = WorkerIdleBackoff.TimestampCheckInterval;
                    sleeping = false;
                    executedWork = false;
                }

                if (sleeping)
                {
                    Volatile.Write(ref _isWaiting, 1);
                    _workAvailable.Reset();

                    // Recheck after Reset so publication cannot be lost between the
                    // producer observing _isWaiting and this worker going to sleep.
                    if (TryTakeWork(out item))
                    {
                        Volatile.Write(ref _isWaiting, 0);
                        _scheduler.Execute(item, ref completionBatcher);
                        executedWork = true;
                        continue;
                    }

                    if (Volatile.Read(ref _stopRequested) != 0)
                    {
                        Volatile.Write(ref _isWaiting, 0);
                        return;
                    }

                    _workAvailable.Wait(WorkerIdleBackoff.SleepMilliseconds);
                    Volatile.Write(ref _isWaiting, 0);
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
        finally
        {
            completionBatcher.Flush();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryTakeWork(out SchedulerWorkItem item)
    {
        if (_hasDirectQueue && _directQueue.TryDequeue(out item))
        {
            return true;
        }

        return _scheduler.TryTakeConcurrent(out item);
    }
}
