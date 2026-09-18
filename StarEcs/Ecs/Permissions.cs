using System.Runtime.CompilerServices;

namespace StarEcs;

internal struct PermissionGate
{
    private int _state;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int TryEnterWrite() => Interlocked.CompareExchange(ref _state, -1, 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitWrite() => Volatile.Write(ref _state, 0);
}
