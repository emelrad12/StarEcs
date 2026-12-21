using System.Reflection;

namespace StarEcs;

/// <summary>
/// A component that validates the entity it belongs to when the entity is committed, before it becomes alive. Report a problem with
/// <see cref="ValidationContext.Fail"/>; every validator of the entity runs, and any failure stops the commit.
/// </summary>
/// <typeparam name="TSelf">The implementing component itself; anything else is a schema error.</typeparam>
public interface IComponentValidator<TSelf> where TSelf : struct, IComponentValidator<TSelf>
{
    /// <summary>Checks <paramref name="component"/> on the entity being committed. It reads the entity through <paramref name="entity"/> and writes nothing.</summary>
    static abstract void Validate<TWorld>(in TSelf component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld;
}

/// <summary>
/// A columnar component that validates its entity, as <see cref="IComponentValidator{TSelf}"/> does. A columnar component has no stored struct, so it
/// implements this with its own generated read-only view: <c>public partial struct Body : IColumnarValidator&lt;Body.ReadOnlyRef&gt;</c>.
/// </summary>
/// <typeparam name="TReadOnlyRef">The component's own generated <c>ReadOnlyRef</c> view; any other view is a schema error.</typeparam>
public interface IColumnarValidator<TReadOnlyRef> where TReadOnlyRef : IColumnarReadOnlyRef<TReadOnlyRef>, allows ref struct
{
    /// <summary>Checks the component, viewed in its columns, on the entity being committed.</summary>
    static abstract void Validate<TWorld>(TReadOnlyRef component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld;
}

/// <summary>An archetype that validates its entities when they are committed, as a component validator does, with typed access to the whole entity.</summary>
/// <typeparam name="TSelf">The implementing archetype itself; anything else is a schema error.</typeparam>
public interface IArchetypeValidator<TSelf> where TSelf : struct, IArchetype, IArchetypeValidator<TSelf>
{
    /// <summary>Checks the entity being committed. Its component and tag access is proven by the analyzer, as on a typed handle.</summary>
    static abstract void Validate<TWorld>(ReadOnlyEntity<TWorld, TSelf> entity, ValidationContext context) where TWorld : struct, IWorld;
}

/// <summary>
/// A component that runs code once the entity it belongs to is alive, after every validator has passed: for effects outside the entity, such as registering
/// it with a tracker. The hook must not write the entity's components or tags. An exception from it is fatal and faults the world.
/// </summary>
/// <typeparam name="TSelf">The implementing component itself; anything else is a schema error.</typeparam>
public interface IComponentSpawned<TSelf> where TSelf : struct, IComponentSpawned<TSelf>
{
    /// <summary>Runs once <paramref name="entity"/> is alive. The handle may be kept.</summary>
    static abstract void OnSpawned<TWorld>(in TSelf component, Entity<TWorld> entity) where TWorld : struct, IWorld;
}

/// <summary>A columnar component's <see cref="IComponentSpawned{TSelf}"/>, taking its own generated <c>ReadOnlyRef</c> view.</summary>
/// <typeparam name="TReadOnlyRef">The component's own generated <c>ReadOnlyRef</c> view; any other view is a schema error.</typeparam>
public interface IColumnarSpawned<TReadOnlyRef> where TReadOnlyRef : IColumnarReadOnlyRef<TReadOnlyRef>, allows ref struct
{
    /// <summary>Runs once <paramref name="entity"/> is alive, with <paramref name="component"/> viewing its columns.</summary>
    static abstract void OnSpawned<TWorld>(TReadOnlyRef component, Entity<TWorld> entity) where TWorld : struct, IWorld;
}

/// <summary>An archetype that runs code once each of its entities is alive, as <see cref="IComponentSpawned{TSelf}"/> does, with the typed handle.</summary>
/// <typeparam name="TSelf">The implementing archetype itself; anything else is a schema error.</typeparam>
public interface IArchetypeSpawned<TSelf> where TSelf : struct, IArchetype, IArchetypeSpawned<TSelf>
{
    /// <summary>Runs once <paramref name="entity"/> is alive. The handle may be kept.</summary>
    static abstract void OnSpawned<TWorld>(Entity<TWorld, TSelf> entity) where TWorld : struct, IWorld;
}

/// <summary>
/// A read-only view of an entity being committed, for a component validator: it can ask what the entity has and read it, and nothing writes. A
/// <c>ref struct</c>, so a validator cannot keep it. The entity is not alive yet, so the view has no handle.
/// </summary>
public readonly ref struct ReadOnlyEntity<TWorld> where TWorld : struct, IWorld
{
    private readonly Entity<TWorld> _entity;

    internal ReadOnlyEntity(Entity<TWorld> entity) => _entity = entity;

    /// <summary>Whether the entity's archetype has <typeparamref name="TComponent"/>.</summary>
    public bool Has<TComponent>() where TComponent : struct => _entity.Has<TComponent>();

    /// <summary>A copy of the component. Throws when the entity's archetype lacks it.</summary>
    public TComponent Read<TComponent>() where TComponent : struct => _entity.Read<TComponent>();

    /// <summary>Whether the entity's <typeparamref name="TTag"/> is set. Throws when the entity's archetype lacks the tag.</summary>
    public bool HasTag<TTag>() where TTag : struct => _entity.HasTag<TTag>();
}

/// <summary>
/// A read-only view of an entity of <typeparamref name="TArchetype"/> being committed, for an archetype validator. Its <see cref="Read{TComponent}"/> and
/// <see cref="HasTag{TTag}"/> are unchecked like the typed handle's, and the analyzer proves them in the same way.
/// </summary>
public readonly ref struct ReadOnlyEntity<TWorld, TArchetype> where TWorld : struct, IWorld where TArchetype : struct, IArchetype
{
    private readonly Entity<TWorld, TArchetype> _entity;

    internal ReadOnlyEntity(Entity<TWorld, TArchetype> entity) => _entity = entity;

    /// <summary>Whether <typeparamref name="TArchetype"/> has <typeparamref name="TComponent"/>.</summary>
    public bool Has<TComponent>() where TComponent : struct => _entity.Has<TComponent>();

    /// <summary>A copy of the component, unchecked: the analyzer proves the archetype has it.</summary>
    public TComponent Read<TComponent>() where TComponent : struct => _entity.Read<TComponent>();

    /// <summary>Whether the entity's <typeparamref name="TTag"/> is set. The analyzer proves the archetype declares it.</summary>
    public bool HasTag<TTag>() where TTag : struct => _entity.HasTag<TTag>();
}

/// <summary>
/// Collects a validator's failures. Only the context a validator receives works; a default one throws.
/// </summary>
public readonly ref struct ValidationContext
{
    private readonly List<SpawnValidationFailure>? _failures;
    private readonly Type? _archetype;
    private readonly Type? _owner;

    internal ValidationContext(List<SpawnValidationFailure> failures, Type archetype, Type owner)
    {
        _failures = failures;
        _archetype = archetype;
        _owner = owner;
    }

    /// <summary>Reports a problem with the entity. The commit fails once every validator has run, listing every problem reported.</summary>
    public void Fail(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_failures is null) throw new InvalidOperationException("A default ValidationContext cannot report failures. Use the context a validator receives.");
        _failures.Add(new SpawnValidationFailure(_archetype!, _owner!, message));
    }
}

/// <summary>One problem a validator reported: the entity's archetype, the component or archetype whose validator reported it, and its message.</summary>
public sealed record SpawnValidationFailure(Type Archetype, Type Owner, string Message);

/// <summary>An entity failed validation when it was committed. <see cref="Failures"/> lists every problem its validators reported.</summary>
public sealed class SpawnValidationException : InvalidOperationException
{
    internal SpawnValidationException(IReadOnlyList<SpawnValidationFailure> failures)
        : base($"An entity of archetype {failures[0].Archetype} failed validation:" +
            string.Concat(failures.Select(failure => Environment.NewLine + "- " + failure.Owner.Name + ": " + failure.Message)))
    {
        Failures = failures;
    }

