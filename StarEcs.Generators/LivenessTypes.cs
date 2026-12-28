using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

/// <summary>
/// What types tell about where handles come from. A library method or collection knows nothing of handles, but its type parameters show which of its values are
/// passed on: what <c>List&lt;T&gt;</c> gives as a <c>T</c> was put into it as one.
/// </summary>
internal static class LivenessTypes
{
    /// <summary>Whether the type is a handle or written with one, as a list of handles is.</summary>
    internal static bool MentionsHandle(ITypeSymbol? type) => type switch
    {
        IArrayTypeSymbol array => MentionsHandle(array.ElementType),
        INamedTypeSymbol named => LivenessPromises.IsHandle(named) || named.TypeArguments.Any(MentionsHandle),
        _ => LivenessPromises.IsHandle(type),
    };

    /// <summary>Whether a value of the type can lead to a handle: it is one, a collection or tuple of them, or a struct or record with one inside.</summary>
    internal static bool HoldsHandles(ITypeSymbol? type) => HoldsHandles(type, []);

    private static bool HoldsHandles(ITypeSymbol? type, HashSet<ITypeSymbol> seen) => type switch
    {
        null => false,
        _ when LivenessPromises.IsHandle(type) => true,
        IArrayTypeSymbol array => HoldsHandles(array.ElementType, seen),
        INamedTypeSymbol { SpecialType: not SpecialType.None } => false,
        INamedTypeSymbol named when seen.Contains(named) => false,
        INamedTypeSymbol named => HoldsHandlesInside(named, seen),
        _ => false,
    };

    private static bool HoldsHandlesInside(INamedTypeSymbol type, HashSet<ITypeSymbol> seen)
    {
        seen = new(seen, SymbolEqualityComparer.Default) { type };
        return type.TypeArguments.Any(argument => HoldsHandles(argument, seen)) || type is { IsValueType: true } or { IsRecord: true } or { IsAnonymousType: true } &&
            type.GetMembers().Any(member => member is IFieldSymbol { IsStatic: false } field && HoldsHandles(field.Type, seen) ||
                member is IPropertySymbol { IsStatic: false, IsIndexer: false } property && HoldsHandles(property.Type, seen));
    }

    internal static bool MentionsTypeParameter(ITypeSymbol? type) => GetTypeParameters(type).Any();

    internal static bool SharesTypeParameter(ITypeSymbol left, ITypeSymbol right) => GetTypeParameters(left).Intersect(GetTypeParameters(right), SymbolEqualityComparer.Default).Any();

    /// <summary>Whether the type is written with a type parameter of the type that declares the member, rather than of the method alone.</summary>
    internal static bool SharesContainingTypeParameter(ITypeSymbol type) => GetTypeParameters(type).Any(static parameter => parameter.TypeParameterKind == TypeParameterKind.Type);

    private static IEnumerable<ITypeParameterSymbol> GetTypeParameters(ITypeSymbol? type) => type switch
    {
        ITypeParameterSymbol parameter => [parameter],
        IArrayTypeSymbol array => GetTypeParameters(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.SelectMany(GetTypeParameters).Concat(GetTypeParameters(named.ContainingType)),
        _ => [],
    };
}
