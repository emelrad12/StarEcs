using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Scheduling;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly unsafe struct SchedulerWorkItem
{
    private readonly delegate* managed<int, int, nint, void> _execute;

    internal SchedulerWorkItem(
        int start,
        int end,
        delegate* managed<int, int, nint, void> execute,
        nint context,
        int stealPollInterval = 0)
    {
        Start = start;
        End = end;
        _execute = execute;
        Context = context;
        StealPollInterval = stealPollInterval;
    }

    private SchedulerWorkItem(delegate* managed<nint, void> run, nint context)
    {
        _execute = (delegate* managed<int, int, nint, void>)run;
        Context = context;
        IsDetached = true;
    }

    /// <summary>An item with no job behind it, which runs <paramref name="run"/> once with <paramref name="context"/> (worker-only threading spec C4).</summary>
    internal static SchedulerWorkItem Detached(delegate* managed<nint, void> run, nint context) => new(run, context);

    internal int Start { get; }

    internal int End { get; }

    internal nint Context { get; }

    internal int StealPollInterval { get; }

    /// <summary>Whether this item has no job: <see cref="Context"/> belongs to its function, and nothing completes when it finishes.</summary>
    internal bool IsDetached { get; }

    internal delegate* managed<int, int, nint, void> ExecutePointer => _execute;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute() => _execute(Start, End, Context);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExecuteDetached() => ((delegate* managed<nint, void>)_execute)(Context);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute(int start, int end) => _execute(start, end, Context);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal SchedulerWorkItem Slice(int start, int end) =>
        new(start, end, _execute, Context, StealPollInterval);
}

internal struct WorkerIdleBackoff
{
    internal const int TimestampCheckInterval = 64;
    internal static readonly int SleepMilliseconds = 10;

    private readonly long _busyWaitTicks;
    private long _sleepAtTimestamp;

    private WorkerIdleBackoff(long timestampFrequency)
    {
        _busyWaitTicks = Math.Max(1, timestampFrequency / 1_000);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Begin(long timestamp)
    {
        _sleepAtTimestamp = timestamp + _busyWaitTicks;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal readonly bool ShouldSleep(long timestamp) => timestamp >= _sleepAtTimestamp;

    internal static WorkerIdleBackoff CreateForCurrentPlatform() => new(Stopwatch.Frequency);
}
