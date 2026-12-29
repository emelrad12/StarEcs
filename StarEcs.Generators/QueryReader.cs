using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace StarEcs.Generators;

internal enum QueryParameterKind
{
    Entity,
    Read,
    Write,
    Uniform,

    /// <summary>A vectorized query's <c>ReadOnlySpan&lt;T&gt;</c> component.</summary>
    ReadSpan,

    /// <summary>A vectorized query's <c>Span&lt;T&gt;</c> component.</summary>
    WriteSpan,

    /// <summary>A vectorized query's plain <c>QueryBatch</c>, without entity handles.</summary>
    Batch,

    /// <summary>A vectorized query's <c>QueryBatch&lt;TWorld&gt;</c>, with world handles.</summary>
    WorldBatch,

    /// <summary>A vectorized query's <c>QueryBatch&lt;TWorld, TArchetype&gt;</c>, with typed handles.</summary>
    TypedBatch,

    /// <summary>A per-entity query's columnar component as its writable <c>Ref</c> view.</summary>
    RefView,

    /// <summary>A per-entity query's columnar component as its <c>ReadOnlyRef</c> view.</summary>
    ReadOnlyRefView,

    /// <summary>A vectorized query's columnar component as its writable <c>Columns</c> view.</summary>
    ColumnsView,

    /// <summary>A vectorized query's columnar component as its <c>ReadOnlyColumns</c> view.</summary>
    ReadOnlyColumnsView,
}

/// <summary>A query read from its method, still as symbols. <see cref="QueryReader"/> creates one only for a query whose shape is valid.</summary>
internal sealed record QueryDeclaration(IMethodSymbol Method, INamedTypeSymbol[] Archetypes, INamedTypeSymbol[] Without, TagFilters TagFilters, QueryParameterDeclaration[] Parameters,
    int VectorSize)
{
    /// <summary>The tags each visited entity must have set, from <c>[IfTag]</c>.</summary>
    internal INamedTypeSymbol[] IfTags => TagFilters.IfTags;

    /// <summary>The tags each visited entity must have clear, from <c>[IfNotTag]</c>.</summary>
    internal INamedTypeSymbol[] IfNotTags => TagFilters.IfNotTags;
}

/// <summary>A query's <c>[IfTag]</c> and <c>[IfNotTag]</c> tags, each list in declaration order.</summary>
internal sealed record TagFilters(INamedTypeSymbol[] IfTags, INamedTypeSymbol[] IfNotTags);

internal sealed record QueryParameterDeclaration(IParameterSymbol Parameter, QueryParameterKind Kind, ITypeSymbol? Component = null);

/// <summary>
/// Reads a <c>[Query]</c> method for both the generator and the analyzer. The analyzer passes a report callback and a membership index, and every
/// violation is reported. The generator passes neither: it only needs to know whether the query's shape is valid, so it never proves membership.
/// </summary>
internal sealed class QueryReader(Action<Diagnostic>? report, MembershipIndex? memberships)
{
    /// <summary>
    /// Reads a query. With no archetype named it matches archetypes at runtime by its components and <c>[Without]</c> exclusions; with one or more named, every
    /// named archetype must provably have every queried component. The optional entity is a typed entity for one archetype and an Entity<TWorld> otherwise.
    /// </summary>
    internal QueryDeclaration? Read(IMethodSymbol method)
    {
        var queryAttributes = method.GetAttributes().Where(StarEcsSymbols.IsAnyQueryAttribute).ToArray();
        if (queryAttributes.Length > 1)
        {
            ReportInvalidQuery(method, GetLocation(method), "it may have [Query] or [VectorizedQuery], not both");
            return null;
        }

        if (GetQueryDeclarationViolation(method) is { } declarationViolation)
        {
            ReportInvalidQuery(method, GetLocation(method), declarationViolation);
            return null;
        }

        var attribute = queryAttributes[0];
        var vectorized = StarEcsSymbols.IsVectorizedQueryAttribute(attribute);
        var queryAttributeName = vectorized ? "VectorizedQuery" : "Query";

        // Only a [VectorizedQuery] has a vector size.
        var vectorSize = 0;
        if (vectorized && !TryReadVectorSize(method, attribute, out vectorSize)) return null;
        if (ReadQueryArchetypes(method, attribute, queryAttributeName) is not { } archetypes) return null;
        if (ReadWithout(method, argumentFree: archetypes.Length == 0, queryAttributeName) is not { } without) return null;
        if (ReadTagFilters(method, archetypes) is not { } tagFilters) return null;

        // Every parameter is read even after an invalid one, so that all violations are reported together.
        var query = new QueryContext(method, archetypes, without, vectorized);
        var parameters = method.Parameters.Select(parameter => ReadParameter(query, parameter)).ToArray();
        if (parameters.Any(static parameter => parameter is null)) return null;

        if (vectorized && !query.HasBatch)
        {
            ReportInvalidQuery(method, GetLocation(method), "a vectorized query takes one QueryBatch parameter");
            return null;
        }

        if (archetypes.Length == 0 && query.Components.Count == 0)
        {
            ReportInvalidQuery(method, GetLocation(method), "an argument-free query needs at least one in or ref component");
            return null;
        }

        return new(method, archetypes, without, tagFilters, parameters!, vectorSize);
    }

