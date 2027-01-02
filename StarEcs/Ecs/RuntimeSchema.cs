using System.Reflection;
using System.Runtime.CompilerServices;

namespace StarEcs;

/// <summary>
/// The program's closed schema: every archetype in the assemblies listed in <see cref="EcsSettings.Assemblies"/>, with its complete component set, and
/// every world. <see cref="Build"/> validates every rule the runtime relies on and reports all problems in one exception.
/// </summary>
internal sealed class RuntimeSchema
{
    private readonly Dictionary<Type, ArchetypeDescriptor> _byType;
    private readonly Dictionary<Type, int> _worldIds;

    private RuntimeSchema(ArchetypeDescriptor[] archetypes, WorldDescriptor[] worlds)
    {
        Archetypes = archetypes;
        Worlds = worlds;
        _byType = archetypes.ToDictionary(archetype => archetype.Type);
        ArchetypeTypes = [.. archetypes.Select(archetype => archetype.Type)];
        _worldIds = worlds.ToDictionary(world => world.Type, world => world.Id);
    }

    /// <summary>The archetypes, indexed by runtime id: the ordinal order of their full names.</summary>
    internal IReadOnlyList<ArchetypeDescriptor> Archetypes { get; }

    /// <summary>The archetype types, indexed by runtime id.</summary>
    internal IReadOnlyList<Type> ArchetypeTypes { get; }

    /// <summary>The worlds, indexed by runtime id: the ordinal order of their full names.</summary>
    internal IReadOnlyList<WorldDescriptor> Worlds { get; }

    /// <summary>The archetype's descriptor, or null when it is not in the schema.</summary>
    internal ArchetypeDescriptor? Find(Type archetype) => _byType.GetValueOrDefault(archetype);

    /// <summary>The archetype's runtime id, or -1 when it is not in the schema.</summary>
    internal int GetId(Type archetype) => _byType.TryGetValue(archetype, out ArchetypeDescriptor? descriptor) ? descriptor.Id : -1;

    /// <summary>The world's runtime id, or -1 when it is not in the schema.</summary>
    internal int GetWorldId(Type world) => _worldIds.TryGetValue(world, out int id) ? id : -1;

    /// <summary>
    /// Builds the schema from the listed assemblies. An archetype's components come from its own <see cref="WithComponentAttribute"/> and
    /// <see cref="WithGroupAttribute"/> declarations, with groups expanded, from every listed component or group whose <see cref="PartOfAttribute"/>
    /// names it or one of its components, and from what these components name in <see cref="NeedsAttribute"/>. Groups and components that listed declarations
    /// reach in unlisted assemblies are read and validated too.
    /// </summary>
    internal static RuntimeSchema Build(IReadOnlyList<Assembly> assemblies) => new Builder(assemblies).Build();

    private sealed class Builder(IReadOnlyList<Assembly> assemblies)
    {
        private readonly List<string> _problems = [];
        private readonly HashSet<string> _reportedCycles = [];
        private readonly Dictionary<Type, bool> _validComponents = [];
        private readonly Dictionary<Type, bool> _validTags = [];
        private readonly Dictionary<Type, List<Contribution>?> _groupContents = [];
        private readonly Dictionary<Type, List<Type>> _needs = [];
        private readonly List<Type> _groupPath = [];

