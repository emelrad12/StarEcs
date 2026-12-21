namespace StarEcs.Tests.Ecs;

/// <summary>What a fixture destructor does. Tests build these from their own locals, so the fixtures keep no static state.</summary>
public delegate void DestroyAction<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld;

/// <summary>An archetype with two destructor components and a plain payload.</summary>
public struct DestructibleArchetype : IArchetype;

/// <summary>An archetype without destructors.</summary>
public struct PlainArchetype : IArchetype;

[Component, PartOf(typeof(DestructibleArchetype))]
public struct FirstDestructor : IComponentDestructor
{
    public Delegate? Behavior;

    public readonly void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld =>
        ((DestroyAction<TWorld>?)Behavior)?.Invoke(entity, context);
}

[Component, PartOf(typeof(DestructibleArchetype))]
public struct SecondDestructor : IComponentDestructor
{
    public Delegate? Behavior;

    public readonly void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld =>
        ((DestroyAction<TWorld>?)Behavior)?.Invoke(entity, context);
}

[Component, PartOf(typeof(DestructibleArchetype), typeof(PlainArchetype))]
public struct DestructorPayload
{
    public int Value;
}

/// <summary>Spawns fixture entities and builds the destructor behaviors that tests combine.</summary>
internal static class Destructors
{
    internal static Entity<TWorld, DestructibleArchetype> Spawn<TWorld>(DestroyAction<TWorld>? first = null, DestroyAction<TWorld>? second = null, int payload = 0)
        where TWorld : struct, IWorld
    {
        var entity = global::StarEcs.Ecs.Spawn<TWorld, DestructibleArchetype>().Commit();
        entity.Get<FirstDestructor>().Behavior = first;
        entity.Get<SecondDestructor>().Behavior = second;
        entity.Get<DestructorPayload>().Value = payload;
        return entity;
    }

    /// <summary>Queues each target in order.</summary>
    internal static DestroyAction<TWorld> Queue<TWorld>(params Entity<TWorld>[] targets) where TWorld : struct, IWorld =>
        (_, context) =>
        {
            foreach (var target in targets)
            {
                context.Destroy(target);
            }
        };

    /// <summary>Throws <see cref="DestructorFailure"/> the first time it runs and does nothing afterwards, so the test's world can still be disposed.</summary>
    internal static DestroyAction<TWorld> ThrowOnce<TWorld>() where TWorld : struct, IWorld
    {
        var thrown = false;
        return (_, _) =>
        {
            if (thrown)
            {
                return;
            }

            thrown = true;
            throw new DestructorFailure();
        };
    }
}

/// <summary>Records the order in which fixture destructors run.</summary>
internal sealed class DestroyLog
{
    private readonly List<string> _calls = [];

    internal string[] Calls => [.. _calls];

    /// <summary>Records <paramref name="name"/>, then runs <paramref name="then"/>.</summary>
    internal DestroyAction<TWorld> Record<TWorld>(string name, DestroyAction<TWorld>? then = null) where TWorld : struct, IWorld =>
        (entity, context) =>
        {
            _calls.Add(name);
            then?.Invoke(entity, context);
        };
}

internal sealed class DestructorFailure : Exception;
