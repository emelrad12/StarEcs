using JetBrains.Annotations;
using StarEcs.Scheduling;

namespace StarEcs;

/// <summary>Marks a struct as an archetype. Every archetype implements this empty interface.</summary>
[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithInheritors)]
public interface IArchetype;

/// <summary>
/// Marks a struct as a component, the one component role marker: archetypes and groups name it in
/// <see cref="WithComponentAttribute"/>, or it adds itself to archetypes with <see cref="PartOfAttribute"/> beside this attribute.
/// </summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class ComponentAttribute : Attribute
{
    /// <summary>How the component's fields are stored: whole structs by default, or one column per field.</summary>
    public ComponentLayout Layout { get; init; }
}

/// <summary>
/// Marks a struct as a component group: a compile-time bundle of components and nested groups. A group only expands into its components where an
/// archetype uses it; the runtime schema never contains groups, and nothing queries by group.
/// </summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class ComponentGroupAttribute : Attribute;

/// <summary>Adds the named components to the archetype or group. Each must be marked <see cref="ComponentAttribute"/>.</summary>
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

/// <summary>
/// Adds the component, group or tag to each named archetype, and to every archetype that has a named component. To the latter it only adds what they do not
/// have already, as if the component named it in <see cref="NeedsAttribute"/>. It only declares membership: the type also carries its role marker,
/// <see cref="ComponentAttribute"/>, <see cref="ComponentGroupAttribute"/> or <see cref="TagAttribute"/>, and alone it is a schema error.
/// </summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class PartOfAttribute(params Type[] targets) : Attribute
{
    /// <summary>The archetypes and components that it names.</summary>
    public IReadOnlyList<Type> Targets { get; } = targets;
}

/// <summary>
/// Names the components, groups and tags that the component cannot work without. An archetype with the component gets each of them that it does not have
/// already, and with them what they need in turn.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class NeedsAttribute(params Type[] members) : Attribute
{
    public IReadOnlyList<Type> Members { get; } = members;
}

/// <summary>
/// Generates a query whose callback runs once per entity. Without arguments it runs over every archetype that has all of the queried components, however
/// they arrived. With archetypes named, it runs over exactly those archetypes. Either form returns one job handle. The scheduler may cut its ranges at any
/// entity, so even a few heavy entities spread over threads.
/// </summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class QueryAttribute(params Type[] archetypes) : Attribute
{
    public IReadOnlyList<Type> Archetypes { get; } = archetypes;

    /// <summary>
    /// How long the whole query takes on one thread, which sets how it is cut up between threads. <see cref="JobWeightHint.Huge"/>
    /// when not set: a quick query says <see cref="JobWeightHint.Tiny"/> to run on the calling thread.
    /// </summary>
    public JobWeightHint Weight { get; set; } = JobWeightHint.Huge;
}

/// <summary>
/// Generates a vectorized query: each callback call receives a <see cref="QueryBatch"/> piece of <see cref="VectorSize"/> entities and its components as
/// <c>Span&lt;T&gt;</c> or <c>ReadOnlySpan&lt;T&gt;</c>. It selects archetypes as <see cref="QueryAttribute"/> does, and its ranges are cut only between
/// pieces.
/// </summary>
[MeansImplicitUse(ImplicitUseKindFlags.Access)]
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class VectorizedQueryAttribute(params Type[] archetypes) : Attribute
{
    public IReadOnlyList<Type> Archetypes { get; } = archetypes;

    /// <summary>As <see cref="QueryAttribute.Weight"/>: the whole query's single-threaded runtime, <see cref="JobWeightHint.Huge"/> when not set.</summary>
    public JobWeightHint Weight { get; set; } = JobWeightHint.Huge;

    /// <summary>The entities one callback call receives: a power of two from 1 to 256. Required; the analyzer reports a query that does not set it.</summary>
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
/// changing its archetype. A tag that adds itself to archetypes carries <see cref="PartOfAttribute"/> beside it.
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
