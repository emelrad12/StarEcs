namespace StarEcs;

/// <summary>
/// The API every entity handle shares: the plain <see cref="Entity"/>, the world handle <see cref="Entity{TWorld}"/> and the typed handle
/// <see cref="Entity{TWorld, TArchetype}"/>. Each layer fixes one more type argument at compile time and is correspondingly faster. Code that takes any
/// handle constrains on it, <c>where TEntity : struct, IEntity</c>, and reaches each struct's own implementation through a constrained call, without boxing.
/// The internal members can only be implemented inside StarEcs, so no other type can be a handle.
/// </summary>
public interface IEntity
{
    /// <summary>Whether this is the none value, which refers to no entity. Every default handle is none.</summary>
    bool IsNone { get; }

    /// <summary>Whether the entity is still alive. A none handle is never alive.</summary>
    bool IsAlive { get; }

    /// <summary>Whether the entity's archetype has <typeparamref name="TComponent"/>. A none handle throws.</summary>
    bool Has<TComponent>() where TComponent : struct;

    /// <summary>
    /// The component's slot. The typed handle reads it unchecked, as its archetype is proven at compile time; the other handles throw when the archetype
    /// lacks the component or the handle is none.
    /// </summary>
    ref TComponent Get<TComponent>() where TComponent : struct;

    /// <summary>The archetype's runtime id, which the typed handle resolves from its type argument.</summary>
    internal int ArchetypeId { get; }

    internal int Slot { get; }

    internal uint Generation { get; }

    /// <summary>Destroys the entity now through this layer's own path, for <c>Ecs.Destroy</c>.</summary>
    internal void DestroyDirect();

    /// <summary>Records the destroy in the world's default buffer through this layer's own path, for <c>Ecs.DestroyBuffered</c>.</summary>
    internal void DestroyBuffered();
}

/// <summary>
/// A handle bound to <typeparamref name="TWorld"/> at compile time: <see cref="Entity{TWorld}"/> and <see cref="Entity{TWorld, TArchetype}"/>. It adds
/// no members. The world-typed entry points constrain on it, so the compiler rejects a handle of another world; a plain <see cref="Entity"/> is narrowed
/// with <see cref="Entity.As{TWorld}"/> first.
/// </summary>
public interface IEntity<TWorld> : IEntity where TWorld : struct, IWorld;

/// <summary>What the handles share when they refuse: the none error and the names of the worlds and archetypes behind runtime ids.</summary>
internal static class EntityHandle
{
    internal static InvalidOperationException None() => new("A none entity handle refers to no entity.");

    internal static string DescribeWorld(int worldId)
    {
        IReadOnlyList<WorldDescriptor> worlds = ProgramState.Schema.Worlds;
        return (uint)worldId < (uint)worlds.Count ? worlds[worldId].Type.ToString() : $"with id {worldId}";
    }

    internal static string DescribeArchetype(int archetypeId)
    {
        IReadOnlyList<ArchetypeDescriptor> archetypes = ProgramState.Schema.Archetypes;
        return (uint)archetypeId < (uint)archetypes.Count ? archetypes[archetypeId].Type.ToString() : $"with id {archetypeId}";
    }
}
