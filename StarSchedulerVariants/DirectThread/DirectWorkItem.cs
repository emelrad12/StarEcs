using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

[StructLayout(LayoutKind.Sequential)]
internal readonly unsafe struct DirectWorkItem
{
    private readonly delegate* managed<nint, void> _callback;

    internal DirectWorkItem(delegate* managed<nint, void> callback, nint state = default)
    {
        _callback = callback;
        State = state;
    }

    internal nint State { get; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Execute()
    {
        _callback(State);
    }
}
