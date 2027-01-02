using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace StarEcs.Generators;

/// <summary>
/// Checks the schema declarations of one compilation: roles, shapes, member lists, columnar fields, destructor and spawn hook forms, and the paths by which
/// members reach archetypes. The runtime checks the same rules again for the whole program, because assemblies that do not reference one another can only
/// be compared there.
/// </summary>
internal static class SchemaRules
{
    private static readonly string[] ComponentForms = ["IComponentValidator", "IComponentSpawned"];
    private static readonly string[] ColumnarForms = ["IColumnarValidator", "IColumnarSpawned"];
    private static readonly string[] ArchetypeForms = ["IArchetypeValidator", "IArchetypeSpawned"];

    /// <summary>The attributes that name members or archetypes, with what each names. A member is a component, a group or a tag.</summary>
    private static readonly (string Attribute, string Kind)[] MemberLists =
        [("WithComponent", "component"), ("WithTag", "tag"), ("WithGroup", "group"), ("PartOf", "archetype"), ("Needs", "member")];

    internal static void Analyze(SymbolAnalysisContext context, MembershipIndex memberships)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (StarEcsSymbols.IsWorld(type) && GetValueTypeViolation(type) is { } worldViolation) Report(context, "World", type, worldViolation, GetLocation(type));
        if (!StarEcsSymbols.IsArchetype(type) && !type.GetAttributes().Any(StarEcsSymbols.IsSchemaAttribute)) return;

        // A type in the wrong role or shape breaks further rules only as a consequence, so those are left out, as the runtime leaves them out.
        if ((GetRoleViolation(type) ?? GetStructViolation(type)) is { } violation)
        {
            Report(context, Describe(type), type, violation, GetLocation(type));
            return;
        }

