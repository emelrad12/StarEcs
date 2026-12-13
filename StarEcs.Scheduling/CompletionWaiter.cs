using System.Diagnostics;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Scheduling;

/// <summary>
/// One thread waiting for a job or a group (lock-free job completion spec C5): each step runs a queued concurrent range if there is one, and otherwise asks a
/// busy worker to donate work and pauses. After about 1 ms without work, the same window as an idle worker (D1), it yields instead of pausing (D5). It never
/// sleeps and never takes a lock.
/// </summary>
internal struct CompletionWaiter
{
    private WorkerIdleBackoff _window;
    private int _checksRemaining;
    private bool _idle;
    private bool _yielding;

    internal static CompletionWaiter Create() => new() { _window = WorkerIdleBackoff.CreateForCurrentPlatform() };

    internal void Wait()
    {
        if (Scheduler.CurrentEngine is { } engine)
        {
            if (engine.TryExecuteConcurrentForCompletion())
            {
                _idle = false;
                _yielding = false;
                return;
            }

            engine.RequestSteal();
        }

        if (!_idle)
        {
            _idle = true;
            _window.Begin(Stopwatch.GetTimestamp());
            _checksRemaining = WorkerIdleBackoff.TimestampCheckInterval;
        }

        if (_yielding)
        {
            Thread.Yield();
            return;
        }

        X86Base.Pause();
        if (--_checksRemaining == 0)
        {
            _checksRemaining = WorkerIdleBackoff.TimestampCheckInterval;
            _yielding = _window.ShouldSleep(Stopwatch.GetTimestamp());
        }
    }
}
