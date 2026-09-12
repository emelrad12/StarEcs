using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerInternals;

/// <summary>
/// The complete unmanaged value transferred through the scheduler queues.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly unsafe struct QueuedJob
{
    private readonly delegate* managed<int, int, nint, void> _execute;

    internal QueuedJob(int start, int end, delegate* managed<int, int, nint, void> execute, nint context, int* remainingJobs)
    {
        Start = start;
        End = end;
        _execute = execute;
        Context = context;
        RemainingJobs = remainingJobs;
    }

    internal int Start { get; }

    internal int End { get; }

    internal nint Context { get; }

    internal int* RemainingJobs { get; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute()
    {
        _execute(Start, End, Context);
    }
}
