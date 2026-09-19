using System.ComponentModel;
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
        : base(CreateMessage(worldType, archetypeType, componentType, requestedAccess, observedState))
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

    private static string CreateMessage(Type worldType, Type archetypeType, Type? componentType, EcsPermissionAccess requestedAccess, int observedState)
    {
        var target = componentType is null ? $"archetype {archetypeType}" : $"component {componentType} in archetype {archetypeType}";
        return $"Cannot acquire {requestedAccess.ToString().ToLowerInvariant()} permission for {target} in world {worldType}; gate state was {observedState}.";
    }
}

internal sealed class PermissionGate
{
    private int _state;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int TryEnterRead()
    {
        var observedState = Volatile.Read(ref _state);
        while (observedState >= 0 && observedState != int.MaxValue)
        {
            var previousState = Interlocked.CompareExchange(ref _state, observedState + 1, observedState);
            if (previousState == observedState)
            {
                return observedState;
            }

            observedState = previousState;
        }

        return observedState;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int TryEnterWrite() => Interlocked.CompareExchange(ref _state, -1, 0);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitRead() => Interlocked.Decrement(ref _state);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitWrite() => Volatile.Write(ref _state, 0);
}

[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct PermissionRequest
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

    internal static PermissionRequest StructuralWrite<TWorld, TArchetype>(PermissionGate gate) =>
        new(gate, EcsPermissionAccess.Write, typeof(TWorld), typeof(TArchetype), null);

    internal static PermissionRequest Read<TWorld, TArchetype, TComponent>(PermissionGate gate) =>
        new(gate, EcsPermissionAccess.Read, typeof(TWorld), typeof(TArchetype), typeof(TComponent));

    internal static PermissionRequest Write<TWorld, TArchetype, TComponent>(PermissionGate gate) =>
        new(gate, EcsPermissionAccess.Write, typeof(TWorld), typeof(TArchetype), typeof(TComponent));
}

internal static class PermissionSet
{
    internal static void Acquire(ReadOnlySpan<PermissionRequest> requests)
    {
        for (var index = 0; index < requests.Length; index++)
        {
            var request = requests[index];
            var observedState = request.Access == EcsPermissionAccess.Read ? request.Gate.TryEnterRead() : request.Gate.TryEnterWrite();
            var acquired = request.Access == EcsPermissionAccess.Read ? observedState >= 0 && observedState != int.MaxValue : observedState == 0;
            if (acquired)
            {
                continue;
            }

            Release(requests[..index]);
            throw new EcsPermissionException(request.WorldType, request.ArchetypeType, request.ComponentType, request.Access, observedState);
        }
    }

    internal static void Release(ReadOnlySpan<PermissionRequest> requests)
    {
        for (var index = requests.Length - 1; index >= 0; index--)
        {
            var request = requests[index];
            if (request.Access == EcsPermissionAccess.Read)
            {
                request.Gate.ExitRead();
            }
            else
            {
                request.Gate.ExitWrite();
            }
        }
    }
}