        foreach (var (rule, location) in GetMemberListViolations(type, context.CancellationToken).Concat(GetContentViolations(type)))
            Report(context, Describe(type), type, rule, location);
        ReportRepeatedMembers(context, type, memberships);
    }

    private static void Report(SymbolAnalysisContext context, string role, INamedTypeSymbol type, string violation, Location location) =>
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidSchemaDeclaration, location, role, type.ToDisplayString(), violation));

    private static string Describe(INamedTypeSymbol type) =>
        StarEcsSymbols.IsArchetype(type) ? "Archetype" : StarEcsSymbols.IsComponentGroup(type) ? "Group" : StarEcsSymbols.IsTag(type) ? "Tag" : "Component";

    /// <summary>A type carries exactly one role marker, <c>[PartOf]</c> stands beside one, only archetypes and groups declare contents, and only components needs.</summary>
    private static string? GetRoleViolation(INamedTypeSymbol type)
    {
        var isArchetype = StarEcsSymbols.IsArchetype(type);
        var isGroup = StarEcsSymbols.IsComponentGroup(type);
        var markers = new[] { isArchetype, isGroup, StarEcsSymbols.IsTag(type), StarEcsSymbols.IsComponent(type) }.Count(static marker => marker);
        var isPartOf = type.GetAttributes().Any(StarEcsSymbols.IsPartOfAttribute);
        if (markers > 1) return "a type carries exactly one role marker: IArchetype, [Component], [ComponentGroup] or [Tag]";
        if (isArchetype && isPartOf) return "an archetype cannot carry [PartOf]";
        if (isPartOf && markers == 0) return "[PartOf] needs a role marker: mark a component [Component]";
        if (!isArchetype && !isGroup && DeclaresContents(type)) return "only archetypes and groups may use [WithComponent], [WithGroup] and [WithTag]";
        return !StarEcsSymbols.IsComponent(type) && type.GetAttributes().Any(StarEcsSymbols.IsNeedsAttribute) ? "only components may use [Needs]" : null;
    }

    private static bool DeclaresContents(INamedTypeSymbol type) => type.GetAttributes().Any(static attribute => StarEcsSymbols.IsSchemaAttribute(attribute) &&
        attribute.AttributeClass!.Name is "WithComponentAttribute" or "WithGroupAttribute" or "WithTagAttribute");

    private static string? GetValueTypeViolation(INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Struct) return "it must be a struct";
        if (StarEcsSymbols.IsInGenericType(type)) return "it and its containing types must be non-generic";
        return type.IsRefLikeType ? "it must not be a ref struct" : null;
    }

    /// <summary>Generated code names these types wherever a query uses them, so it must be able to reach them. Only a query that can see a world names it.</summary>
    private static string? GetStructViolation(INamedTypeSymbol type)
    {
        if (GetValueTypeViolation(type) is { } violation) return violation;
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal)
                return "it and its containing types must not be private, protected or private protected";
            if (current.IsFileLocal) return "it and its containing types must not be file-local";
        }

        return null;
    }

    /// <summary>Every <c>[WithComponent]</c>, <c>[WithTag]</c>, <c>[WithGroup]</c> and <c>[PartOf]</c> list that is empty, or names null or a type in another role.</summary>
    private static IEnumerable<(string Rule, Location Location)> GetMemberListViolations(INamedTypeSymbol type, CancellationToken cancellation)
    {
        foreach (var attribute in type.GetAttributes())
        {
            var (name, kind) = MemberLists.FirstOrDefault(list => StarEcsSymbols.IsStarEcsAttribute(attribute, list.Attribute + "Attribute"));

            // An attribute whose argument does not compile has no arguments to read.
            if (name is null || attribute.ConstructorArguments.Length == 0) continue;
            var location = attribute.ApplicationSyntaxReference?.GetSyntax(cancellation).GetLocation() ?? GetLocation(type);
            var members = StarEcsSymbols.GetTypeArguments(attribute);
            if (members.Length == 0) yield return ($"its [{name}] names no {kind}s", location);
            foreach (var member in members)
            {
                if (member is null) yield return ($"its [{name}] names a null {kind}", location);
                else if (member.TypeKind != TypeKind.Error && GetMemberViolation(kind, member) is { } violation)
                    yield return ($"its [{name}] names '{member.ToDisplayString()}', {violation}", location);
            }
        }
    }

    private static string? GetMemberViolation(string kind, ITypeSymbol member) => kind switch
    {
        "component" => StarEcsSymbols.IsTag(member) ? "which is a tag; name it in [WithTag]" : StarEcsSymbols.IsComponent(member) ? null : "which is not marked [Component]",
        "tag" => StarEcsSymbols.IsTag(member) ? null : "which is not marked [Tag]",
        "group" => StarEcsSymbols.IsComponentGroup(member) ? null : "which is not marked [ComponentGroup]",
        "member" => StarEcsSymbols.IsComponent(member) || StarEcsSymbols.IsComponentGroup(member) || StarEcsSymbols.IsTag(member) ? null
            : "which is not marked [Component], [ComponentGroup] or [Tag]",
        _ => member is INamedTypeSymbol target && StarEcsSymbols.IsArchetype(target) || StarEcsSymbols.IsComponent(member) ? null : "which is neither an archetype nor a component",
    };

    /// <summary>The rules that hold for one role only: what a group contains, what a tag may not, and a component's or archetype's fields, destructor and hooks.</summary>
    private static IEnumerable<(string Rule, Location Location)> GetContentViolations(INamedTypeSymbol type)
    {
        if (StarEcsSymbols.IsArchetype(type)) return GetArchetypeHookViolations(type).Select(rule => (rule, GetLocation(type)));
        if (StarEcsSymbols.IsComponentGroup(type)) return GetGroupViolations(type).Select(rule => (rule, GetLocation(type)));
        if (StarEcsSymbols.IsTag(type)) return GetTagViolations(type);
        return StarEcsSymbols.IsColumnar(type)
            ? GetColumnarViolations(type).Concat(GetComponentHookViolations(type, columnar: true).Select(rule => (rule, GetLocation(type))))
            : GetDestructorRefs(type).Select(static _ => "only a columnar component implements IColumnarDestructor; a struct-layout component implements IComponentDestructor")
                .Concat(GetComponentHookViolations(type, columnar: false)).Select(rule => (rule, GetLocation(type)));
    }

    private static IEnumerable<string> GetGroupViolations(INamedTypeSymbol group)
    {
        if (!DeclaresContents(group)) yield return "it names no components, tags or groups";
        if (FindCycle(group) is { } cycle) yield return "component groups form a cycle: " + cycle;
        foreach (var violation in GetHooklessViolations(group)) yield return violation;
    }

    /// <summary>The nested groups that lead from the group back to itself, or null when none do.</summary>
    private static string? FindCycle(INamedTypeSymbol group)
    {
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var path = new List<INamedTypeSymbol>();
        return Visit(group) ? string.Join(" -> ", path.Append(group).Select(static member => member.ToDisplayString())) : null;

        bool Visit(INamedTypeSymbol current)
        {
            path.Add(current);
            foreach (var nested in current.GetAttributes().Where(static attribute => StarEcsSymbols.IsStarEcsAttribute(attribute, "WithGroupAttribute"))
                .SelectMany(static attribute => StarEcsSymbols.GetTypeArguments(attribute)).OfType<INamedTypeSymbol>())
                if (SymbolEqualityComparer.Default.Equals(nested, group) || visited.Add(nested) && Visit(nested)) return true;
            path.RemoveAt(path.Count - 1);
            return false;
        }
    }

    private static IEnumerable<(string Rule, Location Location)> GetTagViolations(INamedTypeSymbol tag)
    {
        if (tag.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(static field => !field.IsStatic) is { } field) yield return ("a tag must have no instance fields", GetFieldLocation(field));
        foreach (var violation in GetHooklessViolations(tag)) yield return (violation, GetLocation(tag));
    }

    /// <summary>The columnar rules, except that the component and its containing types are partial, which has a diagnostic of its own (SECS017).</summary>
    private static IEnumerable<(string Rule, Location Location)> GetColumnarViolations(INamedTypeSymbol component)
    {
        var fields = component.GetMembers().OfType<IFieldSymbol>().Where(static field => !field.IsStatic).ToArray();
        if (fields.Length == 0) yield return ("a columnar component needs at least one field", GetLocation(component));
        foreach (var field in fields)
            foreach (var violation in GetColumnViolations(field)) yield return (violation, GetFieldLocation(field));

        // The generator adds no views beside a member that takes one of their names, so with views present only its own nested types have such names.
        var hasViews = component.AllInterfaces.Any(static candidate => StarEcsSymbols.IsStarEcsType(candidate, "IColumnarComponent", 1));
        foreach (var member in component.GetMembers().Where(static member => ColumnarModel.ReservedNames.Contains(member.Name)))
        {
            var kind = member switch
            {
                IFieldSymbol { IsStatic: true } => "field",
                INamedTypeSymbol when !hasViews => "nested type",
                IPropertySymbol when !hasViews => "property",
                IMethodSymbol { MethodKind: MethodKind.Ordinary } when !hasViews => "method",
                _ => null,
            };
            if (kind is not null) yield return ($"{kind} {member.Name} uses a name the generated views take", GetLocation(member));
        }

        if (component.AllInterfaces.Any(static candidate => StarEcsSymbols.IsStarEcsType(candidate, "IComponentDestructor", 0)))
            yield return ($"a columnar component's destructor implements IColumnarDestructor<{component.Name}.Ref>, not IComponentDestructor", GetLocation(component));
        foreach (var view in GetDestructorRefs(component).Where(view => !IsOwnView(component, view, "Ref")))
            yield return ($"its destructor implements IColumnarDestructor<{DescribeArgument(view)}>; a columnar component's destructor takes its own Ref", GetLocation(component));
    }

    private static IEnumerable<string> GetColumnViolations(IFieldSymbol field)
    {
        if (field.AssociatedSymbol is IPropertySymbol property)
        {
            yield return $"auto-property {property.Name} is not a column; a columnar component stores only public, mutable fields";
            yield break;
        }

        if (field.DeclaredAccessibility != Accessibility.Public) yield return $"field {field.Name} is not public";
        if (field.IsReadOnly) yield return $"field {field.Name} is readonly";
        if (field.IsFixedSizeBuffer) yield return $"field {field.Name} is a fixed-size buffer, which cannot be a column";
        else if (field.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer) yield return $"field {field.Name} is a pointer, which cannot be a column";
        if (ColumnarModel.ReservedNames.Contains(field.Name)) yield return $"field {field.Name} uses a name the generated views take";
    }

    /// <summary>The struct forms name the component itself, the columnar forms its own <c>ReadOnlyRef</c>, and an archetype form belongs on an archetype.</summary>
    private static IEnumerable<string> GetComponentHookViolations(INamedTypeSymbol component, bool columnar)
    {
        foreach (var (form, argument) in GetHooks(component))
        {
            var hook = $"{form}<{DescribeArgument(argument)}>";
            if (ArchetypeForms.Contains(form))
            {
                yield return $"it implements {hook}, which only an archetype implements";
            }
            else if (ComponentForms.Contains(form))
            {
                if (columnar) yield return $"it implements {hook}; a columnar component implements {ColumnarForms[Array.IndexOf(ComponentForms, form)]}<{component.Name}.ReadOnlyRef>";
                else if (!SymbolEqualityComparer.Default.Equals(argument, component)) yield return $"its {hook} names another type; a hook interface names the implementing type itself";
            }
            else if (!columnar)
            {
                yield return $"only a columnar component implements {hook}; a struct-layout component implements {ComponentForms[Array.IndexOf(ColumnarForms, form)]}<{component.Name}>";
            }
            else if (!IsOwnView(component, argument, "ReadOnlyRef"))
            {
                yield return $"its {hook} names another type; a columnar component's hooks take its own ReadOnlyRef";
            }
        }
    }

    private static IEnumerable<string> GetArchetypeHookViolations(INamedTypeSymbol archetype)
    {
        foreach (var (form, argument) in GetHooks(archetype))
        {
            var hook = $"{form}<{DescribeArgument(argument)}>";
            if (!ArchetypeForms.Contains(form)) yield return $"it implements {hook}, which only a component implements; an archetype implements the archetype forms";
            else if (!SymbolEqualityComparer.Default.Equals(argument, archetype)) yield return $"its {hook} names another type; a hook interface names the implementing type itself";
        }
    }

    private static IEnumerable<string> GetHooklessViolations(INamedTypeSymbol type) =>
        GetHooks(type).Take(1).Select(static hook => $"it implements {hook.Form}<{DescribeArgument(hook.Argument)}>; only components and archetypes have spawn hooks");

    private static IEnumerable<(string Form, ITypeSymbol Argument)> GetHooks(INamedTypeSymbol type) => type.AllInterfaces
        .Where(static candidate => candidate.Arity == 1 && ComponentForms.Concat(ColumnarForms).Concat(ArchetypeForms).Any(form => StarEcsSymbols.IsStarEcsType(candidate, form, 1)))
        .Select(static candidate => (candidate.Name, candidate.TypeArguments[0]));

    private static IEnumerable<ITypeSymbol> GetDestructorRefs(INamedTypeSymbol component) =>
        component.AllInterfaces.Where(static candidate => StarEcsSymbols.IsStarEcsType(candidate, "IColumnarDestructor", 1)).Select(static candidate => candidate.TypeArguments[0]);

    private static bool IsOwnView(INamedTypeSymbol component, ITypeSymbol view, string name) => view.Name == name && SymbolEqualityComparer.Default.Equals(view.ContainingType, component);

    private static string DescribeArgument(ITypeSymbol argument) => argument.ContainingType is { } container ? $"{container.Name}.{argument.Name}" : argument.Name;

    /// <summary>
    /// Reports each member that reaches an archetype by more than one path. A repeat on an archetype of this assembly is reported there, once. A repeat that
    /// this assembly brings to a referenced archetype is reported at the component, tag or group that brings it, as is a <c>[PartOf]</c> naming one archetype
    /// twice.
    /// </summary>
    private static void ReportRepeatedMembers(SymbolAnalysisContext context, INamedTypeSymbol type, MembershipIndex memberships)
    {
        if (StarEcsSymbols.IsArchetype(type))
        {
            foreach (var member in memberships.GetContributedMembers(type)) ReportRepeat(context, type, member, type, memberships);
            return;
        }

        var targets = type.GetAttributes().Where(StarEcsSymbols.IsPartOfAttribute).SelectMany(static attribute => StarEcsSymbols.GetTypeArguments(attribute)).OfType<INamedTypeSymbol>()
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).Where(StarEcsSymbols.IsArchetype).ToArray();
        if (targets.Length == 0) return;

        var members = StarEcsSymbols.IsComponentGroup(type) ? memberships.GetContributedMembers(type) : ImmutableArray.Create(type);
        foreach (var archetype in targets)
        {
            var isOwnArchetype = SymbolEqualityComparer.Default.Equals(archetype.ContainingAssembly, context.Compilation.Assembly);
            var reportedThere = isOwnArchetype ? memberships.GetContributedMembers(archetype) : ImmutableArray<INamedTypeSymbol>.Empty;
            foreach (var member in members.Where(member => !reportedThere.Contains(member, SymbolEqualityComparer.Default))) ReportRepeat(context, archetype, member, type, memberships);
        }
    }

    private static void ReportRepeat(SymbolAnalysisContext context, INamedTypeSymbol archetype, INamedTypeSymbol member, INamedTypeSymbol declaration, MembershipIndex memberships)
    {
        var paths = memberships.GetPaths(archetype, member);
        if (paths.Length > 1)
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.RepeatedMember, GetLocation(declaration), Describe(member), member.ToDisplayString(), archetype.ToDisplayString(),
                string.Join("; ", paths)));
        }
    }

    private static Location GetLocation(ISymbol symbol) => symbol.Locations.FirstOrDefault(static location => location.IsInSource) ?? Location.None;

    /// <summary>Where the field is declared, which for an auto-property's hidden field is the property.</summary>
    private static Location GetFieldLocation(IFieldSymbol field) => GetLocation(field.AssociatedSymbol ?? field);
}
