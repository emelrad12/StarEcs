using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace StarEcs.Generators;

/// <summary>Recognizes StarEcs types and attributes, for the query reader, the membership index and the analyzer.</summary>
internal static class StarEcsSymbols
{
    internal static bool IsStarEcsAttribute(AttributeData attribute, string metadataName) =>
        attribute.AttributeClass is { } attributeClass && attributeClass.MetadataName == metadataName && IsInStarEcsNamespace(attributeClass);

    internal static bool IsQueryAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "QueryAttribute");

    internal static bool IsVectorizedQueryAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "VectorizedQueryAttribute");

    /// <summary>Whether the attribute declares a query: <c>[Query]</c> or <c>[VectorizedQuery]</c>.</summary>
    internal static bool IsAnyQueryAttribute(AttributeData attribute) => IsQueryAttribute(attribute) || IsVectorizedQueryAttribute(attribute);

    internal static bool IsPartOfAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "PartOfAttribute");

    /// <summary>Whether the attribute is <c>[UpdatesIn]</c>, which marks a manager's update method.</summary>
    internal static bool IsUpdatesInAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "UpdatesInAttribute");

    /// <summary>Whether the attribute is <c>[RequiresManager]</c>, which names the managers another one gets while it is constructed.</summary>
    internal static bool IsRequiresManagerAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "RequiresManagerAttribute");

    /// <summary>Whether the attribute makes a class a stage: <c>[IsStage]</c>, or a relation to another stage.</summary>
    internal static bool IsStageAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "IsStageAttribute") ||
        IsStarEcsAttribute(attribute, "IsStageThatUpdatesBeforeAttribute") || IsStarEcsAttribute(attribute, "IsStageThatUpdatesInAttribute") ||
        IsStarEcsAttribute(attribute, "IsStageThatUpdatesAfterAttribute");

    /// <summary>Whether the attribute is <c>[IfTag]</c> or <c>[IfNotTag]</c>, a query's tag filter.</summary>
    internal static bool IsTagFilterAttribute(AttributeData attribute) => IsStarEcsAttribute(attribute, "IfTagAttribute") || IsStarEcsAttribute(attribute, "IfNotTagAttribute");

    /// <summary>Whether the type is marked <c>[Tag]</c>. A tag is never a component.</summary>
    internal static bool IsTag(ITypeSymbol type) => type.GetAttributes().Any(static attribute => IsStarEcsAttribute(attribute, "TagAttribute"));

    /// <summary>Whether the type is marked <c>[Component]</c>, the one component role marker.</summary>
    internal static bool IsComponent(ITypeSymbol type) => type.GetAttributes().Any(static attribute => IsStarEcsAttribute(attribute, "ComponentAttribute"));

    /// <summary>Whether the type is marked <c>[ComponentGroup]</c>.</summary>
    internal static bool IsComponentGroup(ITypeSymbol type) => type.GetAttributes().Any(static attribute => IsStarEcsAttribute(attribute, "ComponentGroupAttribute"));

    /// <summary>
    /// Whether the attribute declares a role or a membership, so that the type it marks belongs to the schema. An archetype is marked by its interface.
    /// </summary>
    internal static bool IsSchemaAttribute(AttributeData attribute) => attribute.AttributeClass is
        { Name: "ComponentAttribute" or "ComponentGroupAttribute" or "TagAttribute" or "WithComponentAttribute" or "WithGroupAttribute" or "WithTagAttribute" or "PartOfAttribute" } declared &&
        IsInStarEcsNamespace(declared);

    /// <summary>
    /// Whether the type is a columnar component: marked <c>[Component(Layout = ComponentLayout.Columns)]</c>. The enum's
    /// <c>Columns</c> member is 1.
    /// </summary>
    internal static bool IsColumnar(ITypeSymbol type) => type.GetAttributes().Any(static attribute => IsStarEcsAttribute(attribute, "ComponentAttribute") &&
        attribute.NamedArguments.Any(static argument => argument.Key == "Layout" && argument.Value.Value is 1));

    /// <summary>
    /// The columnar component and view name when the type is one of a columnar component's generated views: <c>Ref</c>, <c>ReadOnlyRef</c>, <c>Columns</c> or
    /// <c>ReadOnlyColumns</c>. The generator reads queries without its own output, so there the view is an error type nested in the component; the analyzer
    /// sees the generated ref struct.
    /// </summary>
    internal static (INamedTypeSymbol Component, string Name)? GetColumnarView(ITypeSymbol type) =>
        type is INamedTypeSymbol { Name: "Ref" or "ReadOnlyRef" or "Columns" or "ReadOnlyColumns", Arity: 0, ContainingType: { } component } view &&
        (view.TypeKind == TypeKind.Error || view.IsRefLikeType) && IsColumnar(component)
            ? (component, view.Name)
            : null;

    /// <summary>Whether every declaration of the type is marked <c>partial</c>.</summary>
    internal static bool IsPartial(INamedTypeSymbol type) => type.DeclaringSyntaxReferences.All(static syntaxReference =>
        syntaxReference.GetSyntax() is TypeDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword));

    /// <summary>The first of the type and its containing types, innermost first, that is not declared partial, or null when all are.</summary>
    internal static INamedTypeSymbol? FindNonPartial(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
            if (!IsPartial(current)) return current;
        return null;
    }

    /// <summary>The partial declaration lines of <paramref name="type"/> and its containing types, outermost first.</summary>
    internal static EquatableArray<string> GetContainingTypeDeclarations(INamedTypeSymbol type)
    {
        var types = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType) types.Insert(0, current);
        return new(types.Select(QueryModel.GetDeclaration).ToArray());
    }

    /// <summary>The types named by a StarEcs attribute's <c>params Type[]</c> argument. A null list reads as one null entry.</summary>
    internal static ImmutableArray<ITypeSymbol?> GetTypeArguments(AttributeData attribute)
    {
        if (attribute.ConstructorArguments.Length == 0) return ImmutableArray<ITypeSymbol?>.Empty;
        var argument = attribute.ConstructorArguments[0];
        if (argument.Kind != TypedConstantKind.Array || argument.IsNull)
            return ImmutableArray.Create(argument.IsNull ? null : argument.Value as ITypeSymbol);
        return argument.Values.Select(static value => value.Value as ITypeSymbol).ToImmutableArray();
    }

    internal static bool IsArchetype(INamedTypeSymbol type) => type.AllInterfaces.Any(IsArchetypeInterface);

    internal static bool IsWorld(INamedTypeSymbol type) => type.AllInterfaces.Any(IsWorldInterface);

    internal static bool IsWorldInterface(INamedTypeSymbol type) => IsStarEcsType(type, "IWorld", 0);

    internal static bool IsTypedEntity(ITypeSymbol type) => IsStarEcsType(type, "Entity", 2);

    /// <summary>
    /// Whether the type reaches one entity of a known archetype with unchecked access the analyzer proves: the typed handle, a spawn reservation, a buffered
    /// spawn or an archetype validator's read-only view. The archetype is the second type argument of each.
    /// </summary>
    internal static bool IsTypedAccess(ITypeSymbol type) => IsStarEcsType(type, "Entity", 2) || IsStarEcsType(type, "SpawnReservation", 2) ||
        IsStarEcsType(type, "BufferedSpawn", 2) || IsStarEcsType(type, "ReadOnlyEntity", 2);

    /// <summary>Whether the type is an open spawn, direct or buffered, which its <c>Commit</c> completes.</summary>
    internal static bool IsSpawn(ITypeSymbol type) => IsStarEcsType(type, "SpawnReservation", 2) || IsStarEcsType(type, "BufferedSpawn", 2);

    /// <summary>
    /// Whether the type has members that access an entity's components and tags: a handle, the interface that handles share, an open spawn or a validator's
    /// read-only view.
    /// </summary>
    internal static bool IsEntityAccess(ITypeSymbol type) => IsEntityHandle(type) || IsTypedAccess(type) || IsStarEcsType(type, "ReadOnlyEntity", 1);

    /// <summary>Whether the type is the <c>JobHandle</c> of a scheduled job.</summary>
    internal static bool IsJobHandle(ITypeSymbol type) => type is INamedTypeSymbol { Name: "JobHandle", Arity: 0, ContainingType: null } && IsInSchedulingNamespace(type);

    /// <summary>Whether the type belongs to the job scheduler, which knows nothing of worlds and queries.</summary>
    internal static bool IsInSchedulingNamespace(ISymbol symbol) => symbol.ContainingNamespace.ToDisplayString() == "StarEcs.Scheduling";

    internal static bool IsWorldEntity(ITypeSymbol type) => IsStarEcsType(type, "Entity", 1);

    /// <summary>Whether the type is one of the entity handles, the <c>IEntity</c> interface they share, or a spawn reservation, all of which have <c>Get</c>.</summary>
    internal static bool IsEntityHandle(ITypeSymbol type) => type is INamedTypeSymbol { Arity: <= 2 } handle &&
        (IsStarEcsType(handle, "Entity", handle.Arity) || IsStarEcsType(handle, "IEntity", 0) || IsStarEcsType(handle, "SpawnReservation", 2));

    /// <summary>Whether the type is <c>QueryBatch</c>, <c>QueryBatch&lt;TWorld&gt;</c> or <c>QueryBatch&lt;TWorld, TArchetype&gt;</c>.</summary>
    internal static bool IsQueryBatch(ITypeSymbol type) => type is INamedTypeSymbol { Arity: <= 2 } batch && IsStarEcsType(batch, "QueryBatch", batch.Arity);

    /// <summary>Whether the type is <c>System.Span&lt;T&gt;</c> or <c>System.ReadOnlySpan&lt;T&gt;</c>, a vectorized query's component.</summary>
    internal static bool IsSpan(ITypeSymbol type) => type is INamedTypeSymbol { Name: "Span" or "ReadOnlySpan", Arity: 1, ContainingType: null } span &&
        span.ContainingNamespace.ToDisplayString() == "System";

    internal static bool IsReadOnlySpan(ITypeSymbol type) => IsSpan(type) && type.Name == "ReadOnlySpan";

    internal static bool IsInGenericType(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
            if (current.Arity != 0) return true;
        return false;
    }

    /// <summary>The type's namespace, then its containing types and itself joined by <c>+</c>, as metadata names: <c>Game.Outer+Inner</c>.</summary>
    internal static string GetFullMetadataName(INamedTypeSymbol type)
    {
        var name = type.MetadataName;
        for (var containingType = type.ContainingType; containingType is not null; containingType = containingType.ContainingType)
            name = containingType.MetadataName + "+" + name;
        return type.ContainingNamespace.IsGlobalNamespace ? name : type.ContainingNamespace.ToDisplayString() + "." + name;
    }

    internal static string GetNamespaceName(INamedTypeSymbol type) => type.ContainingNamespace.IsGlobalNamespace ? string.Empty : type.ContainingNamespace.ToDisplayString();

    private static bool IsArchetypeInterface(INamedTypeSymbol type) => IsStarEcsType(type, "IArchetype", 0);

    /// <summary>Whether the type is the top-level StarEcs type with this name and arity.</summary>
    internal static bool IsStarEcsType(ITypeSymbol type, string name, int arity) =>
        type is INamedTypeSymbol { ContainingType: null } named && named.Name == name && named.Arity == arity && IsInStarEcsNamespace(named);

    private static bool IsInStarEcsNamespace(ISymbol symbol) => symbol.ContainingNamespace.ToDisplayString() == "StarEcs";
}