    public IReadOnlyList<SpawnValidationFailure> Failures { get; }
}

/// <summary>Calls one validator for one archetype in one world. Archetype storage keeps one per validator, as it does for destructors.</summary>
internal abstract class SpawnValidatorInvoker<TWorld> where TWorld : struct, IWorld
{
    internal abstract void Invoke(Entity<TWorld> entity, List<SpawnValidationFailure> failures);
}

/// <summary>Calls one <c>OnSpawned</c> hook for one archetype in one world.</summary>
internal abstract class SpawnedInvoker<TWorld> where TWorld : struct, IWorld
{
    internal abstract void Invoke(Entity<TWorld> entity);
}

internal sealed class ComponentValidatorInvoker<TWorld, TArchetype, TComponent> : SpawnValidatorInvoker<TWorld>
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype
    where TComponent : struct, IComponentValidator<TComponent>
{
    // The stored element is passed by reference, so the component is neither copied nor boxed.
    internal override void Invoke(Entity<TWorld> entity, List<SpawnValidationFailure> failures) =>
        TComponent.Validate(in ComponentArray<TWorld, TArchetype, TComponent>.Items[entity.Slot], new ReadOnlyEntity<TWorld>(entity),
            new ValidationContext(failures, typeof(TArchetype), typeof(TComponent)));
}

internal sealed class ColumnarValidatorInvoker<TWorld, TArchetype, TComponent, TReadOnlyRef> : SpawnValidatorInvoker<TWorld>
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype
    where TComponent : struct, IColumnarValidator<TReadOnlyRef>
    where TReadOnlyRef : IColumnarReadOnlyRef<TReadOnlyRef>, allows ref struct
{
    internal override void Invoke(Entity<TWorld> entity, List<SpawnValidationFailure> failures) =>
        TComponent.Validate(TReadOnlyRef.Create(new ColumnSlot(ComponentColumns<TWorld, TArchetype, TComponent>.Columns, entity.Slot, 1)), new ReadOnlyEntity<TWorld>(entity),
            new ValidationContext(failures, typeof(TArchetype), typeof(TComponent)));
}

internal sealed class ArchetypeValidatorInvoker<TWorld, TArchetype> : SpawnValidatorInvoker<TWorld>
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype, IArchetypeValidator<TArchetype>
{
    internal override void Invoke(Entity<TWorld> entity, List<SpawnValidationFailure> failures) =>
        TArchetype.Validate(new ReadOnlyEntity<TWorld, TArchetype>(new(entity.Slot, entity.Generation)), new ValidationContext(failures, typeof(TArchetype), typeof(TArchetype)));
}

internal sealed class ComponentSpawnedInvoker<TWorld, TArchetype, TComponent> : SpawnedInvoker<TWorld>
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype
    where TComponent : struct, IComponentSpawned<TComponent>
{
    internal override void Invoke(Entity<TWorld> entity) => TComponent.OnSpawned(in ComponentArray<TWorld, TArchetype, TComponent>.Items[entity.Slot], entity);
}

internal sealed class ColumnarSpawnedInvoker<TWorld, TArchetype, TComponent, TReadOnlyRef> : SpawnedInvoker<TWorld>
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype
    where TComponent : struct, IColumnarSpawned<TReadOnlyRef>
    where TReadOnlyRef : IColumnarReadOnlyRef<TReadOnlyRef>, allows ref struct
{
    internal override void Invoke(Entity<TWorld> entity) =>
        TComponent.OnSpawned(TReadOnlyRef.Create(new ColumnSlot(ComponentColumns<TWorld, TArchetype, TComponent>.Columns, entity.Slot, 1)), entity);
}

internal sealed class ArchetypeSpawnedInvoker<TWorld, TArchetype> : SpawnedInvoker<TWorld>
    where TWorld : struct, IWorld
    where TArchetype : struct, IArchetype, IArchetypeSpawned<TArchetype>
{
    internal override void Invoke(Entity<TWorld> entity) => TArchetype.OnSpawned(new Entity<TWorld, TArchetype>(entity.Slot, entity.Generation));
}

/// <summary>Runs an entity's spawn hooks under the world's guard, for a direct commit and a replay alike.</summary>
internal static class SpawnHooks<TWorld> where TWorld : struct, IWorld
{
    // Reused by every commit on the thread. A validator cannot commit in its own world, but it may in another, so each run keeps only what it added.
    [ThreadStatic]
    private static List<SpawnValidationFailure>? t_failures;