        internal RuntimeSchema Build()
        {
            var archetypes = new List<Type>();
            foreach (Type candidate in TypeHelper.GetAllTypesAssignableToIn<IArchetype>(assemblies))
            {
                string? violation = GetRoleViolation(candidate) ?? GetStructViolation(candidate) ?? JoinViolations(SpawnHookLayout.GetArchetypeViolations(candidate));
                if (violation is null) archetypes.Add(candidate);
                else Report($"Archetype {candidate} is invalid: {violation}.");
            }

            // Worlds are not named by generated code, so unlike archetypes they may be private, nested or file-local.
            var worlds = new List<Type>();
            foreach (Type candidate in TypeHelper.GetAllTypesAssignableToIn<IWorld>(assemblies))
            {
                string? violation = GetValueTypeViolation(candidate);
                if (violation is null) worlds.Add(candidate);
                else Report($"World {candidate} is invalid: {violation}.");
            }

            var archetypeSet = archetypes.ToHashSet();
            var contributions = archetypes.ToDictionary(archetype => archetype, archetype => ExpandDeclaration(archetype));
            foreach (Type declared in GetDeclaredTypes().Where(type => !typeof(IArchetype).IsAssignableFrom(type)))
            {
                if (GetRoleViolation(declared) is { } roleViolation)
                {
                    Report($"Type {declared} is invalid: {roleViolation}.");
                    continue;
                }

                bool isGroup = declared.IsDefined(typeof(ComponentGroupAttribute), false);
                bool isTag = declared.IsDefined(typeof(TagAttribute), false);
                List<Contribution>? contents = isGroup ? ExpandGroup(declared) : (isTag ? IsValidTag(declared) : IsValidComponent(declared)) ? [new(declared)] : null;

                // The [PartOf] list is checked even for an invalid type, so every problem is reported together; only a valid type contributes.
                foreach (Type target in ReadTypes(declared, declared.GetCustomAttributes<PartOfAttribute>(false).Select(attribute => attribute.Targets), "PartOf", "archetype"))
                {
                    if (target.IsDefined(typeof(ComponentAttribute), false))
                    {
                        // What is part of a component is one more of its needs, only written by somebody who cannot change the component.
                        if (IsValidComponent(target) && contents is not null) GetNeeds(target).AddRange(contents.Select(contribution => contribution.Member));
                        continue;
                    }

                    if (!archetypeSet.Contains(target))
                    {
                        Report($"{Describe(declared)} {declared} is part of {target}, which is neither an archetype in the schema nor a component.");
                        continue;
                    }

                    string path = isGroup ? $"group {declared}'s [PartOf]" : "its [PartOf]";
                    if (contents is not null) contributions[target].AddRange(contents.Select(contribution => contribution.Through(path)));
                }

                // Read here as well, so its mistakes are reported even when no archetype has the component.
                GetNeeds(declared);
            }

            foreach (var (archetype, reached) in contributions)
            {
                foreach (IGrouping<Type, Contribution> repeat in reached.GroupBy(contribution => contribution.Member).Where(group => group.Count() > 1))
                {
                    string paths = string.Join("; ", repeat.Select(contribution => contribution.Path ?? "its own declaration"));
                    Report($"{Describe(repeat.Key)} {repeat.Key} reaches archetype {archetype} more than once: {paths}.");
                }
            }

            // What is needed only fills gaps, so it comes after the paths are compared and is never one of them.
            Dictionary<Type, List<Type>> membersOf = contributions.ToDictionary(entry => entry.Key, entry => AddNeeds(entry.Value.Select(contribution => contribution.Member)));
            AddNameClashes("archetypes", archetypes);
            AddNameClashes("worlds", worlds);
            AddNameClashes("components", _validComponents.Where(entry => entry.Value).Select(entry => entry.Key));
            AddNameClashes("tags", _validTags.Where(entry => entry.Value).Select(entry => entry.Key));
            if (_problems.Count != 0) throw new InvalidOperationException("The StarEcs schema is invalid:" + string.Concat(_problems.Select(problem => Environment.NewLine + "- " + problem)));

            Type[] ordered = [.. archetypes.OrderBy(archetype => archetype.FullName, StringComparer.Ordinal)];
            var descriptors = new ArchetypeDescriptor[ordered.Length];
            for (var id = 0; id < ordered.Length; id++)
            {
                Type[] members = [.. membersOf[ordered[id]].OrderBy(member => member.FullName, StringComparer.Ordinal)];
                descriptors[id] = new(id, ordered[id], [.. members.Where(member => !IsTag(member))], [.. members.Where(IsTag)]);
            }

            Type[] orderedWorlds = [.. worlds.OrderBy(world => world.FullName, StringComparer.Ordinal)];
            return new RuntimeSchema(descriptors, [.. orderedWorlds.Select((world, id) => new WorldDescriptor(id, world))]);
        }

        /// <summary>Every non-archetype type in the listed assemblies that carries a schema attribute, so each is checked even when nothing uses it.</summary>
        private List<Type> GetDeclaredTypes() => TypeHelper.GetAllTypesWithAnyAttributeIn(assemblies, typeof(PartOfAttribute), typeof(ComponentAttribute),
            typeof(ComponentGroupAttribute), typeof(WithComponentAttribute), typeof(WithGroupAttribute), typeof(TagAttribute), typeof(WithTagAttribute), typeof(NeedsAttribute));

