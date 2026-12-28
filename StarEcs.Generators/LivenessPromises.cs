using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace StarEcs.Generators;

/// <summary>
/// What declarations promise about the handles they name. A handle parameter and a returned handle are alive unless they say otherwise. Fields, properties and
/// whatever holds several handles promise nothing unless they say so, because entities are destroyed while they keep their handles.
/// </summary>
internal static class LivenessPromises
{
    /// <summary>Whether the type is a handle, a nullable one, or a type parameter that only a handle can be.</summary>
    internal static bool IsHandle(ITypeSymbol? type) => type switch
    {
        ITypeParameterSymbol parameter => parameter.ConstraintTypes.Any(IsHandle),
        INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable => IsHandle(nullable.TypeArguments[0]),
        INamedTypeSymbol named => StarEcsSymbols.IsStarEcsType(named, "Entity", named.Arity) || StarEcsSymbols.IsStarEcsType(named, "IEntity", named.Arity),
        _ => false,
    };

    /// <summary>What the attributes of a field, a property or a parameter state, or null without any.</summary>
    internal static Liveness? FindStated(ISymbol symbol) => symbol switch
    {
        IPropertySymbol property => ReadAttributes(property.GetAttributes()) ?? (FindRecordParameter(property) is { } parameter ? ReadAttributes(parameter.GetAttributes()) : null),
        IParameterSymbol parameter => ReadAttributes(parameter.GetAttributes()) ?? (FindRecordProperty(parameter) is { } property ? ReadAttributes(property.GetAttributes()) : null) ??
            FindBaseParameters(parameter).Select(static inherited => ReadAttributes(inherited.GetAttributes())).FirstOrDefault(static stated => stated is not null),
        _ => ReadAttributes(symbol.GetAttributes()),
    };

    /// <summary>What an argument has to be for the parameter, which is also what the method can count on, or null where the parameter promises nothing.</summary>
    internal static Liveness? FindRequired(IParameterSymbol parameter)
    {
        parameter = parameter.OriginalDefinition;
        if (FindStated(parameter) is { } stated) return stated;
        // A setter's value and a record's parameter are only as good as the property they fill.
        if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.PropertySet, AssociatedSymbol: IPropertySymbol property } setter &&
            parameter.Ordinal == setter.Parameters.Length - 1)
            return FindStated(property);
        return IsHandle(parameter.Type) && parameter.RefKind != RefKind.Ref && FindRecordProperty(parameter) is null ? Liveness.Alive : null;
    }

    /// <summary>What the return attributes of the method, or of one that it implements or overrides, state, or null without any.</summary>
    internal static Liveness? FindStatedReturn(IMethodSymbol method)
    {
        method = method.OriginalDefinition;
        return ReadAttributes(method.GetReturnTypeAttributes()) ??
            FindBaseMethods(method).Select(static inherited => ReadAttributes(inherited.GetReturnTypeAttributes())).FirstOrDefault(static stated => stated is not null);
    }

    /// <summary>Whether the method hands back one handle that it has to keep alive, because nothing states otherwise. A reference is to storage, which promises nothing.</summary>
    internal static bool PromisesReturn(IMethodSymbol method) => IsHandle(method.OriginalDefinition.ReturnType) && method is { RefKind: RefKind.None, MethodKind: not MethodKind.PropertyGet } &&
        FindStatedReturn(method) is null;

    /// <summary>The methods of base types and interfaces that the method overrides or implements.</summary>
    internal static IEnumerable<IMethodSymbol> FindBaseMethods(IMethodSymbol method)
    {
        for (var overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod) yield return overridden.OriginalDefinition;
        if (method is not { MethodKind: MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation, ContainingType: { } type }) yield break;
        foreach (var implemented in type.AllInterfaces.SelectMany(static candidate => candidate.GetMembers().OfType<IMethodSymbol>())
            .Where(candidate => (candidate.Name == method.Name || !method.ExplicitInterfaceImplementations.IsEmpty) &&
                SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(candidate), method)))
            yield return implemented.OriginalDefinition;
    }

    private static IEnumerable<IParameterSymbol> FindBaseParameters(IParameterSymbol parameter) => parameter.ContainingSymbol is IMethodSymbol method
        ? FindBaseMethods(method).Where(inherited => inherited.Parameters.Length > parameter.Ordinal).Select(inherited => inherited.Parameters[parameter.Ordinal])
        : [];

    private static Liveness? ReadAttributes(IEnumerable<AttributeData> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (StarEcsSymbols.IsStarEcsAttribute(attribute, "MaybeDeadAttribute")) return Liveness.Unknown;
            if (StarEcsSymbols.IsStarEcsAttribute(attribute, "AliveAttribute"))
                return attribute.NamedArguments.Any(static argument => argument is { Key: "OrNone", Value.Value: true }) ? Liveness.AliveOrNone : Liveness.Alive;
        }

        return null;
    }

    /// <summary>The property that a record makes of its constructor's parameter.</summary>
    private static IPropertySymbol? FindRecordProperty(IParameterSymbol parameter) =>
        parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor, ContainingType: { IsRecord: true } record }
            ? record.GetMembers(parameter.Name).OfType<IPropertySymbol>().FirstOrDefault()
            : null;

    private static IParameterSymbol? FindRecordParameter(IPropertySymbol property) => property.ContainingType is { IsRecord: true } record &&
        property.DeclaringSyntaxReferences.Any(static declared => declared.GetSyntax() is ParameterSyntax)
            ? record.InstanceConstructors.SelectMany(static constructor => constructor.Parameters).FirstOrDefault(parameter => parameter.Name == property.Name)
            : null;
}
