using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal readonly unsafe struct DirectWorkItem
{
    private readonly delegate* managed<int, int, nint, void> _execute;

    internal DirectWorkItem(
        int start,
        int end,
        delegate* managed<int, int, nint, void> execute,
        nint context,
        int* remainingJobs)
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

    internal delegate* managed<int, int, nint, void> ExecutePointer => _execute;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute()
    {
        _execute(Start, End, Context);
    }
}