        /// <summary>
        /// The components and tags an archetype or group declares with <see cref="WithComponentAttribute"/>, <see cref="WithTagAttribute"/> and
        /// <see cref="WithGroupAttribute"/>, groups expanded.
        /// </summary>
        private List<Contribution> ExpandDeclaration(Type owner)
        {
            var contents = new List<Contribution>();
            foreach (Type component in ReadTypes(owner, owner.GetCustomAttributes<WithComponentAttribute>(false).Select(attribute => attribute.Components), "WithComponent", "component"))
            {
                if (IsTag(component)) Report($"{Describe(owner)} {owner}'s [WithComponent] names {component}, which is a tag; name it in [WithTag].");
                else if (!component.IsDefined(typeof(ComponentAttribute), false)) Report($"{Describe(owner)} {owner}'s [WithComponent] names {component}, which is not marked [Component].");
                else if (IsValidComponent(component)) contents.Add(new(component));
            }

            foreach (Type tag in ReadTypes(owner, owner.GetCustomAttributes<WithTagAttribute>(false).Select(attribute => attribute.Tags), "WithTag", "tag"))
            {
                if (!IsTag(tag)) Report($"{Describe(owner)} {owner}'s [WithTag] names {tag}, which is not marked [Tag].");
                else if (IsValidTag(tag)) contents.Add(new(tag));
            }

            foreach (Type group in ReadTypes(owner, owner.GetCustomAttributes<WithGroupAttribute>(false).Select(attribute => attribute.Groups), "WithGroup", "group"))
            {
                if (!group.IsDefined(typeof(ComponentGroupAttribute), false))
                {
                    Report($"{Describe(owner)} {owner}'s [WithGroup] names {group}, which is not marked [ComponentGroup].");
                    continue;
                }

                if (ExpandGroup(group) is { } groupContents)
                    contents.AddRange(groupContents.Select(contribution => contribution.Through($"group {group}")));
            }

            return contents;
        }

        /// <summary>A group's expanded components and tags, or null when the group is invalid or part of a cycle. Each group is expanded and reported once.</summary>
        private List<Contribution>? ExpandGroup(Type group)
        {
            int cycleStart = _groupPath.IndexOf(group);
            if (cycleStart >= 0)
            {
                string cycle = string.Join(" -> ", _groupPath.Skip(cycleStart).Append(group));
                if (_reportedCycles.Add(cycle)) Report($"Component groups form a cycle: {cycle}.");
                return null;
            }

            if (_groupContents.TryGetValue(group, out List<Contribution>? cached)) return cached;
            string? violation = GetRoleViolation(group) ?? GetStructViolation(group) ?? SpawnHookLayout.GetOtherViolation(group);
            if (violation is null && !group.IsDefined(typeof(WithComponentAttribute), false) && !group.IsDefined(typeof(WithGroupAttribute), false) &&
                !group.IsDefined(typeof(WithTagAttribute), false))
                violation = "it names no components, tags or groups";

            if (violation is not null)
            {
                Report($"Group {group} is invalid: {violation}.");
                _groupContents[group] = null;
                return null;
            }

            _groupPath.Add(group);
            List<Contribution> contents = ExpandDeclaration(group);
            _groupPath.RemoveAt(_groupPath.Count - 1);
            _groupContents[group] = contents;
            return contents;
        }

        /// <summary>The members, each once, with what they need and do not have among them, and what that needs in turn.</summary>
        private List<Type> AddNeeds(IEnumerable<Type> members)
        {
            List<Type> complete = [.. members.Distinct()];
            var present = complete.ToHashSet();
            // The list grows while it is walked, so what was added brings its own needs.
            for (var index = 0; index < complete.Count; index++) complete.AddRange(GetNeeds(complete[index]).Where(present.Add));
            return complete;
        }

        /// <summary>
        /// The components and tags that a component names in <see cref="NeedsAttribute"/>, groups expanded, and once all declarations are read also those that name it in
        /// <see cref="PartOfAttribute"/>. Each component's are read and reported once.
        /// </summary>
        private List<Type> GetNeeds(Type component)
        {
            if (_needs.TryGetValue(component, out List<Type>? cached)) return cached;
            var needs = new List<Type>();
            foreach (Type member in ReadTypes(component, component.GetCustomAttributes<NeedsAttribute>(false).Select(attribute => attribute.Members), "Needs", "member"))
            {
                if (member.IsDefined(typeof(ComponentGroupAttribute), false)) needs.AddRange(ExpandGroup(member)?.Select(contribution => contribution.Member) ?? []);
                else if (!IsTag(member) && !member.IsDefined(typeof(ComponentAttribute), false))
                    Report($"{Describe(component)} {component}'s [Needs] names {member}, which is not marked [Component], [ComponentGroup] or [Tag].");
                else if (IsTag(member) ? IsValidTag(member) : IsValidComponent(member)) needs.Add(member);
            }

            return _needs[component] = needs;
        }

