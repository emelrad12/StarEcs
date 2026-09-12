using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerInternals;

[StructLayout(LayoutKind.Sequential)]
internal readonly unsafe struct StarWorkItem
{
    private readonly delegate* managed<nint, void> _callback;

    internal StarWorkItem(delegate* managed<nint, void> callback, nint state = default)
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
