using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.StarSchedulerInternals;

internal struct WorkerIdleBackoff
{
    internal const int BusyWaitMilliseconds = 1;
    internal const int TimestampCheckInterval = 64;
    internal static readonly int SleepMilliseconds = 10;

    private readonly long _busyWaitTicks;
    private long _sleepAtTimestamp;

    internal WorkerIdleBackoff(long timestampFrequency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timestampFrequency);
        _busyWaitTicks = Math.Max(1, timestampFrequency / 1_000 * BusyWaitMilliseconds);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Begin(long timestamp)
    {
        _sleepAtTimestamp = timestamp + _busyWaitTicks;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal readonly bool ShouldSleep(long timestamp)
    {
        return timestamp >= _sleepAtTimestamp;
    }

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

    internal static WorkerIdleBackoff CreateForCurrentPlatform()
    {
        return new(Stopwatch.Frequency);
    }
}