        private bool IsValidComponent(Type component)
        {
            if (_validComponents.TryGetValue(component, out bool valid)) return valid;
            string? violation = GetRoleViolation(component) ?? GetStructViolation(component);
            if (violation is null && ColumnarLayout.IsColumnar(component) && string.Join("; ", ColumnarLayout.GetViolations(component)) is { Length: > 0 } columnar)
                violation = columnar;
            if (violation is null && !ColumnarLayout.IsColumnar(component) && ColumnarLayout.GetDestructorRefType(component) is not null)
                violation = "only a columnar component implements IColumnarDestructor; a struct-layout component implements IComponentDestructor";
            violation ??= JoinViolations(SpawnHookLayout.GetComponentViolations(component, ColumnarLayout.IsColumnar(component)));

            if (violation is not null) Report($"Component {component} is invalid: {violation}.");
            _validComponents[component] = violation is null;
            return violation is null;
        }

        /// <summary>Whether the tag has a valid shape: a component's shape without instance fields. Each tag is checked and reported once.</summary>
        private bool IsValidTag(Type tag)
        {
            if (_validTags.TryGetValue(tag, out bool valid)) return valid;
            string? violation = GetRoleViolation(tag) ?? GetStructViolation(tag);
            if (violation is null && tag.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length != 0) violation = "a tag must have no instance fields";
            violation ??= SpawnHookLayout.GetOtherViolation(tag);
            if (violation is not null) Report($"Tag {tag} is invalid: {violation}.");
            _validTags[tag] = violation is null;
            return violation is null;
        }

        /// <summary>The non-null types an attribute kind names on <paramref name="owner"/>, reporting null and empty lists.</summary>
        private IEnumerable<Type> ReadTypes(Type owner, IEnumerable<IReadOnlyList<Type>?> lists, string attribute, string kind)
        {
            foreach (IReadOnlyList<Type>? list in lists)
            {
                if (list is null || list.Any(type => type is null))
                {
                    Report($"{Describe(owner)} {owner} has a [{attribute}] that names a null {kind}.");
                    continue;
                }

                if (list.Count == 0) Report($"{Describe(owner)} {owner} has a [{attribute}] that names no {kind}s.");
                foreach (Type type in list) yield return type;
            }
        }

        private void AddNameClashes(string kind, IEnumerable<Type> types)
        {
            foreach (IGrouping<string?, Type> clash in types.GroupBy(type => type.FullName, StringComparer.Ordinal).Where(group => group.Count() > 1))
            {
                Report($"Several {kind} share the full name {clash.Key}: {string.Join(", ", clash.Select(type => type.AssemblyQualifiedName))}.");
            }
        }

        private void Report(string problem) => _problems.Add(problem);
    }

    /// <summary>Several violations as one, or null when there are none.</summary>
    private static string? JoinViolations(IEnumerable<string> violations) => string.Join("; ", violations) is { Length: > 0 } joined ? joined : null;

    /// <summary>A component or tag that a type contributes, and the groups and [PartOf] it came through, or null when the type itself declares it.</summary>
    private readonly record struct Contribution(Type Member, string? Path = null)
    {
        /// <summary>The same contribution reached through <paramref name="outer"/>, which goes before the path it already has.</summary>
        internal Contribution Through(string outer) => this with { Path = Path is null ? outer : outer + " via " + Path };
    }

    private static bool IsTag(Type type) => type.IsDefined(typeof(TagAttribute), false);

    private static string Describe(Type type) =>
        typeof(IArchetype).IsAssignableFrom(type) ? "Archetype" : type.IsDefined(typeof(ComponentGroupAttribute), false) ? "Group" : IsTag(type) ? "Tag" : "Component";