    /// <summary>
    /// Runs every validator of the vacant entity and returns the failures they reported, or null when there were none. A validator that throws is a bug in
    /// it, not a fatal error: its exception propagates, and the guard is lifted unless the caller holds it.
    /// </summary>
    internal static SpawnValidationFailure[]? Validate(ArchetypeStorage<TWorld> storage, Entity<TWorld> entity)
    {
        var failures = t_failures ??= [];
        var start = failures.Count;
        var entered = WorldGuard<TWorld>.IsEntered;
        WorldGuard<TWorld>.Enter();
        try
        {
            foreach (var validator in storage.Validators) validator.Invoke(entity, failures);
        }
        catch
        {
            failures.RemoveRange(start, failures.Count - start);
            throw;
        }
        finally
        {
            if (!entered) WorldGuard<TWorld>.Exit();
        }

        if (failures.Count == start) return null;
        var reported = failures.GetRange(start, failures.Count - start).ToArray();
        failures.RemoveRange(start, failures.Count - start);
        return reported;
    }

    /// <summary>Runs every <c>OnSpawned</c> hook of the live entity. An exception is fatal: it faults the world and propagates, and the guard stays up.</summary>
    internal static void RunSpawned(ArchetypeStorage<TWorld> storage, Entity<TWorld> entity)
    {
        var entered = WorldGuard<TWorld>.IsEntered;
        WorldGuard<TWorld>.Enter();
        try
        {
            foreach (var hook in storage.Spawned) hook.Invoke(entity);
        }
        catch (Exception exception)
        {
            WorldState<TWorld>.Fault(exception);
            throw;
        }

        if (!entered) WorldGuard<TWorld>.Exit();
    }
}

/// <summary>The schema rules for spawn hooks, and the invokers an archetype's storage keeps.</summary>
internal static class SpawnHookLayout
{
    private static readonly Type[] ComponentForms = [typeof(IComponentValidator<>), typeof(IComponentSpawned<>)];
    private static readonly Type[] ColumnarForms = [typeof(IColumnarValidator<>), typeof(IColumnarSpawned<>)];
    private static readonly Type[] ArchetypeForms = [typeof(IArchetypeValidator<>), typeof(IArchetypeSpawned<>)];

