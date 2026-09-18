using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace StarEcs.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class EcsGenerator : IIncrementalGenerator
{
    private const string ArchetypeAttributeName = "StarEcs.ArchetypeAttribute";
    private const string ComponentAttributeName = "StarEcs.ComponentOfAttribute`1";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var archetypes = context.SyntaxProvider.ForAttributeWithMetadataName(ArchetypeAttributeName, static (node, _) => node is TypeDeclarationSyntax,
            static (attributeContext, _) => (INamedTypeSymbol)attributeContext.TargetSymbol).Collect();

        var components = context.SyntaxProvider.ForAttributeWithMetadataName(ComponentAttributeName, static (node, _) => node is TypeDeclarationSyntax,
            static (attributeContext, _) => (INamedTypeSymbol)attributeContext.TargetSymbol).Collect();

        var invalidComponentAccesses = context.SyntaxProvider.CreateSyntaxProvider(static (node, _) => IsGetInvocation(node),
            static (syntaxContext, _) => AnalyzeGetInvocation(syntaxContext)).Where(static diagnostic => diagnostic is not null);

        context.RegisterSourceOutput(archetypes.Combine(components), static (productionContext, candidates) => Generate(productionContext, candidates.Left, candidates.Right));
        context.RegisterSourceOutput(invalidComponentAccesses, static (productionContext, diagnostic) => productionContext.ReportDiagnostic(diagnostic!));
    }

    private static bool IsGetInvocation(SyntaxNode node) => node is InvocationExpressionSyntax
    {
        Expression: MemberAccessExpressionSyntax
        {
            Name: GenericNameSyntax
            {
                Identifier.ValueText: "Get",
                TypeArgumentList.Arguments.Count: 1,
            },
        },
    };

    private static Diagnostic? AnalyzeGetInvocation(GeneratorSyntaxContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        var memberAccess = (MemberAccessExpressionSyntax)invocation.Expression;
        var entityType = context.SemanticModel.GetTypeInfo(memberAccess.Expression).Type as INamedTypeSymbol;
        if (entityType is null || entityType.ContainingNamespace.ToDisplayString() != "StarEcs" || entityType.Name != "Entity" || entityType.Arity is < 1 or > 2)
        {
            return null;
        }

        var archetype = entityType.TypeArguments[entityType.Arity - 1];
        var componentSyntax = ((GenericNameSyntax)memberAccess.Name).TypeArgumentList.Arguments[0];
        var component = context.SemanticModel.GetTypeInfo(componentSyntax).Type;
        if (component is INamedTypeSymbol namedComponent && HasMembership(namedComponent, archetype))
        {
            return null;
        }

        return Diagnostic.Create(Diagnostics.ComponentMembership, componentSyntax.GetLocation(), component?.ToDisplayString() ?? componentSyntax.ToString(), archetype.ToDisplayString());
    }

    private static bool HasMembership(INamedTypeSymbol component, ITypeSymbol archetype) => component.GetAttributes().Any(attribute =>
        IsComponentAttribute(attribute) && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass!.TypeArguments[0], archetype));

    private static void Generate(SourceProductionContext context, ImmutableArray<INamedTypeSymbol> archetypeCandidates, ImmutableArray<INamedTypeSymbol> componentCandidates)
    {
        var validArchetypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var archetype in Distinct(archetypeCandidates))
        {
            var violation = GetArchetypeViolation(archetype);
            if (violation is null)
            {
                validArchetypes.Add(archetype);
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidArchetype, GetLocation(archetype), archetype.ToDisplayString(), violation));
        }

        var componentsByArchetype = new Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>>(SymbolEqualityComparer.Default);
        foreach (var archetype in validArchetypes)
        {
            componentsByArchetype.Add(archetype, new List<INamedTypeSymbol>());
        }

        foreach (var component in Distinct(componentCandidates))
        {
            var violation = GetComponentViolation(component);
            if (violation is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidComponent, GetLocation(component), component.ToDisplayString(), violation));
                continue;
            }

            var seenTargets = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var attribute in component.GetAttributes().Where(IsComponentAttribute))
            {
                var target = attribute.AttributeClass!.TypeArguments[0] as INamedTypeSymbol;
                if (target is null || !seenTargets.Add(target))
                {
                    var descriptor = target is null ? Diagnostics.InvalidArchetypeTarget : Diagnostics.DuplicateMembership;
                    context.ReportDiagnostic(Diagnostic.Create(descriptor, GetLocation(attribute, component), component.ToDisplayString(), target?.ToDisplayString() ?? "<unknown>"));
                    continue;
                }

                if (!validArchetypes.Contains(target))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidArchetypeTarget, GetLocation(attribute, component), component.ToDisplayString(), target.ToDisplayString()));
                    continue;
                }

                componentsByArchetype[target].Add(component);
            }
        }

        var orderedArchetypes = validArchetypes.OrderBy(GetMetadataName, StringComparer.Ordinal).ToArray();
        context.AddSource("StarEcs.Schema.g.cs", SourceText.From(EmitSchema(orderedArchetypes, componentsByArchetype), Encoding.UTF8));
    }

    private static IEnumerable<INamedTypeSymbol> Distinct(ImmutableArray<INamedTypeSymbol> candidates)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var candidate in candidates)
        {
            if (seen.Add(candidate))
            {
                yield return candidate;
            }
        }
    }

    private static string? GetArchetypeViolation(INamedTypeSymbol archetype)
    {
        if (archetype.TypeKind != TypeKind.Struct)
        {
            return "it must be a struct";
        }

        if (IsInGenericType(archetype))
        {
            return "it and its containing types must be non-generic";
        }

        if (archetype.IsRefLikeType)
        {
            return "it must not be a ref struct";
        }

        if (!IsPartial(archetype))
        {
            return "it must be declared partial";
        }

        for (var containingType = archetype.ContainingType; containingType is not null; containingType = containingType.ContainingType)
        {
            if (!IsPartial(containingType))
            {
                return $"containing type '{containingType.ToDisplayString()}' must be declared partial";
            }
        }

        return null;
    }

    private static string? GetComponentViolation(INamedTypeSymbol component)
    {
        if (component.TypeKind != TypeKind.Struct)
        {
            return "it must be a struct";
        }

        if (IsInGenericType(component))
        {
            return "it and its containing types must be non-generic";
        }

        return component.IsRefLikeType ? "it must not be a ref struct" : null;
    }

    private static bool IsInGenericType(INamedTypeSymbol type)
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

    private static bool IsPartial(INamedTypeSymbol type) => type.DeclaringSyntaxReferences.All(static syntaxReference =>
        syntaxReference.GetSyntax() is TypeDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword));

    private static bool IsComponentAttribute(AttributeData attribute) => attribute.AttributeClass is { MetadataName: "ComponentOfAttribute`1" } attributeClass &&
        attributeClass.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static Location GetLocation(INamedTypeSymbol symbol) => symbol.Locations.FirstOrDefault(static location => location.IsInSource) ?? Location.None;

    private static Location GetLocation(AttributeData attribute, INamedTypeSymbol fallback) => attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? GetLocation(fallback);

    private static string GetMetadataName(INamedTypeSymbol type)
    {
        if (type.ContainingType is not null)
        {
            return GetMetadataName(type.ContainingType) + "+" + type.MetadataName;
        }

        var namespaceName = type.ContainingNamespace.ToDisplayString();
        return string.IsNullOrEmpty(namespaceName) ? type.MetadataName : namespaceName + "." + type.MetadataName;
    }

    private static string EmitSchema(IReadOnlyList<INamedTypeSymbol> archetypes, IReadOnlyDictionary<INamedTypeSymbol, List<INamedTypeSymbol>> componentsByArchetype)
    {
        var source = new StringBuilder("#nullable enable\n\n");
        for (var index = 0; index < archetypes.Count; index++)
        {
            var archetype = archetypes[index];
            EmitArchetype(source, archetype, index, componentsByArchetype[archetype].OrderBy(GetMetadataName, StringComparer.Ordinal).ToArray());
        }

        source.AppendLine("namespace StarEcs.Generated")
            .AppendLine("{")
            .AppendLine("    internal sealed class __StarEcsSchemaModule : global::StarEcs.SchemaModule")
            .AppendLine("    {")
            .AppendLine("        internal static readonly __StarEcsSchemaModule Instance = new();")
            .AppendLine()
            .AppendLine("        private __StarEcsSchemaModule() { }")
            .AppendLine()
            .Append("        public override int ArchetypeCount => ")
            .Append(archetypes.Count)
            .AppendLine(";")
            .AppendLine("    }")
            .AppendLine("}");
        return source.ToString();
    }

    private static void EmitArchetype(StringBuilder source, INamedTypeSymbol archetype, int localId, IReadOnlyList<INamedTypeSymbol> components)
    {
        var namespaceName = archetype.ContainingNamespace.ToDisplayString();
        var indent = 0;
        if (!string.IsNullOrEmpty(namespaceName))
        {
            source.Append("namespace ").Append(namespaceName).AppendLine();
            AppendLine(source, indent, "{");
            indent++;
        }

        var containingTypes = GetContainingTypes(archetype);
        foreach (var containingType in containingTypes)
        {
            AppendLine(source, indent, GetDeclaration(containingType));
            AppendLine(source, indent, "{");
            indent++;
        }

        var qualifiedArchetype = archetype.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        source.Append(' ', indent * 4).Append(GetDeclaration(archetype)).Append(" : global::StarEcs.IArchetypeSchema<").Append(qualifiedArchetype).Append('>');
        foreach (var component in components)
        {
            source.Append(", global::StarEcs.IArchetypeComponent<").Append(component.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append('>');
        }

        source.AppendLine();
        AppendLine(source, indent, "{");
        indent++;

        AppendLine(source, indent, "private const int __StarEcsLocalId = " + localId + ";");
        AppendLine(source, indent, "private const int __StarEcsComponentCount = " + components.Count + ";");
        source.AppendLine();
        AppendLine(source, indent, "static int global::StarEcs.IArchetypeSchema<" + qualifiedArchetype + ">.LocalId => __StarEcsLocalId;");
        AppendLine(source, indent, "static int global::StarEcs.IArchetypeSchema<" + qualifiedArchetype + ">.ComponentCount => __StarEcsComponentCount;");
        AppendLine(source, indent,
            "static global::StarEcs.SchemaModule global::StarEcs.IArchetypeSchema<" + qualifiedArchetype + ">.Module => global::StarEcs.Generated.__StarEcsSchemaModule.Instance;");
        source.AppendLine();
        EmitStorageMethods(source, indent, qualifiedArchetype, components);

        indent--;
        AppendLine(source, indent, "}");
        for (var index = containingTypes.Count - 1; index >= 0; index--)
        {
            indent--;
            AppendLine(source, indent, "}");
        }

        if (!string.IsNullOrEmpty(namespaceName))
        {
            AppendLine(source, 0, "}");
        }

        source.AppendLine();
    }

    private static void EmitStorageMethods(StringBuilder source, int indent, string qualifiedArchetype, IReadOnlyList<INamedTypeSymbol> components)
    {
        AppendLine(source, indent,
            "static void global::StarEcs.IArchetypeSchema<" + qualifiedArchetype + ">.EnsureCapacity<TWorld>(int requiredCapacity)");
        AppendLine(source, indent, "{");
        indent++;
        AppendLine(source, indent,
            "var capacity = global::StarEcs.GeneratedStorage.GetGrowthCapacity<TWorld, " + qualifiedArchetype + ">(requiredCapacity);");
        AppendLine(source, indent, "if (capacity == 0)");
        AppendLine(source, indent, "{");
        AppendLine(source, indent + 1, "return;");
        AppendLine(source, indent, "}");
        source.AppendLine();
        AppendLine(source, indent,
            "var generations = global::StarEcs.GeneratedStorage.CopyGenerations<TWorld, " + qualifiedArchetype + ">(capacity);");
        for (var index = 0; index < components.Count; index++)
        {
            AppendLine(source, indent, "var component" + index + " = global::StarEcs.GeneratedStorage.CopyComponents<TWorld, " + qualifiedArchetype + ", " +
                components[index].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">(capacity);");
        }

        source.AppendLine();
        AppendLine(source, indent,
            "global::StarEcs.GeneratedStorage.PublishGenerations<TWorld, " + qualifiedArchetype + ">(generations);");
        for (var index = 0; index < components.Count; index++)
        {
            AppendLine(source, indent, "global::StarEcs.GeneratedStorage.PublishComponents<TWorld, " + qualifiedArchetype + ", " +
                components[index].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">(component" + index + ");");
        }

        indent--;
        AppendLine(source, indent, "}");
        source.AppendLine();

        AppendLine(source, indent, "static void global::StarEcs.IArchetypeSchema<" + qualifiedArchetype + ">.ResetSlot<TWorld>(int slot)");
        AppendLine(source, indent, "{");
        foreach (var component in components)
        {
            AppendLine(source, indent + 1, "global::StarEcs.GeneratedStorage.ResetComponent<TWorld, " + qualifiedArchetype + ", " +
                component.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">(slot);");
        }

        AppendLine(source, indent, "}");
        source.AppendLine();

        AppendLine(source, indent, "static void global::StarEcs.IArchetypeSchema<" + qualifiedArchetype + ">.Clear<TWorld>()");
        AppendLine(source, indent, "{");
        foreach (var component in components)
        {
            AppendLine(source, indent + 1, "global::StarEcs.GeneratedStorage.ClearComponent<TWorld, " + qualifiedArchetype + ", " +
                component.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ">();");
        }

        AppendLine(source, indent + 1, "global::StarEcs.GeneratedStorage.ClearArchetype<TWorld, " + qualifiedArchetype + ">();");
        AppendLine(source, indent, "}");
    }

    private static List<INamedTypeSymbol> GetContainingTypes(INamedTypeSymbol type)
    {
        var result = new List<INamedTypeSymbol>();
        for (var containingType = type.ContainingType; containingType is not null; containingType = containingType.ContainingType)
        {
            result.Add(containingType);
        }

        result.Reverse();
        return result;
    }

    private static string GetDeclaration(INamedTypeSymbol type)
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

        declaration.Append(EscapeIdentifier(type.Name));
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

    private static string EscapeIdentifier(string identifier) => SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(identifier) != SyntaxKind.None
        ? "@" + identifier
        : identifier;

    private static void AppendLine(StringBuilder source, int indent, string value) => source.Append(' ', indent * 4).AppendLine(value);
}
