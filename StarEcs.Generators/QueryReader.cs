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
}

/// <summary>A query read from its method, still as symbols. <see cref="QueryReader"/> creates one only for a query whose shape is valid.</summary>
internal sealed class QueryDeclaration(IMethodSymbol method, INamedTypeSymbol[] archetypes, INamedTypeSymbol[] without, TagFilters tagFilters, QueryParameterDeclaration[] parameters)
{
    internal IMethodSymbol Method { get; } = method;

    /// <summary>The named archetypes: none for an argument-free query, which matches at runtime.</summary>
    internal INamedTypeSymbol[] Archetypes { get; } = archetypes;

    internal INamedTypeSymbol[] Without { get; } = without;

    /// <summary>The tags each visited entity must have set, from <c>[IfTag]</c>.</summary>
    internal INamedTypeSymbol[] IfTags { get; } = tagFilters.IfTags;

    /// <summary>The tags each visited entity must have clear, from <c>[IfNotTag]</c>.</summary>
    internal INamedTypeSymbol[] IfNotTags { get; } = tagFilters.IfNotTags;

    internal QueryParameterDeclaration[] Parameters { get; } = parameters;
}

/// <summary>A query's <c>[IfTag]</c> and <c>[IfNotTag]</c> tags, each list in declaration order.</summary>
internal sealed class TagFilters(INamedTypeSymbol[] ifTags, INamedTypeSymbol[] ifNotTags)
{
    internal INamedTypeSymbol[] IfTags { get; } = ifTags;

    internal INamedTypeSymbol[] IfNotTags { get; } = ifNotTags;
}

internal sealed class QueryParameterDeclaration(IParameterSymbol parameter, QueryParameterKind kind)
{
    internal IParameterSymbol Parameter { get; } = parameter;

    internal QueryParameterKind Kind { get; } = kind;
}