    /// <summary>Every rule a component's hooks break: the struct forms name the component itself, the columnar forms its own ReadOnlyRef, and no archetype form.</summary>
    internal static IEnumerable<string> GetComponentViolations(Type component, bool columnar)
    {
        foreach (var (form, argument) in GetHooks(component))
        {
            if (ArchetypeForms.Contains(form))
            {
                yield return $"it implements {Describe(form, argument)}, which only an archetype implements";
            }
            else if (ComponentForms.Contains(form))
            {
                if (columnar) yield return $"it implements {Describe(form, argument)}; a columnar component implements {Counterpart(form).Name[..^2]}<{component.Name}.ReadOnlyRef>";
                else if (argument != component) yield return $"its {Describe(form, argument)} names another type; a hook interface names the implementing type itself";
            }
            else if (!columnar)
            {
                yield return $"only a columnar component implements {Describe(form, argument)}; a struct-layout component implements {Counterpart(form).Name[..^2]}<{component.Name}>";
            }
            else if (argument != GetReadOnlyRefType(component))
            {
                yield return $"its {Describe(form, argument)} names another type; a columnar component's hooks take its own ReadOnlyRef";
            }
        }
    }

    /// <summary>Every rule an archetype's hooks break: only the archetype forms, naming the archetype itself.</summary>
    internal static IEnumerable<string> GetArchetypeViolations(Type archetype)
    {
        foreach (var (form, argument) in GetHooks(archetype))
        {
            if (!ArchetypeForms.Contains(form)) yield return $"it implements {Describe(form, argument)}, which only a component implements; an archetype implements the archetype forms";
            else if (argument != archetype) yield return $"its {Describe(form, argument)} names another type; a hook interface names the implementing type itself";
        }
    }