    /// <summary>A query while its parameters are read: what its attributes declare, and what the parameters read so far have bound.</summary>
    private sealed class QueryContext(IMethodSymbol method, INamedTypeSymbol[] archetypes, INamedTypeSymbol[] without, bool vectorized)
    {
        internal IMethodSymbol Method { get; } = method;

        internal INamedTypeSymbol[] Archetypes { get; } = archetypes;

        internal INamedTypeSymbol[] Without { get; } = without;

        internal bool Vectorized { get; } = vectorized;

        internal HashSet<ITypeSymbol> Components { get; } = new(SymbolEqualityComparer.Default);

        internal bool HasEntity { get; set; }

        internal bool HasBatch { get; set; }
    }

    /// <summary>Reads one parameter by its type and how it is passed. Null after reporting a violation.</summary>
    private QueryParameterDeclaration? ReadParameter(QueryContext query, IParameterSymbol parameter)
    {
        if (StarEcsSymbols.GetColumnarView(parameter.Type) is { } view) return ReadView(query, parameter, view.Component, view.Name);
        if (StarEcsSymbols.IsQueryBatch(parameter.Type)) return ReadBatch(query, parameter);
        if (StarEcsSymbols.IsSpan(parameter.Type) && parameter.RefKind == RefKind.None) return ReadSpan(query, parameter);
        if (StarEcsSymbols.IsTypedEntity(parameter.Type) || StarEcsSymbols.IsWorldEntity(parameter.Type)) return ReadEntity(query, parameter);
        if (parameter.RefKind is RefKind.In or RefKind.Ref) return ReadStruct(query, parameter);
        return ReadUniform(query, parameter);
    }

    /// <summary>
    /// A columnar view: by value, <c>Ref</c> or <c>ReadOnlyRef</c> in a per-entity query and <c>Columns</c> or <c>ReadOnlyColumns</c> in a vectorized one. Null
    /// after reporting a violation (SECS008, SECS019).
    /// </summary>
    private QueryParameterDeclaration? ReadView(QueryContext query, IParameterSymbol parameter, INamedTypeSymbol component, string view)
    {
        if (parameter.RefKind != RefKind.None) return Reject(query, parameter, $"a columnar view is passed by value, as {component.Name}.{view}");

        var isVectorView = view is "Columns" or "ReadOnlyColumns";
        if (isVectorView != query.Vectorized)
        {
            var expected = query.Vectorized ? $"{component.Name}.Columns or {component.Name}.ReadOnlyColumns" : $"{component.Name}.Ref or {component.Name}.ReadOnlyRef";
            Report(Diagnostics.ColumnarViewForm, GetLocation(parameter), query.Method.ToDisplayString(), parameter.Name, $"{component.Name}.{view}",
                query.Vectorized ? "[VectorizedQuery]" : "[Query]", expected);
            return null;
        }

        return ReadComponent(query, parameter, component, view switch
        {
            "Ref" => QueryParameterKind.RefView,
            "ReadOnlyRef" => QueryParameterKind.ReadOnlyRefView,
            "Columns" => QueryParameterKind.ColumnsView,
            _ => QueryParameterKind.ReadOnlyColumnsView,
        });
    }