    /// <summary>
    /// The role rules: a type carries exactly one role marker, <see cref="IArchetype"/>, <see cref="ComponentAttribute"/>,
    /// <see cref="ComponentGroupAttribute"/> or <see cref="TagAttribute"/>. [PartOf] only declares membership, so it needs a component, group or tag marker
    /// beside it. Only archetypes and groups declare contents, and only components declare needs.
    /// </summary>
    private static string? GetRoleViolation(Type type)
    {
        bool isArchetype = typeof(IArchetype).IsAssignableFrom(type);
        bool isGroup = type.IsDefined(typeof(ComponentGroupAttribute), false);
        bool isComponent = type.IsDefined(typeof(ComponentAttribute), false);
        bool hasPartOf = type.IsDefined(typeof(PartOfAttribute), false);
        bool isTag = IsTag(type);
        bool declaresContents = type.IsDefined(typeof(WithComponentAttribute), false) || type.IsDefined(typeof(WithGroupAttribute), false) ||
            type.IsDefined(typeof(WithTagAttribute), false);
        int markers = (isArchetype ? 1 : 0) + (isGroup ? 1 : 0) + (isTag ? 1 : 0) + (isComponent ? 1 : 0);
        if (markers > 1) return "a type carries exactly one role marker: IArchetype, [Component], [ComponentGroup] or [Tag]";

        if (isArchetype && hasPartOf) return "an archetype cannot carry [PartOf]";
        if (hasPartOf && markers == 0) return "[PartOf] needs a role marker: mark a component [Component]";
        if (declaresContents && !isArchetype && !isGroup) return "only archetypes and groups may use [WithComponent], [WithGroup] and [WithTag]";
        if (!isComponent && type.IsDefined(typeof(NeedsAttribute), false)) return "only components may use [Needs]";
        return null;
    }

    /// <summary>The shape every schema type has: a struct that is not an enum, not generic and not a ref struct.</summary>
    private static string? GetValueTypeViolation(Type type)
    {
        if (!type.IsValueType || type.IsEnum) return "it must be a struct";
        if (type.IsGenericType) return "it and its containing types must be non-generic";
        if (type.IsByRefLike) return "it must not be a ref struct";
        return null;
    }

    /// <summary>Archetypes, components and groups are also named by generated code, so they must be reachable: neither private nor file-local.</summary>
    private static string? GetStructViolation(Type type)
    {
        if (GetValueTypeViolation(type) is { } violation) return violation;
        for (Type? current = type; current is not null; current = current.DeclaringType)
        {
            if (current.IsNestedPrivate || current.IsNestedFamily || current.IsNestedFamANDAssem) return "it and its containing types must not be private, protected or private protected";
            if (current.Name.Contains('<')) return "it and its containing types must not be file-local";
        }

        return null;
    }
}

/// <summary>An archetype with its runtime id, and its complete component set and tag set, each in metadata-name order.</summary>
internal sealed class ArchetypeDescriptor(int id, Type type, Type[] components, Type[] tags)
{
    private readonly Dictionary<Type, int> _tagIndices = tags.Select((tag, index) => (tag, index)).ToDictionary(entry => entry.tag, entry => entry.index);

    internal int Id { get; } = id;

    internal Type Type { get; } = type;

    internal IReadOnlyList<Type> Components { get; } = components;

    /// <summary>The tags, indexed by tag id: the ordinal order of their full names.</summary>
    internal IReadOnlyList<Type> Tags { get; } = tags;

    /// <summary>The tag's id in this archetype, or -1 when the archetype does not declare it.</summary>
    internal int GetTagIndex(Type tag) => _tagIndices.TryGetValue(tag, out int index) ? index : -1;

    /// <summary>The components that implement <see cref="IComponentDestructor"/> or <see cref="IColumnarDestructor{TRef}"/>, in component order.</summary>
    internal IReadOnlyList<Type> Destructors { get; } = [.. components.Where(static component =>
        typeof(IComponentDestructor).IsAssignableFrom(component) || ColumnarLayout.GetDestructorRefType(component) is not null)];

