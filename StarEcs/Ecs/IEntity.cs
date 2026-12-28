using System.Runtime.CompilerServices;

namespace StarEcs;

/// <summary>
/// The API every entity handle shares: the plain <see cref="Entity"/>, the world handle <see cref="Entity{TWorld}"/> and the typed handle
/// <see cref="Entity{TWorld, TArchetype}"/>. Each layer fixes one more type argument at compile time and is correspondingly faster. Code that takes any
/// handle constrains on it, <c>where TEntity : struct, IEntity</c>, and reaches each struct's own implementation through a constrained call, without boxing.
/// The internal members can only be implemented inside StarEcs, so no other type can be a handle.
/// <para>
/// Reading and writing components and the entity's tags needs a living entity. Nothing checks that at run time: the analyzer proves it, and where it cannot, the
/// access is an error (SECS029) until <see cref="IsAlive"/> or an <see cref="AliveAttribute"/> shows it.
/// </para>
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
    /// The component's slot. Direct calls on <see cref="Entity{TWorld, TArchetype}"/> read it unchecked, as its archetype is proven at compile time;
    /// calls through <see cref="IEntity"/> and the other handles throw when the archetype lacks the component, the world is inactive or the handle is none.
    /// </summary>
    ref TComponent Get<TComponent>() where TComponent : struct;

    /// <summary>
    /// Writes <paramref name="value"/> as the entity's whole <typeparamref name="TComponent"/>, for every component layout.
    /// It is checked as <see cref="Get{TComponent}"/> is on each handle.
    /// </summary>
    void Set<TComponent>(in TComponent value) where TComponent : struct;

    /// <summary>A copy of the entity's whole <typeparamref name="TComponent"/>, for every component layout. It is checked as <see cref="Get{TComponent}"/> is on each handle.</summary>
    TComponent Read<TComponent>() where TComponent : struct;

    /// <summary>
    /// Whether the entity's archetype declares <typeparamref name="TTag"/>; a type that is no tag anywhere answers false. Compare <see cref="Has{TComponent}"/>,
    /// whether the archetype has a component, and <see cref="HasTag{TTag}"/>, whether this entity's tag is set.
    /// </summary>
    bool ArchetypeHasTag<TTag>() where TTag : struct;

    /// <summary>
    /// Whether this entity's <typeparamref name="TTag"/> is set. A none handle throws, and the world and plain handles throw when the archetype lacks the tag.
    /// </summary>
    bool HasTag<TTag>() where TTag : struct;

    /// <summary>Sets this entity's <typeparamref name="TTag"/> atomically; setting a set tag does nothing. Throws as <see cref="HasTag{TTag}"/> does.</summary>
    void SetTag<TTag>() where TTag : struct;

    /// <summary>Clears this entity's <typeparamref name="TTag"/> atomically; clearing a clear tag does nothing. Throws as <see cref="HasTag{TTag}"/> does.</summary>
    void ClearTag<TTag>() where TTag : struct;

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
    /// <summary>Throws for a none handle, whose generation is 0, which every handle refuses for component and tag access.</summary>
    internal static void ThrowIfNone(uint generation)
    {
        if (generation == 0) throw new InvalidOperationException("A none entity handle refers to no entity.");
    }

    /// <summary>The failure of narrowing an entity of the archetype with <paramref name="archetypeId"/> to <typeparamref name="TArchetype"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static InvalidOperationException WrongArchetype<TArchetype>(int archetypeId) where TArchetype : struct, IArchetype =>
        new($"The entity's archetype is {DescribeArchetype(archetypeId)}, not {typeof(TArchetype)}.");

    /// <summary>The failure of reading a component, of either layout, that the entity's archetype does not have.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static InvalidOperationException MissingComponent<TComponent>() where TComponent : struct => new($"The entity's archetype has no {typeof(TComponent)} component.");

    internal static string DescribeWorld(int worldId) => Describe(worldId, ProgramState.Schema.Worlds, static world => world.Type);

    internal static string DescribeArchetype(int archetypeId) => Describe(archetypeId, ProgramState.Schema.Archetypes, static archetype => archetype.Type);

    private static string Describe<T>(int id, IReadOnlyList<T> descriptors, Func<T, Type> getType) =>
        (uint)id < (uint)descriptors.Count ? getType(descriptors[id]).ToString() : $"with id {id}";
}