    /// <summary>A vectorized query's <c>Span&lt;T&gt;</c> or <c>ReadOnlySpan&lt;T&gt;</c> component. Null after reporting a violation.</summary>
    private QueryParameterDeclaration? ReadSpan(QueryContext query, IParameterSymbol parameter)
    {
        if (!query.Vectorized) return Reject(query, parameter, "span components need [VectorizedQuery]");

        var element = ((INamedTypeSymbol)parameter.Type).TypeArguments[0];
        if (IsColumnarStructWay(parameter, element)) return null;
        return ReadComponent(query, parameter, element, StarEcsSymbols.IsReadOnlySpan(parameter.Type) ? QueryParameterKind.ReadSpan : QueryParameterKind.WriteSpan);
    }

    /// <summary>
    /// A per-entity query's one entity: <c>Entity&lt;TWorld, TArchetype&gt;</c> for one archetype and <c>Entity&lt;TWorld&gt;</c> otherwise, where the world is the
    /// callback's type parameter or, in a callback without one, the only world the query runs in. Null after reporting a violation.
    /// </summary>
    private QueryParameterDeclaration? ReadEntity(QueryContext query, IParameterSymbol parameter)
    {
        if (query.Vectorized) return Reject(query, parameter, "a vectorized query gets entity handles from its QueryBatch");

        var entity = (INamedTypeSymbol)parameter.Type;
        if (GetWorldViolation(query.Method, entity.TypeArguments[0]) is { } violation) return Reject(query, parameter, violation);

        var valid = !query.HasEntity && parameter.RefKind == RefKind.None &&
            (query.Archetypes.Length == 1
                ? StarEcsSymbols.IsTypedEntity(entity) && SymbolEqualityComparer.Default.Equals(entity.TypeArguments[1], query.Archetypes[0])
                : StarEcsSymbols.IsWorldEntity(entity));
        if (!valid)
        {
            return Reject(query, parameter, query.Archetypes.Length == 1
                ? "the optional entity must be a by-value Entity<TWorld, TArchetype> for this query"
                : "the optional entity must be a by-value Entity<TWorld> for a query that does not name exactly one archetype");
        }

        query.HasEntity = true;
        return new(parameter, QueryParameterKind.Entity);
    }

    /// <summary>A per-entity query's <c>in</c> or <c>ref</c> component. Null after reporting a violation.</summary>
    private QueryParameterDeclaration? ReadStruct(QueryContext query, IParameterSymbol parameter)
    {
        if (query.Vectorized) return Reject(query, parameter, "a vectorized query takes components as Span<T> or ReadOnlySpan<T>");
        if (IsColumnarStructWay(parameter, parameter.Type)) return null;
        return ReadComponent(query, parameter, parameter.Type, parameter.RefKind == RefKind.In ? QueryParameterKind.Read : QueryParameterKind.Write);
    }

    /// <summary>
    /// A by-value argument that every callback of the query receives. A component is none, because a component taken by value is one whose <c>in</c> or
    /// <c>ref</c> was forgotten. Null after reporting a violation.
    /// </summary>
    private QueryParameterDeclaration? ReadUniform(QueryContext query, IParameterSymbol parameter)
    {
        if (parameter.RefKind != RefKind.None) return Reject(query, parameter, "only by-value uniform, in component, and ref component parameters are supported");
        if (IsColumnarStructWay(parameter, parameter.Type)) return null;
        if (StarEcsSymbols.IsComponent(parameter.Type))
        {
            return Reject(query, parameter, $"component '{parameter.Type.ToDisplayString()}' is taken by value, which would pass one value to every call; take it as " +
                (query.Vectorized ? $"Span<{parameter.Type.Name}> or ReadOnlySpan<{parameter.Type.Name}>" : "in or ref"));
        }

        if (parameter.Type.IsRefLikeType || parameter.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer ||
            query.Method.Arity == 1 && ContainsTypeParameter(parameter.Type, query.Method.TypeParameters[0]))
            return Reject(query, parameter, "uniform arguments must be storable independently of the query world");
        return new(parameter, QueryParameterKind.Uniform);
    }

