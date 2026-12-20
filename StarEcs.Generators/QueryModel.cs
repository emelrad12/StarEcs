using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

/// <summary>
/// Everything the generator emits for one query, as value-equal data, so that an unchanged query compares equal on the next run and its file is not
/// regenerated (I3). Type names are fully qualified with <c>global::</c>.
/// </summary>
/// <param name="TypeName">The declaring type's full metadata name, <c>Game.Outer+Inner</c>, which groups queries into files and names them (I4).</param>
/// <param name="Namespace">The declaring type's namespace, empty for the global namespace.</param>
/// <param name="TypeDeclarations">The partial declaration of each containing type and then the declaring type, outermost first.</param>
/// <param name="TargetType">The declaring type, for static calls and the retained instance target.</param>
/// <param name="DisplayName">The declaring type and method, as runtime query errors name the query.</param>
/// <param name="Signature">The method's display signature, which orders the queries of one file.</param>
/// <param name="Weight">The <c>JobWeightHint</c> member the schedule call passes, from the attribute's <c>Weight</c>, or Huge (runtime weight hints spec C6, D3).</param>
/// <param name="VectorSize">The entities one callback call receives, from <c>[VectorizedQuery(VectorSize = …)]</c>, or 0 for a per-entity <c>[Query]</c> (D8).</param>
internal sealed record QueryModel(
    string TypeName,
    string Namespace,
    EquatableArray<string> TypeDeclarations,
    string TargetType,
    string DisplayName,
    string Signature,
    string MethodName,
    bool IsStatic,
    bool HasWorldParameter,
    EquatableArray<string> Archetypes,
    EquatableArray<string> Without,
    EquatableArray<string> IfTags,
    EquatableArray<string> IfNotTags,
    EquatableArray<QueryParameterModel> Parameters,
    string Weight,
    int VectorSize)
{
    /// <summary>A query over exactly one archetype keeps the direct single-archetype job and typed entity.</summary>
    internal bool HasSingleArchetype => Archetypes.Length == 1;

    /// <summary>Whether the query filters entities by tag. A query without filters emits no tag code (entity tags spec P10).</summary>
    internal bool HasTagFilters => IfTags.Length != 0 || IfNotTags.Length != 0;

    /// <summary>Whether the callback receives pieces of <see cref="VectorSize"/> entities instead of one entity per call (batched queries spec D3).</summary>
    internal bool IsVectorized => VectorSize != 0;

    /// <summary>The slots one scheduled index covers: one for a per-entity query, whose ranges may be cut at any entity; a vector for a vectorized one (C7).</summary>
    internal int SlotsPerIndex => IsVectorized ? VectorSize : 1;

    /// <summary>The parameters that bind components, by reference, as spans or as columnar views, in declaration order; their types are the components.</summary>
    internal QueryParameterModel[] Components => Parameters.Where(static parameter => parameter.Kind is QueryParameterKind.Read or QueryParameterKind.Write or
        QueryParameterKind.ReadSpan or QueryParameterKind.WriteSpan || parameter.IsColumnar).ToArray();

    /// <summary>Whether the generated visitor reads generations: for the entity parameter, or for a batch that hands out entity handles (D10, D14).</summary>
    internal bool ReadsGenerations => Parameters.Any(static parameter => parameter.Kind is QueryParameterKind.Entity or QueryParameterKind.WorldBatch or QueryParameterKind.TypedBatch);

    /// <summary>The model of a query whose shape is valid, or null. Membership is not proven here: the analyzer reports it (I2).</summary>
    internal static QueryModel? Create(IMethodSymbol method)
    {
        var declaration = new QueryReader(report: null, memberships: null).Read(method);
        if (declaration is null)
        {
            return null;
        }

        var type = method.ContainingType;
        var types = new List<INamedTypeSymbol>();
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            types.Insert(0, current);
        }

        return new(
            StarEcsSymbols.GetFullMetadataName(type),
            StarEcsSymbols.GetNamespaceName(type),
            new(types.Select(GetDeclaration).ToArray()),
            FullyQualified(type),
            type.ToDisplayString() + "." + method.Name,
            method.ToDisplayString(),
            method.Name,
            method.IsStatic,
            method.Arity == 1,
            new(declaration.Archetypes.Select(FullyQualified).ToArray()),
            new(declaration.Without.Select(FullyQualified).ToArray()),
            new(declaration.IfTags.Select(FullyQualified).ToArray()),
            new(declaration.IfNotTags.Select(FullyQualified).ToArray()),
            new(declaration.Parameters.Select(static parameter => new QueryParameterModel(parameter.Kind, FullyQualified(parameter.Component ?? parameter.Parameter.Type),
                parameter.Parameter.Name)).ToArray()),
            GetWeight(method.GetAttributes().First(StarEcsSymbols.IsAnyQueryAttribute)),
            declaration.VectorSize);
    }

    /// <summary>The weight hint from the attribute's <c>Weight</c> property as a member access, or a cast for a value the enum does not name.</summary>
    private static string GetWeight(AttributeData attribute)
    {
        const string hint = "global::StarEcs.Scheduling.JobWeightHint";
        foreach (var argument in attribute.NamedArguments)
        {
            if (argument.Key != "Weight" || argument.Value.Value is not { } value)
            {
                continue;
            }

            var member = argument.Value.Type?.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(field => field.HasConstantValue && Equals(field.ConstantValue, value));
            return member is null ? "(" + hint + ")(" + value + ")" : hint + "." + member.Name;
        }

        return hint + ".Huge";
    }

    private static string FullyQualified(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    /// <summary>The type's partial declaration line, as generated code reopens it: <c>public static partial class Outer</c>.</summary>
    internal static string GetDeclaration(INamedTypeSymbol type)
    {
        var declaration = new StringBuilder();
        var accessibility = GetAccessibility(type.DeclaredAccessibility);
        if (accessibility.Length != 0)
        {
            declaration.Append(accessibility).Append(' ');
        }

        if (type.TypeKind == TypeKind.Struct)
        {
            if (type.IsReadOnly)
            {
                declaration.Append("readonly ");
            }

            if (type.IsRefLikeType)
            {
                declaration.Append("ref ");
            }
        }
        else if (type.TypeKind == TypeKind.Class)
        {
            if (type.IsStatic)
            {
                declaration.Append("static ");
            }
            else
            {
                if (type.IsAbstract)
                {
                    declaration.Append("abstract ");
                }

                if (type.IsSealed)
                {
                    declaration.Append("sealed ");
                }
            }
        }

        declaration.Append("partial ");
        if (type.IsRecord)
        {
            declaration.Append(type.TypeKind == TypeKind.Struct ? "record struct " : "record class ");
        }
        else
        {
            declaration.Append(type.TypeKind == TypeKind.Struct ? "struct " : type.TypeKind == TypeKind.Interface ? "interface " : "class ");
        }

        declaration.Append(EcsGenerator.EscapeIdentifier(type.Name));
        return declaration.ToString();
    }

    private static string GetAccessibility(Accessibility accessibility)
    {
        switch (accessibility)
        {
            case Accessibility.Public:
                return "public";
            case Accessibility.Internal:
                return "internal";
            case Accessibility.Private:
                return "private";
            case Accessibility.Protected:
                return "protected";
            case Accessibility.ProtectedAndInternal:
                return "private protected";
            case Accessibility.ProtectedOrInternal:
                return "protected internal";
            default:
                return string.Empty;
        }
    }
}

