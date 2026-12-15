using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

/// <summary>Recognizes StarEcs types and attributes, for the query reader, the membership index and the analyzer.</summary>
internal static class StarEcsSymbols
{
    internal static bool IsStarEcsAttribute(AttributeData attribute, string metadataName) =>
        attribute.AttributeClass is { } attributeClass && attributeClass.MetadataName == metadataName && IsInStarEcsNamespace(attributeClass);

    internal static bool IsQueryAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "QueryAttribute");

    internal static bool IsVectorizedQueryAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "VectorizedQueryAttribute");

    /// <summary>Whether the attribute declares a query: <c>[Query]</c> or <c>[VectorizedQuery]</c> (runtime weight hints spec D8).</summary>
    internal static bool IsAnyQueryAttribute(AttributeData attribute) => IsQueryAttribute(attribute) || IsVectorizedQueryAttribute(attribute);

    internal static bool IsPartOfAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "PartOfAttribute");

    /// <summary>Whether the attribute is <c>[IfTag]</c> or <c>[IfNotTag]</c>, a query's tag filter.</summary>
    internal static bool IsTagFilterAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "IfTagAttribute") || IsStarEcsAttribute(attribute, "IfNotTagAttribute");

    /// <summary>Whether the type is marked <c>[Tag]</c>. A tag is never a component, even when it carries <c>[PartOf]</c>.</summary>
    internal static bool IsTag(ITypeSymbol type) => type.GetAttributes().Any(static attribute => IsStarEcsAttribute(attribute, "TagAttribute"));

    /// <summary>The types named by a StarEcs attribute's <c>params Type[]</c> argument. A null list reads as one null entry.</summary>
    internal static ImmutableArray<ITypeSymbol?> GetTypeArguments(AttributeData attribute)
    {
        if (attribute.ConstructorArguments.Length == 0)
        {
            return ImmutableArray<ITypeSymbol?>.Empty;
        }

        var argument = attribute.ConstructorArguments[0];
        if (argument.Kind != TypedConstantKind.Array || argument.IsNull)
        {
            return ImmutableArray.Create(argument.IsNull ? null : argument.Value as ITypeSymbol);
        }

        return argument.Values.Select(static value => value.Value as ITypeSymbol).ToImmutableArray();
    }

    internal static bool IsArchetype(INamedTypeSymbol type) => type.AllInterfaces.Any(IsArchetypeInterface);

    internal static bool IsWorldInterface(INamedTypeSymbol type) => IsStarEcsType(type, "IWorld", 0);

    internal static bool IsTypedEntity(ITypeSymbol type) => IsStarEcsType(type, "Entity", 2);

    internal static bool IsWorldEntity(ITypeSymbol type) => IsStarEcsType(type, "Entity", 1);

    /// <summary>Whether the type is <c>QueryBatch</c>, <c>QueryBatch&lt;TWorld&gt;</c> or <c>QueryBatch&lt;TWorld, TArchetype&gt;</c> (batched queries spec D14).</summary>
    internal static bool IsQueryBatch(ITypeSymbol type) => type is INamedTypeSymbol { Arity: <= 2 } batch && IsStarEcsType(batch, "QueryBatch", batch.Arity);

    /// <summary>Whether the type is <c>System.Span&lt;T&gt;</c> or <c>System.ReadOnlySpan&lt;T&gt;</c>, a vectorized query's component (batched queries spec C1).</summary>
    internal static bool IsSpan(ITypeSymbol type) => type is INamedTypeSymbol { Name: "Span" or "ReadOnlySpan", Arity: 1, ContainingType: null } span &&
        span.ContainingNamespace.ToDisplayString() == "System";

    internal static bool IsReadOnlySpan(ITypeSymbol type) => IsSpan(type) && type.Name == "ReadOnlySpan";

    internal static bool IsInGenericType(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.Arity != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The type's namespace, then its containing types and itself joined by <c>+</c>, as metadata names: <c>Game.Outer+Inner</c>.</summary>
    internal static string GetFullMetadataName(INamedTypeSymbol type)
    {
        var name = type.MetadataName;
        for (var containingType = type.ContainingType; containingType is not null; containingType = containingType.ContainingType)
        {
            name = containingType.MetadataName + "+" + name;
        }

        return type.ContainingNamespace.IsGlobalNamespace ? name : type.ContainingNamespace.ToDisplayString() + "." + name;
    }

    internal static string GetNamespaceName(INamedTypeSymbol type) => type.ContainingNamespace.IsGlobalNamespace ? string.Empty : type.ContainingNamespace.ToDisplayString();

    private static bool IsArchetypeInterface(INamedTypeSymbol type) => IsStarEcsType(type, "IArchetype", 0);

    /// <summary>Whether the type is the top-level StarEcs type with this name and arity.</summary>
    private static bool IsStarEcsType(ITypeSymbol type, string name, int arity) =>
        type is INamedTypeSymbol { ContainingType: null } named && named.Name == name && named.Arity == arity && IsInStarEcsNamespace(named);

    private static bool IsInStarEcsNamespace(ISymbol symbol) => symbol.ContainingNamespace.ToDisplayString() == "StarEcs";
}