    /// <summary>Reports a columnar component taken as <c>in</c>, <c>ref</c>, a value or a span, which has no struct to bind.</summary>
    private bool IsColumnarStructWay(IParameterSymbol parameter, ITypeSymbol component)
    {
        if (!StarEcsSymbols.IsColumnar(component)) return false;
        Report(Diagnostics.ColumnarStructWay, GetLocation(parameter), component.ToDisplayString(), "bind",
            $"take {component.Name}.Ref or {component.Name}.ReadOnlyRef in a [Query], or {component.Name}.Columns or {component.Name}.ReadOnlyColumns in a [VectorizedQuery]");
        return true;
    }

    /// <summary>
    /// A component parameter, checked as every query checks its component: a struct, provably in every named archetype, bound once, and not excluded by
    /// <c>[Without]</c>. Null after reporting a violation.
    /// </summary>
    private QueryParameterDeclaration? ReadComponent(QueryContext query, IParameterSymbol parameter, ITypeSymbol type, QueryParameterKind kind)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct } component) return Reject(query, parameter, $"component '{type.ToDisplayString()}' must be a struct");
        if (!StarEcsSymbols.IsComponent(component)) return Reject(query, parameter, $"component '{component.ToDisplayString()}' is not marked [Component]");
        if (!ProveMembership(component, query.Archetypes, GetLocation(parameter), isTag: false, archetype => CreateInvalidQueryParameter(query.Method, parameter,
            $"component '{component.ToDisplayString()}' does not belong to archetype '{archetype.ToDisplayString()}'")))
            return null;

        if (!query.Components.Add(component))
        {
            Report(Diagnostics.DuplicateQueryComponent, GetLocation(parameter), query.Method.ToDisplayString(), component.ToDisplayString());
            return null;
        }

        if (query.Without.Contains(component, SymbolEqualityComparer.Default))
        {
            Report(Diagnostics.InvalidWithout, GetLocation(parameter), query.Method.ToDisplayString(), $"'{component.ToDisplayString()}' is also a queried component");
            return null;
        }

        return new(parameter, kind, component);
    }

    /// <summary>
    /// A vectorized query's one <c>QueryBatch</c>, mirroring the entity parameter: <c>QueryBatch&lt;TWorld, TArchetype&gt;</c> for one
    /// archetype, <c>QueryBatch&lt;TWorld&gt;</c> otherwise, or the plain <c>QueryBatch</c> for either. Its world is named as the entity's is. Null after
    /// reporting a violation.
    /// </summary>
    private QueryParameterDeclaration? ReadBatch(QueryContext query, IParameterSymbol parameter)
    {
        if (!query.Vectorized) return Reject(query, parameter, "a QueryBatch needs [VectorizedQuery]");
        if (query.HasBatch) return Reject(query, parameter, "a vectorized query takes one QueryBatch parameter");

        query.HasBatch = true;
        var batch = (INamedTypeSymbol)parameter.Type;
        if (parameter.RefKind == RefKind.None && batch.Arity == 0) return new(parameter, QueryParameterKind.Batch);

        if (GetWorldViolation(query.Method, batch.TypeArguments[0]) is { } violation) return Reject(query, parameter, violation);

        var valid = parameter.RefKind == RefKind.None &&
            (query.Archetypes.Length == 1 ? batch.Arity == 2 && SymbolEqualityComparer.Default.Equals(batch.TypeArguments[1], query.Archetypes[0]) : batch.Arity == 1);
        if (!valid)
        {
            return Reject(query, parameter, query.Archetypes.Length == 1
                ? "the batch must be QueryBatch<TWorld, TArchetype> or QueryBatch for this query"
                : "the batch must be QueryBatch<TWorld> or QueryBatch for a query that does not name exactly one archetype");
        }

        return new(parameter, batch.Arity == 2 ? QueryParameterKind.TypedBatch : QueryParameterKind.WorldBatch);
    }

    /// <summary>The largest vector: one aligned 256-slot block, whose mask is one AVX2 operation.</summary>
    private const int MaximumVectorSize = 256;

    /// <summary>Whether <paramref name="size"/> is a power of two from 1 to 256, as vector sizes must be.</summary>
    private static bool IsVectorSize(int size) => size is > 0 and <= MaximumVectorSize && (size & (size - 1)) == 0;

    /// <summary>Reads the <c>VectorSize</c> that a <c>[VectorizedQuery]</c> must state. False after reporting a missing or invalid one.</summary>
    private bool TryReadVectorSize(IMethodSymbol method, AttributeData attribute, out int vectorSize)
    {
        var argument = attribute.NamedArguments.FirstOrDefault(static argument => argument.Key == "VectorSize");
        vectorSize = argument.Value.Value is int value ? value : 0;
        if (IsVectorSize(vectorSize)) return true;

        ReportInvalidQuery(method, GetLocation(attribute, method),
            argument.Key is null ? "a [VectorizedQuery] needs a VectorSize" : $"VectorSize must be a power of two from 1 to {MaximumVectorSize}, not {vectorSize}");
        return false;
    }

    /// <summary>
    /// The query's <c>[IfTag]</c> and <c>[IfNotTag]</c> tags. Each must be a <c>[Tag]</c> type named once across both lists, and every
    /// named archetype must provably declare it; an argument-free query matches at runtime and needs no proof.
    /// </summary>
    private TagFilters? ReadTagFilters(IMethodSymbol method, INamedTypeSymbol[] archetypes)
    {
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var ifTags = new List<INamedTypeSymbol>();
        var ifNotTags = new List<INamedTypeSymbol>();
        foreach (var attribute in method.GetAttributes().Where(StarEcsSymbols.IsTagFilterAttribute))
        {
            var name = attribute.AttributeClass!.Name.Substring(0, attribute.AttributeClass.Name.Length - "Attribute".Length);
            var types = StarEcsSymbols.GetTypeArguments(attribute);
            if (types.Length == 0)
            {
                Report(Diagnostics.InvalidTagFilter, GetLocation(attribute, method), method.ToDisplayString(), $"[{name}] must name a tag");
                return null;
            }

            foreach (var type in types)
            {
                if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct } tag || !StarEcsSymbols.IsTag(tag))
                {
                    Report(Diagnostics.InvalidTagFilter, GetLocation(attribute, method), method.ToDisplayString(), $"'{type?.ToDisplayString() ?? "<null>"}' is not a tag");
                    return null;
                }

                if (!seen.Add(tag))
                {
                    Report(Diagnostics.RepeatedAttributeType, GetLocation(attribute, method), method.ToDisplayString(), tag.ToDisplayString(), "[IfTag] and [IfNotTag]");
                    return null;
                }

                var location = GetLocation(attribute, method);
                if (!ProveMembership(tag, archetypes, location, isTag: true,
                    archetype => Diagnostic.Create(Diagnostics.TagMembership, location, tag.ToDisplayString(), archetype.ToDisplayString())))
                    return null;

                (name == "IfTag" ? ifTags : ifNotTags).Add(tag);
            }
        }

        return new(ifTags.ToArray(), ifNotTags.ToArray());
    }

    /// <summary>Whether every named archetype provably has the component or tag. The generator reads without a membership index and accepts every member.</summary>
    private bool ProveMembership(INamedTypeSymbol member, INamedTypeSymbol[] archetypes, Location location, bool isTag, Func<INamedTypeSymbol, Diagnostic> createUnproven)
    {
        if (memberships is null) return true;
        foreach (var archetype in archetypes)
        {
            if (memberships.GetViolation(archetype, member, isTag, location, () => createUnproven(archetype)) is not { } violation) continue;
            report?.Invoke(violation);
            return false;
        }

        return true;
    }

    /// <summary>The named archetypes, none for an argument-free query. A repeated, null or invalid archetype is a diagnostic.</summary>
    private INamedTypeSymbol[]? ReadQueryArchetypes(IMethodSymbol method, AttributeData attribute, string queryAttributeName)
    {
        var targets = StarEcsSymbols.GetTypeArguments(attribute);
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var archetypes = new List<INamedTypeSymbol>(targets.Length);
        foreach (var target in targets)
        {
            if (target is not null && !seen.Add(target))
            {
                Report(Diagnostics.RepeatedAttributeType, GetLocation(attribute, method), method.ToDisplayString(), target.ToDisplayString(), $"[{queryAttributeName}]");
                return null;
            }

            if (GetArchetypeViolation(target) is { } violation)
            {
                Report(Diagnostics.InvalidQueryTarget, GetLocation(attribute, method), method.ToDisplayString(), target?.ToDisplayString() ?? "<null>", violation);
                return null;
            }

            archetypes.Add((INamedTypeSymbol)target!);
        }

        return archetypes.ToArray();
    }

    /// <summary>The components the query's <c>[Without]</c> attributes exclude, which only an argument-free query may have.</summary>
    private INamedTypeSymbol[]? ReadWithout(IMethodSymbol method, bool argumentFree, string queryAttributeName)
    {
        var attributes = method.GetAttributes().Where(static attribute => StarEcsSymbols.IsStarEcsAttribute(attribute, "WithoutAttribute")).ToArray();
        if (attributes.Length == 0) return Array.Empty<INamedTypeSymbol>();

        if (!argumentFree)
        {
            Report(Diagnostics.InvalidWithout, GetLocation(attributes[0], method), method.ToDisplayString(), $"[Without] is allowed only on an argument-free [{queryAttributeName}]");
            return null;
        }

        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var without = new List<INamedTypeSymbol>();
        foreach (var attribute in attributes)
        {
            var types = StarEcsSymbols.GetTypeArguments(attribute);
            if (types.Length == 0)
            {
                Report(Diagnostics.InvalidWithout, GetLocation(attribute, method), method.ToDisplayString(), "a [Without] must name a component");
                return null;
            }

            foreach (var type in types)
            {
                if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct, IsRefLikeType: false } component || StarEcsSymbols.IsInGenericType(component) ||
                    !StarEcsSymbols.IsComponent(component))
                {
                    Report(Diagnostics.InvalidWithout, GetLocation(attribute, method), method.ToDisplayString(), $"'{type?.ToDisplayString() ?? "<null>"}' is not an eligible component type");
                    return null;
                }

                if (!seen.Add(component))
                {
                    Report(Diagnostics.RepeatedAttributeType, GetLocation(attribute, method), method.ToDisplayString(), component.ToDisplayString(), "[Without]");
                    return null;
                }

                without.Add(component);
            }
        }

        return without.ToArray();
    }

    private void ReportInvalidQuery(IMethodSymbol method, Location location, string violation) => Report(Diagnostics.InvalidQuery, location, method.ToDisplayString(), violation);

    /// <summary>Reports the parameter's violation and returns null, the result of reading an invalid parameter.</summary>
    private QueryParameterDeclaration? Reject(QueryContext query, IParameterSymbol parameter, string violation)
    {
        report?.Invoke(CreateInvalidQueryParameter(query.Method, parameter, violation));
        return null;
    }

    private static Diagnostic CreateInvalidQueryParameter(IMethodSymbol method, IParameterSymbol parameter, string violation) =>
        Diagnostic.Create(Diagnostics.InvalidQueryParameter, GetLocation(parameter), method.ToDisplayString(), parameter.Name, violation);

    private void Report(DiagnosticDescriptor descriptor, Location location, params object?[] arguments) => report?.Invoke(Diagnostic.Create(descriptor, location, arguments));

    private static string? GetQueryDeclarationViolation(IMethodSymbol method)
    {
        if (method.MethodKind != MethodKind.Ordinary || method.IsAbstract || method.IsExtern || method.IsVirtual || method.IsOverride ||
            method.ExplicitInterfaceImplementations.Length != 0)
            return "it must be a concrete ordinary method";
        if (method.IsAsync) return "it must not be async";
        // An iterator fails here too: a void method cannot be one.
        if (!method.ReturnsVoid) return "it must return void";
        if (method.Arity > 1 || method.Arity == 1 && !IsWorldConstrained(method.TypeParameters[0]))
            return "it may declare only one world type parameter, constrained exactly to struct, IWorld";
        if (method.ContainingType is null || method.ContainingType.TypeKind is not (TypeKind.Class or TypeKind.Struct) || StarEcsSymbols.IsInGenericType(method.ContainingType))
            return "it must be declared in a non-generic containing type";
        if (!method.IsStatic && method.ContainingType.TypeKind != TypeKind.Class)
            return "an instance callback must be declared in a class so the exact target can be retained";
        if (StarEcsSymbols.FindNonPartial(method.ContainingType) is { } nonPartial)
            return $"containing type '{nonPartial.ToDisplayString()}' must be declared partial";
        if (method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>().Count(static member => member.GetAttributes().Any(StarEcsSymbols.IsAnyQueryAttribute)) > 1)
            return "it must not share its name with another query callback in this type";
        return null;
    }

    /// <summary>Why the callback's handle or batch may not name the world, or null. A callback generic over its world runs in the one each call names.</summary>
    private static string? GetWorldViolation(IMethodSymbol method, ITypeSymbol world) =>
        method.Arity == 0 || SymbolEqualityComparer.Default.Equals(world, method.TypeParameters[0]) ? null
            : $"it names world '{world.ToDisplayString()}', but the callback is generic over its world; drop the type parameter '{method.TypeParameters[0].Name}' or name it here";

    private static bool IsWorldConstrained(ITypeParameterSymbol parameter) => parameter.HasValueTypeConstraint && !parameter.HasUnmanagedTypeConstraint &&
        !parameter.HasConstructorConstraint && !parameter.HasNotNullConstraint && !parameter.HasReferenceTypeConstraint && !parameter.AllowsRefLikeType &&
        parameter.ConstraintTypes.Length == 1 && parameter.ConstraintTypes[0] is INamedTypeSymbol constraint && StarEcsSymbols.IsWorldInterface(constraint);

    private static bool ContainsTypeParameter(ITypeSymbol type, ITypeParameterSymbol parameter)
    {
        if (SymbolEqualityComparer.Default.Equals(type, parameter)) return true;
        if (type is IArrayTypeSymbol array) return ContainsTypeParameter(array.ElementType, parameter);
        return type is INamedTypeSymbol named && named.TypeArguments.Any(argument => ContainsTypeParameter(argument, parameter));
    }

    /// <summary>Why a query cannot target the type, or null for a valid archetype.</summary>
    private static string? GetArchetypeViolation(ITypeSymbol? target)
    {
        if (target is null) return "it must not be null";
        if (target is not INamedTypeSymbol { TypeKind: TypeKind.Struct } archetype) return "it must be a struct";
        if (!StarEcsSymbols.IsArchetype(archetype)) return "it must implement IArchetype";
        if (StarEcsSymbols.IsInGenericType(archetype)) return "it and its containing types must be non-generic";
        if (archetype.IsRefLikeType) return "it must not be a ref struct";
        if (!IsAccessibleFromModule(archetype)) return "it and its containing types must be accessible from generated code";
        return null;
    }

    private static bool IsAccessibleFromModule(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
            if (current.IsFileLocal || current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                return false;
        return true;
    }

    private static Location GetLocation(ISymbol symbol) => symbol.Locations.FirstOrDefault(static location => location.IsInSource) ?? Location.None;

    private static Location GetLocation(AttributeData attribute, ISymbol fallback) => attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? GetLocation(fallback);
}
