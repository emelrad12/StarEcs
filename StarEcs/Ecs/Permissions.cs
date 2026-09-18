using System.Runtime.CompilerServices;

namespace StarEcs;

public enum EcsPermissionAccess
{
    Read,
    Write,
}

public sealed class EcsPermissionException : InvalidOperationException
{
    internal EcsPermissionException(Type worldType, Type archetypeType, Type? componentType, EcsPermissionAccess requestedAccess, int observedState)
    {
        WorldType = worldType;
        ArchetypeType = archetypeType;
        ComponentType = componentType;
        RequestedAccess = requestedAccess;
        ObservedState = observedState;
    }

    public Type WorldType { get; }

    public Type ArchetypeType { get; }

    public Type? ComponentType { get; }

    public EcsPermissionAccess RequestedAccess { get; }

    public int ObservedState { get; }
}

internal sealed class PermissionGate
{
    private int _state;

    internal int TryEnterRead() => throw new NotSupportedException("Phase 3 permission reads are not implemented.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int TryEnterWrite() => Interlocked.CompareExchange(ref _state, -1, 0);

    internal void ExitRead() => throw new NotSupportedException("Phase 3 permission reads are not implemented.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitWrite() => Volatile.Write(ref _state, 0);
}

internal readonly struct PermissionRequest
{
    private PermissionRequest(PermissionGate gate, EcsPermissionAccess access, Type worldType, Type archetypeType, Type? componentType)
    {
        Gate = gate;
        Access = access;
        WorldType = worldType;
        ArchetypeType = archetypeType;
        ComponentType = componentType;
    }

    internal PermissionGate Gate { get; }

    internal EcsPermissionAccess Access { get; }

    internal Type WorldType { get; }

    internal Type ArchetypeType { get; }

    internal Type? ComponentType { get; }

    internal static PermissionRequest StructuralRead<TWorld, TArchetype>(PermissionGate gate) =>
        new(gate, EcsPermissionAccess.Read, typeof(TWorld), typeof(TArchetype), null);

    internal static PermissionRequest Read<TWorld, TArchetype, TComponent>(PermissionGate gate) =>
        new(gate, EcsPermissionAccess.Read, typeof(TWorld), typeof(TArchetype), typeof(TComponent));

    internal static PermissionRequest Write<TWorld, TArchetype, TComponent>(PermissionGate gate) =>
        new(gate, EcsPermissionAccess.Write, typeof(TWorld), typeof(TArchetype), typeof(TComponent));
}

internal static class PermissionSet
{
    internal static void Acquire(ReadOnlySpan<PermissionRequest> requests) => throw new NotSupportedException("Phase 3 composite permissions are not implemented.");

    internal static void Release(ReadOnlySpan<PermissionRequest> requests) => throw new NotSupportedException("Phase 3 composite permissions are not implemented.");
}
