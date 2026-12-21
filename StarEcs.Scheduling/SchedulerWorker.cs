using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Scheduling;

internal sealed unsafe class SchedulerWorker
{
    /// <summary>The engine whose worker this thread is, or null on any other thread.</summary>
    [ThreadStatic]
    private static SchedulerEngine? t_engine;

    private readonly ThreadAffinityTarget? _affinityTarget;
    private readonly int _workerIndex;
    private DirectMailboxSlice _directQueue;
    private readonly bool _hasDirectQueue;
    private readonly SchedulerEngine _scheduler;
    private readonly ManualResetEventSlim _startupComplete = new(false, spinCount: 0);
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _workAvailable = new(false, spinCount: 0);
    private int _isWaiting;
    private Exception? _startupException;
    private int _stopRequested;

    internal SchedulerWorker(
        SchedulerEngine scheduler,
        int workerIndex,
        bool hasDirectQueue,
        DirectMailboxSlice directQueue,
        ThreadAffinityTarget? affinityTarget)
    {
        _scheduler = scheduler;
        _workerIndex = workerIndex;
        _hasDirectQueue = hasDirectQueue;
        _directQueue = directQueue;
        _affinityTarget = affinityTarget;
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = $"Scheduler Worker {workerIndex}",
        };
    }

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

    /// <summary>Whether the calling thread is a worker of <paramref name="engine"/>.</summary>
    internal static bool IsWorkerOf(SchedulerEngine engine) => ReferenceEquals(t_engine, engine);

    internal void SignalIfWaiting()
    {
        if (Volatile.Read(ref _isWaiting) == 0)
        {
            return;
        }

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
        t_engine = _scheduler;
        SchedulerProfiler.AttachWorker(_workerIndex);
        var idleBackoff = WorkerIdleBackoff.CreateForCurrentPlatform();
        idleBackoff.Begin(Stopwatch.GetTimestamp());

        var timestampChecksRemaining = WorkerIdleBackoff.TimestampCheckInterval;
        var sleeping = false;
        var executedWork = false;
        SchedulerProfiler.BeginIdle(ProfileEventKind.Spinning);

        while (true)
        {
            if (TryTakeWork(out var item))
            {
                SchedulerProfiler.EndIdle();
                _scheduler.Execute(item);
                executedWork = true;
                continue;
            }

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
                SchedulerProfiler.BeginIdle(ProfileEventKind.Spinning);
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
                    SchedulerProfiler.EndIdle();
                    _scheduler.Execute(item);
                    executedWork = true;
                    continue;
                }

                if (Volatile.Read(ref _stopRequested) != 0)
                {
                    Volatile.Write(ref _isWaiting, 0);
                    return;
                }

                SchedulerProfiler.BeginIdle(ProfileEventKind.Sleeping);
                _workAvailable.Wait(WorkerIdleBackoff.SleepMilliseconds);
                Volatile.Write(ref _isWaiting, 0);
                SchedulerProfiler.BeginIdle(ProfileEventKind.Spinning);
                continue;
            }

            X86Base.Pause();
            timestampChecksRemaining--;

            if (timestampChecksRemaining != 0)
            {
                continue;
            }

            timestampChecksRemaining = WorkerIdleBackoff.TimestampCheckInterval;
            sleeping = idleBackoff.ShouldSleep(Stopwatch.GetTimestamp());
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
