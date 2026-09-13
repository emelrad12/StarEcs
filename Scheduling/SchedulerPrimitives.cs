using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Scheduling;

[Flags]
internal enum SchedulerFeatures
{
    None = 0,
    Direct = 1,
    Concurrent = 2,
    SingleThreaded = 4,
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly unsafe struct SchedulerWorkItem
{
    private readonly delegate* managed<int, int, nint, void> _execute;

    internal SchedulerWorkItem(
        int start,
        int end,
        delegate* managed<int, int, nint, void> execute,
        nint context,
        int* remainingJobs,
        int stealPollInterval = 0)
    {
        Start = start;
        End = end;
        _execute = execute;
        Context = context;
        RemainingJobs = remainingJobs;
        StealPollInterval = stealPollInterval;
    }

    internal int Start { get; }

    internal int End { get; }

    internal nint Context { get; }

    internal int* RemainingJobs { get; }

    internal int StealPollInterval { get; }

    internal delegate* managed<int, int, nint, void> ExecutePointer => _execute;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute() => _execute(Start, End, Context);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute(int start, int end) => _execute(start, end, Context);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal SchedulerWorkItem Slice(int start, int end) =>
        new(start, end, _execute, Context, RemainingJobs, StealPollInterval);
}

internal unsafe struct CompletionBatcher
{
    private int* _remainingJobs;
    private int _pendingCompletions;

    internal readonly int PendingCompletions => _pendingCompletions;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Prepare(int* remainingJobs)
    {
        if (_remainingJobs == remainingJobs)
        {
            return;
        }

        Flush();
        _remainingJobs = remainingJobs;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void RecordCompletion()
    {
        _pendingCompletions++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Flush()
    {
        var pendingCompletions = _pendingCompletions;
        if (pendingCompletions == 0)
        {
            return;
        }

        var remainingJobs = _remainingJobs;
        _pendingCompletions = 0;
        _remainingJobs = null;
        Interlocked.Add(ref *remainingJobs, -pendingCompletions);
    }
}

internal sealed class ExceptionRegistry
{
    private readonly ConcurrentDictionary<nint, ExceptionBucket> _exceptions = new();

    internal void Record(nint completionAddress, Exception exception)
    {
        var bucket = _exceptions.GetOrAdd(completionAddress, static _ => new());
        bucket.Add(exception);
    }

    internal void ThrowIfAny(nint completionAddress)
    {
        if (_exceptions.TryRemove(completionAddress, out var bucket))
        {
            throw new AggregateException(bucket.CopyExceptions());
        }
    }

    private sealed class ExceptionBucket
    {
        private readonly Lock _lock = new();
        private readonly List<Exception> _exceptions = [];

        internal void Add(Exception exception)
        {
            lock (_lock)
            {
                _exceptions.Add(exception);
            }
        }

        internal Exception[] CopyExceptions()
        {
            lock (_lock)
            {
                return _exceptions.ToArray();
            }
        }
    }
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
