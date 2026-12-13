using JetBrains.Annotations;
using StarEcs.Scheduling;

namespace StarEcs;

/// <summary>Marks a struct as an archetype. Every archetype implements this empty interface.</summary>
[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithInheritors)]
public interface IArchetype;

/// <summary>Marks a struct as a component that archetypes and groups may name in <see cref="WithComponentAttribute"/>.</summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class ComponentAttribute : Attribute;

/// <summary>
/// Marks a struct as a component group: a compile-time bundle of components and nested groups. A group only expands into its components where an
/// archetype uses it; the runtime schema never contains groups, and nothing queries by group.
/// </summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class ComponentGroupAttribute : Attribute;

/// <summary>Adds the named components to the archetype or group. Each must be marked <see cref="ComponentAttribute"/> or carry a <see cref="PartOfAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class WithComponentAttribute(params Type[] components) : Attribute
{
    public IReadOnlyList<Type> Components { get; } = components;
}

/// <summary>Adds the components of the named <see cref="ComponentGroupAttribute"/> groups to the archetype or group.</summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class WithGroupAttribute(params Type[] groups) : Attribute
{
    public IReadOnlyList<Type> Groups { get; } = groups;
}

/// <summary>Adds the component to each named archetype.</summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class PartOfAttribute(params Type[] archetypes) : Attribute
{
    public IReadOnlyList<Type> Archetypes { get; } = archetypes;
}

/// <summary>
/// Generates a query. Without arguments it runs over every archetype that has all of the queried components, however they arrived. With archetypes named, it
/// runs over exactly those archetypes. Either form returns one job handle.
/// </summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class QueryAttribute(params Type[] archetypes) : Attribute
{
    public IReadOnlyList<Type> Archetypes { get; } = archetypes;

    /// <summary>How heavy the query's work is per entity, which sets how it is cut up between threads (lock-free job completion spec C11). Medium when not set.</summary>
    public JobWeightHint Weight { get; set; } = JobWeightHint.Medium;

    /// <summary>
    /// The entities the query is scheduled and walked in: a power of two from 1 to 256, and 256 when not set (batched queries spec C1, C2, D5). A batch is
    /// never split between threads, so a heavy query over few entities sets a small batch to spread them out.
    /// </summary>
    public int BatchSize { get; set; } = DefaultBatchSize;

    /// <summary>The batch a query is scheduled in when it sets none: one aligned 256-slot block (batched queries spec D5).</summary>
    public const int DefaultBatchSize = 256;

    /// <summary>
    /// Makes the query vectorized: each callback call receives a <see cref="QueryBatch"/> piece of this many entities and its components as
    /// <c>Span&lt;T&gt;</c> or <c>ReadOnlySpan&lt;T&gt;</c> (batched queries spec C1, D3). A power of two from 1 to 256, and at most <see cref="BatchSize"/>,
    /// which is split into pieces of this size. Not set, the query calls its callback once per entity.
    /// </summary>
    public int VectorSize { get; set; }
}

/// <summary>Excludes archetypes that have any of the named components from an argument-free <see cref="QueryAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class WithoutAttribute(params Type[] components) : Attribute
{
    public IReadOnlyList<Type> Components { get; } = components;
}

/// <summary>
/// Marks a struct without instance fields as a tag: an on/off state each entity of an archetype that declares it can set and clear at runtime, without
/// changing its archetype. Unlike <see cref="ComponentAttribute"/>, it is required even on a tag that carries <see cref="PartOfAttribute"/>.
/// </summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class TagAttribute : Attribute;

/// <summary>Adds the named <see cref="TagAttribute"/> tags to the archetype or group. Every entity starts with them clear.</summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class WithTagAttribute(params Type[] tags) : Attribute
{
    public IReadOnlyList<Type> Tags { get; } = tags;
}

/// <summary>Limits a <see cref="QueryAttribute"/> to the entities that have every named tag set.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class IfTagAttribute(params Type[] tags) : Attribute
{
    public IReadOnlyList<Type> Tags { get; } = tags;
}

/// <summary>Limits a <see cref="QueryAttribute"/> to the entities that have every named tag clear.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class IfNotTagAttribute(params Type[] tags) : Attribute
{
    public IReadOnlyList<Type> Tags { get; } = tags;
}
