using System.Diagnostics;
using System.Runtime.CompilerServices;
using StarEcs.StarSchedulerVariants.ConcurrentQueue;

namespace StarEcs.StarSchedulerVariants.DirectThread;

internal sealed unsafe class DirectThreadWorker
{
    private readonly ThreadAffinityTarget? _affinityTarget;
    private readonly DirectExceptionRegistry _exceptions;
    private readonly DirectSpscJobQueue _queue;
    private readonly ManualResetEventSlim _startupComplete = new(false, spinCount: 0);
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _workAvailable = new(false, spinCount: 0);
    private ConcurrentQueueScheduler? _overflow;
    private int _isWaiting;
    private Exception? _startupException;
    private int _stopRequested;
    private long _wakeSignalCount;

    internal DirectThreadWorker(
        int workerIndex,
        DirectSpscJobQueue queue,
        DirectExceptionRegistry exceptions,
        ThreadAffinityTarget? affinityTarget)
    {
        _affinityTarget = affinityTarget;
        _exceptions = exceptions;
        _queue = queue;
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = $"DirectThreadScheduler Worker {workerIndex}",
        };
    }

    internal bool IsWaiting => Volatile.Read(ref _isWaiting) != 0;

    internal long WakeSignalCount => Volatile.Read(ref _wakeSignalCount);

    internal void Start()
    {
        _thread.Start();
    }

    internal void AttachOverflow(ConcurrentQueueScheduler overflow)
    {
        Volatile.Write(ref _overflow, overflow);
    }

    internal void RequestStop()
    {
        Volatile.Write(ref _stopRequested, 1);
        _workAvailable.Set();
    }

    internal void Join()
    {
        _thread.Join();
    }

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
        RunScheduler();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void RunScheduler()
    {
        var directCompletionBatcher = new DirectCompletionBatcher();
        var overflowCompletionBatcher = new CompletionBatcher();
        var idleBackoff = DirectWorkerIdleBackoff.CreateForCurrentPlatform();
        idleBackoff.Begin(Stopwatch.GetTimestamp());

        var timestampChecksRemaining = DirectWorkerIdleBackoff.TimestampCheckInterval;
        var sleeping = false;
        var executedWork = false;

        try
        {
            while (true)
            {
                if (_queue.TryDequeue(out var item))
                {
                    Execute(item, ref directCompletionBatcher);
                    executedWork = true;
                    continue;
                }

                directCompletionBatcher.Flush();

                var overflow = Volatile.Read(ref _overflow);
                if (overflow is not null && overflow.TryExecuteOne(ref overflowCompletionBatcher))
                {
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
                    Volatile.Write(ref _isWaiting, 1);
                    _workAvailable.Reset();

                    // A producer may have published before observing _isWaiting or may
                    // race with Reset. Rechecking after Reset prevents a lost wake-up.
                    if (_queue.TryDequeue(out item))
                    {
                        Volatile.Write(ref _isWaiting, 0);
                        Execute(item, ref directCompletionBatcher);
                        executedWork = true;
                        continue;
                    }

                    overflow = Volatile.Read(ref _overflow);
                    if (overflow is not null && overflow.TryExecuteOne(ref overflowCompletionBatcher))
                    {
                        Volatile.Write(ref _isWaiting, 0);
                        executedWork = true;
                        continue;
                    }

                    if (Volatile.Read(ref _stopRequested) != 0)
                    {
                        Volatile.Write(ref _isWaiting, 0);
                        return;
                    }

                    _workAvailable.Wait(DirectWorkerIdleBackoff.SleepMilliseconds);
                    Volatile.Write(ref _isWaiting, 0);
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
        finally
        {
            directCompletionBatcher.Flush();
            overflowCompletionBatcher.Flush();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Execute(DirectWorkItem item, ref DirectCompletionBatcher completionBatcher)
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
}