    /// <summary>The rule for a tag or a group: neither has spawn hooks, because neither is a component or an archetype.</summary>
    internal static string? GetOtherViolation(Type type) =>
        GetHooks(type).FirstOrDefault() is ({ } form, var argument) ? $"it implements {Describe(form, argument)}; only components and archetypes have spawn hooks" : null;

    /// <summary>The validators of an archetype with these components, component validators first in component order, then the archetype's own.</summary>
    internal static SpawnValidatorInvoker<TWorld>[] CreateValidators<TWorld>(Type archetype, IReadOnlyList<Type> components) where TWorld : struct, IWorld =>
        [.. Create<SpawnValidatorInvoker<TWorld>>(typeof(TWorld), archetype, components, typeof(IComponentValidator<>), typeof(IColumnarValidator<>),
            typeof(IArchetypeValidator<>), typeof(ComponentValidatorInvoker<,,>), typeof(ColumnarValidatorInvoker<,,,>), typeof(ArchetypeValidatorInvoker<,>))];

    /// <summary>The <c>OnSpawned</c> hooks of an archetype with these components, in the order <see cref="CreateValidators{TWorld}"/> uses.</summary>
    internal static SpawnedInvoker<TWorld>[] CreateSpawned<TWorld>(Type archetype, IReadOnlyList<Type> components) where TWorld : struct, IWorld =>
        [.. Create<SpawnedInvoker<TWorld>>(typeof(TWorld), archetype, components, typeof(IComponentSpawned<>), typeof(IColumnarSpawned<>),
            typeof(IArchetypeSpawned<>), typeof(ComponentSpawnedInvoker<,,>), typeof(ColumnarSpawnedInvoker<,,,>), typeof(ArchetypeSpawnedInvoker<,>))];

    private static IEnumerable<TInvoker> Create<TInvoker>(Type world, Type archetype, IReadOnlyList<Type> components, Type componentForm, Type columnarForm,
        Type archetypeForm, Type componentInvoker, Type columnarInvoker, Type archetypeInvoker)
    {
        foreach (Type component in components)
        {
            if (Implements(component, componentForm)) yield return (TInvoker)Activator.CreateInstance(componentInvoker.MakeGenericType(world, archetype, component))!;
            if (Implements(component, columnarForm))
                yield return (TInvoker)Activator.CreateInstance(columnarInvoker.MakeGenericType(world, archetype, component, GetReadOnlyRefType(component)!))!;
        }

        if (Implements(archetype, archetypeForm)) yield return (TInvoker)Activator.CreateInstance(archetypeInvoker.MakeGenericType(world, archetype))!;
    }

    private static bool Implements(Type type, Type form) => GetHooks(type).Any(hook => hook.Form == form);

    private static IEnumerable<(Type Form, Type Argument)> GetHooks(Type type) => type.GetInterfaces()
        .Where(static candidate => candidate.IsGenericType && IsHookForm(candidate.GetGenericTypeDefinition()))
        .Select(static candidate => (candidate.GetGenericTypeDefinition(), candidate.GenericTypeArguments[0]));

    private static bool IsHookForm(Type definition) => ComponentForms.Contains(definition) || ColumnarForms.Contains(definition) || ArchetypeForms.Contains(definition);

    /// <summary>The component's generated <c>ReadOnlyRef</c> view, or null when it has none.</summary>
    private static Type? GetReadOnlyRefType(Type component) =>
        component.GetNestedType("ReadOnlyRef", BindingFlags.Public) is { } view && view.GetInterfaces().Any(candidate =>
            candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IColumnarReadOnlyRef<>) && candidate.GenericTypeArguments[0] == view) ? view : null;

    /// <summary>The struct form for a columnar form, and the columnar form for a struct form.</summary>
    private static Type Counterpart(Type form) =>
        ComponentForms.Contains(form) ? ColumnarForms[Array.IndexOf(ComponentForms, form)] : ComponentForms[Array.IndexOf(ColumnarForms, form)];

    private static string Describe(Type form, Type argument) => $"{form.Name[..^2]}<{argument.Name}>";
}