    /// <summary>Creates this archetype's storage for <typeparamref name="TWorld"/>, closing its generic storage types once by reflection.</summary>
    internal ArchetypeStorage<TWorld> CreateStorage<TWorld>(int archetypeCount) where TWorld : struct, IWorld
    {
        var storages = new ComponentStorage<TWorld>[Components.Count];
        for (var index = 0; index < storages.Length; index++)
        {
            Type storage = ColumnarLayout.IsColumnar(Components[index]) ? typeof(ColumnarComponentStorage<,,>) : typeof(ComponentStorage<,,>);
            storages[index] = (ComponentStorage<TWorld>)Activator.CreateInstance(storage.MakeGenericType(typeof(TWorld), Type, Components[index]), Id, archetypeCount)!;
        }

        var destructors = new DestructorInvoker<TWorld>[Destructors.Count];
        for (var index = 0; index < destructors.Length; index++)
        {
            Type invoker = ColumnarLayout.GetDestructorRefType(Destructors[index]) is { } refType
                ? typeof(ColumnarDestructorInvoker<,,,>).MakeGenericType(typeof(TWorld), Type, Destructors[index], refType)
                : typeof(DestructorInvoker<,,>).MakeGenericType(typeof(TWorld), Type, Destructors[index]);
            destructors[index] = (DestructorInvoker<TWorld>)Activator.CreateInstance(invoker)!;
        }

        var tags = new TagStorage<TWorld>[Tags.Count];
        for (var index = 0; index < tags.Length; index++)
        {
            tags[index] = (TagStorage<TWorld>)Activator.CreateInstance(typeof(TagStorage<,,>).MakeGenericType(typeof(TWorld), Type, Tags[index]), Id, archetypeCount)!;
        }

        SpawnValidatorInvoker<TWorld>[] validators = SpawnHookLayout.CreateValidators<TWorld>(Type, Components);
        SpawnedInvoker<TWorld>[] spawned = SpawnHookLayout.CreateSpawned<TWorld>(Type, Components);
        return (ArchetypeStorage<TWorld>)Activator.CreateInstance(typeof(ArchetypeStorage<,>).MakeGenericType(typeof(TWorld), Type), Id, storages, destructors, tags,
            validators, spawned)!;
    }
}

/// <summary>An archetype's runtime id in the current program's schema, cached per closed type.</summary>
internal static unsafe class ArchetypeId<TArchetype> where TArchetype : struct, IArchetype
{
    private static SchemaCache<int>? _cache;

    /// <summary>The archetype's runtime id. An archetype outside the schema throws, because no world has storage for it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Get() => SchemaCache<int>.Get(ref _cache, &Resolve);

    private static int Resolve(RuntimeSchema schema) => schema.GetId(typeof(TArchetype)) is var id and >= 0
        ? id
        : throw new InvalidOperationException($"Archetype {typeof(TArchetype)} is not in the StarEcs schema. List its assembly in EcsSettings.Assemblies.");
}

/// <summary>A value resolved from one program schema, which a closed generic type caches and resolves again when the program's schema changes.</summary>
internal sealed unsafe record SchemaCache<T>(RuntimeSchema Schema, T Value)
{
    /// <summary>
    /// The value cached for the current program's schema, resolved and cached first when the cache is empty or holds another schema's. A resolver that throws
    /// caches nothing. The cached value returns inline and resolving stays out of line, so narrowing a handle inside a query stays cheap.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static T Get(ref SchemaCache<T>? cache, delegate* managed<RuntimeSchema, T> resolve)
    {
        RuntimeSchema schema = ProgramState.Schema;
        SchemaCache<T>? current = Volatile.Read(ref cache);
        return current is not null && ReferenceEquals(current.Schema, schema) ? current.Value : Refresh(ref cache, schema, resolve);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T Refresh(ref SchemaCache<T>? cache, RuntimeSchema schema, delegate* managed<RuntimeSchema, T> resolve)
    {
        T value = resolve(schema);
        Volatile.Write(ref cache, new(schema, value));
        return value;
    }
}

/// <summary>A world with its runtime id.</summary>
internal sealed record WorldDescriptor(int Id, Type Type);

/// <summary>A world's runtime id in the current program's schema, cached per closed type.</summary>
internal static unsafe class WorldId<TWorld> where TWorld : struct, IWorld
{
    private static SchemaCache<int>? _cache;

    /// <summary>The world's runtime id. A world outside the schema throws, because it cannot be created.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Get() => SchemaCache<int>.Get(ref _cache, &Resolve);

    private static int Resolve(RuntimeSchema schema) => schema.GetWorldId(typeof(TWorld)) is var id and >= 0
        ? id
        : throw new InvalidOperationException($"World {typeof(TWorld)} is not in the StarEcs schema. List its assembly in EcsSettings.Assemblies.");
}