internal sealed record QueryParameterModel(QueryParameterKind Kind, string Type, string Name)
{
    /// <summary>Whether the parameter is a columnar component's view, whose component is reached through its columns (columnar components spec C5).</summary>
    internal bool IsColumnar => Kind is QueryParameterKind.RefView or QueryParameterKind.ReadOnlyRefView or QueryParameterKind.ColumnsView or QueryParameterKind.ReadOnlyColumnsView;
}

/// <summary>One generated file: the queries of one declaring type (I4).</summary>
internal sealed record QueryFileModel(string HintName, string Namespace, EquatableArray<string> TypeDeclarations, EquatableArray<QueryModel> Queries)
{
    private const string HintNameSuffix = ".Queries.g.cs";

    /// <summary>
    /// Groups the queries by declaring type, in ordinal order of the types' full names. Roslyn compares hint names case-insensitively, so a type whose name
    /// collides with an earlier one except for case gets <c>_2</c>, <c>_3</c>, … (A2).
    /// </summary>
    internal static ImmutableArray<QueryFileModel> Group(ImmutableArray<QueryModel> queries)
    {
        var files = ImmutableArray.CreateBuilder<QueryFileModel>();
        var hintNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in queries.Distinct().GroupBy(static query => query.TypeName, StringComparer.Ordinal).OrderBy(static type => type.Key, StringComparer.Ordinal))
        {
            var name = type.Key;
            for (var suffix = 2; !hintNames.Add(name); suffix++)
            {
                name = type.Key + "_" + suffix;
            }

            var first = type.First();
            files.Add(new(name + HintNameSuffix, first.Namespace, first.TypeDeclarations, new(type.OrderBy(static query => query.Signature, StringComparer.Ordinal).ToArray())));
        }

        return files.ToImmutable();
    }
}
