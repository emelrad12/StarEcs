using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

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

    internal int Start { get; }

    internal int End { get; }

    internal nint Context { get; }

    internal int StealPollInterval { get; }

    internal delegate* managed<int, int, nint, void> ExecutePointer => _execute;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute() => _execute(Start, End, Context);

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void LowPowerPause()
    {
        if (X86Base.IsSupported)
        {
            X86Base.Pause();
            return;
        }

        Thread.SpinWait(1);
    }

    internal static WorkerIdleBackoff CreateForCurrentPlatform() => new(Stopwatch.Frequency);
}