/// <summary>
/// Reads a <c>[Query]</c> method for both the generator and the analyzer (I2). The analyzer passes a report callback and a membership index, and every
/// violation is reported. The generator passes neither: it only needs to know whether the query's shape is valid, so it never proves membership.
/// </summary>
internal sealed class QueryReader(Action<Diagnostic>? report, MembershipIndex? memberships)
{
    /// <summary>
    /// Reads a query. With no archetype named it matches archetypes at runtime by its components and <c>[Without]</c> exclusions; with one or more named, every
    /// named archetype must provably have every queried component (D17). The optional entity is a typed entity for one archetype and an Entity<TWorld> otherwise.
    /// </summary>
    internal QueryDeclaration? Read(IMethodSymbol method)
    {
        var attribute = method.GetAttributes().First(StarEcsSymbols.IsQueryAttribute);
        var declarationViolation = GetQueryDeclarationViolation(method);
        if (declarationViolation is not null)
        {
            Report(Diagnostics.InvalidQuery, GetLocation(method), method.ToDisplayString(), declarationViolation);
            return null;
        }

        var archetypes = ReadQueryArchetypes(method, attribute);
        if (archetypes is null)
        {
            return null;
        }

        var without = ReadWithout(method, argumentFree: archetypes.Length == 0);
        if (without is null)
        {
            return null;
        }

        var tagFilters = ReadTagFilters(method, archetypes);
        if (tagFilters is null)
        {
            return null;
        }

        var parameters = new List<QueryParameterDeclaration>(method.Parameters.Length);
        var components = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var hasEntity = false;
        var isValid = true;
        foreach (var parameter in method.Parameters)
        {
            if (StarEcsSymbols.IsTypedEntity(parameter.Type) || StarEcsSymbols.IsWorldEntity(parameter.Type))
            {
                var entity = (INamedTypeSymbol)parameter.Type;
                var validEntity = !hasEntity && parameter.RefKind == RefKind.None && method.Arity == 1 &&
                    SymbolEqualityComparer.Default.Equals(entity.TypeArguments[0], method.TypeParameters[0]) &&
                    (archetypes.Length == 1
                        ? StarEcsSymbols.IsTypedEntity(entity) && SymbolEqualityComparer.Default.Equals(entity.TypeArguments[1], archetypes[0])
                        : StarEcsSymbols.IsWorldEntity(entity));
                if (!validEntity)
                {
                    ReportInvalidQueryParameter(method, parameter, archetypes.Length == 1
                        ? "the optional entity must be a by-value Entity<TWorld, TArchetype> for this query"
                        : "the optional entity must be a by-value Entity<TWorld> for a query that does not name exactly one archetype");
                    isValid = false;
                    continue;
                }

                hasEntity = true;
                parameters.Add(new(parameter, QueryParameterKind.Entity));
                continue;
            }

            if (parameter.RefKind is RefKind.In or RefKind.Ref)
            {
                if (parameter.Type is not INamedTypeSymbol { TypeKind: TypeKind.Struct } component)
                {
                    ReportInvalidQueryParameter(method, parameter, $"component '{parameter.Type.ToDisplayString()}' must be a struct");
                    isValid = false;
                    continue;
                }

                if (!ProveQueryComponent(method, parameter, component, archetypes))
                {
                    isValid = false;
                    continue;
                }

                if (!components.Add(component))
                {
                    Report(Diagnostics.DuplicateQueryComponent, GetLocation(parameter), method.ToDisplayString(), component.ToDisplayString());
                    isValid = false;
                    continue;
                }

                if (without.Contains(component, SymbolEqualityComparer.Default))
                {
                    Report(Diagnostics.InvalidWithout, GetLocation(parameter), method.ToDisplayString(), $"'{component.ToDisplayString()}' is also a queried component");
                    isValid = false;
                    continue;
                }

                parameters.Add(new(parameter, parameter.RefKind == RefKind.In ? QueryParameterKind.Read : QueryParameterKind.Write));
                continue;
            }

            if (parameter.RefKind != RefKind.None)
            {
                ReportInvalidQueryParameter(method, parameter, "only by-value uniform, in component, and ref component parameters are supported");
                isValid = false;
                continue;
            }

            if (parameter.Type.IsRefLikeType || parameter.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer ||
                method.Arity == 1 && ContainsTypeParameter(parameter.Type, method.TypeParameters[0]))
            {
                ReportInvalidQueryParameter(method, parameter, "uniform arguments must be storable independently of the query world");
                isValid = false;
                continue;
            }

            parameters.Add(new(parameter, QueryParameterKind.Uniform));
        }

        if (isValid && archetypes.Length == 0 && components.Count == 0)
        {
            Report(Diagnostics.InvalidQuery, GetLocation(method), method.ToDisplayString(), "an argument-free query needs at least one in or ref component");
            return null;
        }

        return isValid ? new(method, archetypes, without, tagFilters, parameters.ToArray()) : null;
    }

