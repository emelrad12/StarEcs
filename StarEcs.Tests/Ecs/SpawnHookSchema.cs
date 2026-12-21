namespace StarEcs.Tests.Ecs;

/// <summary>What a fixture validator does in place of its default check.</summary>
public delegate void ValidateAction<TWorld>(ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld;

/// <summary>What a fixture <c>OnSpawned</c> hook does.</summary>
public delegate void SpawnedAction<TWorld>(Entity<TWorld> entity) where TWorld : struct, IWorld;

/// <summary>What the archetype validator of <see cref="HookedArchetype"/> does.</summary>
public delegate void ArchetypeValidateAction<TWorld>(ReadOnlyEntity<TWorld, HookedArchetype> entity, ValidationContext context) where TWorld : struct, IWorld;

/// <summary>
/// An archetype with a validated component, a columnar validated component, a plain payload, a tag and hooks of its own. The fixtures keep their behavior
/// in component fields that the spawner writes, so they keep no static state.
/// </summary>
[WithComponent(typeof(CheckedValue), typeof(CheckedBody), typeof(ArchetypeHooks), typeof(HookPayload)), WithTag(typeof(HookTag))]
public struct HookedArchetype : IArchetype, IArchetypeValidator<HookedArchetype>, IArchetypeSpawned<HookedArchetype>
{
    public static void Validate<TWorld>(ReadOnlyEntity<TWorld, HookedArchetype> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        var hooks = entity.Read<ArchetypeHooks>();
        if (hooks.Validate is not null) ((ArchetypeValidateAction<TWorld>)hooks.Validate)(entity, context);
        else if (entity.HasTag<HookTag>() && entity.Read<HookPayload>().Value == 0) context.Fail("A tagged entity needs a payload.");
    }

    public static void OnSpawned<TWorld>(Entity<TWorld, HookedArchetype> entity) where TWorld : struct, IWorld =>
        ((SpawnedAction<TWorld>?)entity.Read<ArchetypeHooks>().Spawned)?.Invoke(entity);
}

/// <summary>Fails a negative <see cref="Value"/> unless <see cref="Validate"/> replaces the check.</summary>
[Component]
public struct CheckedValue : IComponentValidator<CheckedValue>, IComponentSpawned<CheckedValue>
{
    public int Value;
    public Delegate? Validate;
    public Delegate? Spawned;

    static void IComponentValidator<CheckedValue>.Validate<TWorld>(in CheckedValue component, ReadOnlyEntity<TWorld> entity, ValidationContext context)
    {
        if (component.Validate is not null) ((ValidateAction<TWorld>)component.Validate)(entity, context);
        else if (component.Value < 0) context.Fail("Value must not be negative.");
    }

    public static void OnSpawned<TWorld>(in CheckedValue component, Entity<TWorld> entity) where TWorld : struct, IWorld =>
        ((SpawnedAction<TWorld>?)component.Spawned)?.Invoke(entity);
}

/// <summary>A columnar component that fails a non-positive <see cref="Mass"/>, read through its own read-only view.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct CheckedBody : IColumnarValidator<CheckedBody.ReadOnlyRef>, IColumnarSpawned<CheckedBody.ReadOnlyRef>
{
    public double Mass;
    public Delegate? Spawned;

    public static void Validate<TWorld>(ReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (component.Mass <= 0) context.Fail($"Mass {component.Mass} must be positive.");
    }

    public static void OnSpawned<TWorld>(ReadOnlyRef component, Entity<TWorld> entity) where TWorld : struct, IWorld =>
        ((SpawnedAction<TWorld>?)component.Spawned)?.Invoke(entity);
}

/// <summary>The behavior of <see cref="HookedArchetype"/>'s own hooks.</summary>
[Component]
public struct ArchetypeHooks
{
    public Delegate? Validate;
    public Delegate? Spawned;
}

[Component]
public struct HookPayload
{
    public int Value;
    public string? Name;
}

[Tag]
public struct HookTag;

/// <summary>Spawns valid <see cref="HookedArchetype"/> entities, which tests then make invalid or give hooks.</summary>
internal static class Hooked
{
    /// <summary>Writes the values every validator accepts.</summary>
    internal static void WriteValid<TWorld>(in SpawnReservation<TWorld, HookedArchetype> reservation, int payload = 1) where TWorld : struct, IWorld
    {
        reservation.Set(new CheckedBody { Mass = 1 });
        reservation.Get<HookPayload>().Value = payload;
    }

    internal static Entity<TWorld, HookedArchetype> Spawn<TWorld>(int payload = 1) where TWorld : struct, IWorld
    {
        using var reservation = global::StarEcs.Ecs.Spawn<TWorld, HookedArchetype>();
        WriteValid(reservation, payload);
        return reservation.Commit();
    }
}

internal sealed class HookFailure : Exception;