    /// <summary>
    /// The query's <c>[IfTag]</c> and <c>[IfNotTag]</c> tags (entity tags spec P9). Each must be a <c>[Tag]</c> type named once across both lists, and every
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
                    Report(Diagnostics.RepeatedAttributeType, GetLocation(attribute, method), method.ToDisplayString(), tag.ToDisplayString(), "IfTag] and [IfNotTag");
                    return null;
                }

                if (!ProveFilterTag(attribute, method, tag, archetypes))
                {
                    return null;
                }

                (name == "IfTag" ? ifTags : ifNotTags).Add(tag);
            }
        }

        return new(ifTags.ToArray(), ifNotTags.ToArray());
    }

    /// <summary>Whether every named archetype provably declares the filter's tag. The generator reads without a membership index and accepts every tag.</summary>
    private bool ProveFilterTag(AttributeData attribute, IMethodSymbol method, INamedTypeSymbol tag, INamedTypeSymbol[] archetypes)
    {
        if (memberships is null)
        {
            return true;
        }

        foreach (var archetype in archetypes)
        {
            var proof = memberships.ProveTag(archetype, tag, out var cycle);
            if (proof == MembershipProof.GroupCycle)
            {
                Report(Diagnostics.GroupCycle, GetLocation(attribute, method), tag.ToDisplayString(), archetype.ToDisplayString(), cycle);
                return false;
            }

            if (proof == MembershipProof.NotProven)
            {
                Report(Diagnostics.TagMembership, GetLocation(attribute, method), tag.ToDisplayString(), archetype.ToDisplayString());
                return false;
            }
        }

        return true;
    }

    /// <summary>The named archetypes, none for an argument-free query. A repeated, null or invalid archetype is a diagnostic.</summary>
    private INamedTypeSymbol[]? ReadQueryArchetypes(IMethodSymbol method, AttributeData attribute)
    {
        var targets = StarEcsSymbols.GetTypeArguments(attribute);
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var archetypes = new List<INamedTypeSymbol>(targets.Length);
        foreach (var target in targets)
        {
            if (target is not null && !seen.Add(target))
            {
                Report(Diagnostics.RepeatedAttributeType, GetLocation(attribute, method), method.ToDisplayString(), target.ToDisplayString(), "Query");
                return null;
            }

            if (target is not INamedTypeSymbol archetype || !StarEcsSymbols.IsArchetype(archetype) || GetArchetypeViolation(archetype) is not null)
            {
                Report(Diagnostics.InvalidQueryTarget, GetLocation(attribute, method), method.ToDisplayString(), target?.ToDisplayString() ?? "<null>");
                return null;
            }

            archetypes.Add(archetype);
        }

        return archetypes.ToArray();
    }

    /// <summary>The components the query's <c>[Without]</c> attributes exclude, which only an argument-free query may have.</summary>
    private INamedTypeSymbol[]? ReadWithout(IMethodSymbol method, bool argumentFree)
    {
        var attributes = method.GetAttributes().Where(static attribute => StarEcsSymbols.IsStarEcsAttribute(attribute, "WithoutAttribute")).ToArray();
        if (attributes.Length == 0)
        {
            return Array.Empty<INamedTypeSymbol>();
        }

        if (!argumentFree)
        {
            Report(Diagnostics.InvalidWithout, GetLocation(attributes[0], method), method.ToDisplayString(), "[Without] is allowed only on an argument-free [Query]");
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
                if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct, IsRefLikeType: false } component || StarEcsSymbols.IsInGenericType(component))
                {
                    Report(Diagnostics.InvalidWithout, GetLocation(attribute, method), method.ToDisplayString(), $"'{type?.ToDisplayString() ?? "<null>"}' is not an eligible component type");
                    return null;
                }

                if (!seen.Add(component))
                {
                    Report(Diagnostics.RepeatedAttributeType, GetLocation(attribute, method), method.ToDisplayString(), component.ToDisplayString(), "Without");
                    return null;
                }

                without.Add(component);
            }
        }

        return without.ToArray();
    }

    /// <summary>
    /// Whether every named archetype provably has the component. An argument-free query matches at runtime, so it needs no proof, and the generator, which
    /// reads without a membership index, accepts every component.
    /// </summary>
    private bool ProveQueryComponent(IMethodSymbol method, IParameterSymbol parameter, INamedTypeSymbol component, INamedTypeSymbol[] archetypes)
    {
        if (memberships is null)
        {
            return true;
        }

        foreach (var archetype in archetypes)
        {
            var proof = memberships.Prove(archetype, component, out var cycle);
            if (proof == MembershipProof.GroupCycle)
            {
                Report(Diagnostics.GroupCycle, GetLocation(parameter), component.ToDisplayString(), archetype.ToDisplayString(), cycle);
                return false;
            }

            if (proof == MembershipProof.NotProven)
            {
                ReportInvalidQueryParameter(method, parameter, $"component '{component.ToDisplayString()}' does not belong to archetype '{archetype.ToDisplayString()}'");
                return false;
            }
        }

        return true;
    }

    private void ReportInvalidQueryParameter(IMethodSymbol method, IParameterSymbol parameter, string violation) =>
        Report(Diagnostics.InvalidQueryParameter, GetLocation(parameter), method.ToDisplayString(), parameter.Name, violation);

    private void Report(DiagnosticDescriptor descriptor, Location location, params object?[] arguments) => report?.Invoke(Diagnostic.Create(descriptor, location, arguments));

    private static string? GetQueryDeclarationViolation(IMethodSymbol method)
    {
        if (method.MethodKind != MethodKind.Ordinary || method.IsAbstract || method.IsExtern || method.IsVirtual || method.IsOverride ||
            method.ExplicitInterfaceImplementations.Length != 0)
        {
            return "it must be a concrete ordinary method";
        }

        if (method.IsAsync)
        {
            return "it must not be async";
        }

        if (ContainsYield(method))
        {
            return "it must not be an iterator";
        }

        if (!method.ReturnsVoid)
        {
            return "it must return void";
        }

        if (method.Arity > 1 || method.Arity == 1 && !IsWorldConstrained(method.TypeParameters[0]))
        {
            return "it may declare only one world type parameter, constrained exactly to struct, IWorld";
        }

        if (method.ContainingType is null || method.ContainingType.TypeKind is not (TypeKind.Class or TypeKind.Struct) || StarEcsSymbols.IsInGenericType(method.ContainingType))
        {
            return "it must be declared in a non-generic containing type";
        }

        if (!method.IsStatic && method.ContainingType.TypeKind != TypeKind.Class)
        {
            return "an instance callback must be declared in a class so the exact target can be retained";
        }

        for (var containingType = method.ContainingType; containingType is not null; containingType = containingType.ContainingType)
        {
            if (!IsPartial(containingType))
            {
                return $"containing type '{containingType.ToDisplayString()}' must be declared partial";
            }
        }

        if (method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>().Count(static member => member.GetAttributes().Any(StarEcsSymbols.IsQueryAttribute)) > 1)
        {
            return "it must not share its name with another query callback in this type";
        }

        return null;
    }

    private static bool IsWorldConstrained(ITypeParameterSymbol parameter) => parameter.HasValueTypeConstraint && !parameter.HasUnmanagedTypeConstraint &&
        !parameter.HasConstructorConstraint && !parameter.HasNotNullConstraint && !parameter.HasReferenceTypeConstraint && !parameter.AllowsRefLikeType &&
        parameter.ConstraintTypes.Length == 1 && parameter.ConstraintTypes[0] is INamedTypeSymbol constraint && StarEcsSymbols.IsWorldInterface(constraint);

    private static bool ContainsYield(IMethodSymbol method) => method.DeclaringSyntaxReferences.Any(static reference =>
        reference.GetSyntax() is MethodDeclarationSyntax declaration && declaration.DescendantNodes(static node => node is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax)
            .OfType<YieldStatementSyntax>().Any());

    private static bool ContainsTypeParameter(ITypeSymbol type, ITypeParameterSymbol parameter)
    {
        if (SymbolEqualityComparer.Default.Equals(type, parameter))
        {
            return true;
        }

        if (type is IArrayTypeSymbol array)
        {
            return ContainsTypeParameter(array.ElementType, parameter);
        }

        return type is INamedTypeSymbol named && named.TypeArguments.Any(argument => ContainsTypeParameter(argument, parameter));
    }

    private static string? GetArchetypeViolation(INamedTypeSymbol archetype)
    {
        if (archetype.TypeKind != TypeKind.Struct)
        {
            return "it must be a struct";
        }

        if (StarEcsSymbols.IsInGenericType(archetype))
        {
            return "it and its containing types must be non-generic";
        }

        if (archetype.IsRefLikeType)
        {
            return "it must not be a ref struct";
        }

        if (!IsAccessibleFromModule(archetype))
        {
            return "it and its containing types must be accessible from generated code";
        }

        return null;
    }

    private static bool IsAccessibleFromModule(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal || current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPartial(INamedTypeSymbol type) => type.DeclaringSyntaxReferences.All(static syntaxReference =>
        syntaxReference.GetSyntax() is TypeDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword));

    private static Location GetLocation(ISymbol symbol) => symbol.Locations.FirstOrDefault(static location => location.IsInSource) ?? Location.None;

    private static Location GetLocation(AttributeData attribute, ISymbol fallback) => attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? GetLocation(fallback);
}
