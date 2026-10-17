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
public sealed partial class EcsGenerator : IIncrementalGenerator
{
    private const string QueryAttributeName = "StarEcs.QueryAttribute";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var queries = context.SyntaxProvider.ForAttributeWithMetadataName(QueryAttributeName, static (node, _) => node is MethodDeclarationSyntax,
            static (attributeContext, _) => (IMethodSymbol)attributeContext.TargetSymbol).Collect();

        var getAccesses = context.SyntaxProvider.CreateSyntaxProvider(static (node, _) => IsGetAccess(node), static (syntaxContext, _) => ReadGetAccess(syntaxContext))
            .Where(static access => access is not null).Collect();

        var memberships = context.CompilationProvider.Select(static (compilation, _) => new MembershipIndex(compilation));

        context.RegisterSourceOutput(queries.Combine(memberships), static (productionContext, input) => GenerateQueries(productionContext, input.Left, input.Right));
        context.RegisterSourceOutput(getAccesses.Combine(memberships), static (productionContext, input) => ReportGetAccesses(productionContext, input.Left, input.Right));
    }

    private static bool IsGetAccess(SyntaxNode node) => node is GenericNameSyntax
    {
        Identifier.ValueText: "Get",
        TypeArgumentList.Arguments.Count: 1,
    } && node.Parent is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax;

    /// <summary>A bare <c>Get&lt;TComponent&gt;()</c> on a StarEcs entity, whose membership <see cref="ReportGetAccesses"/> proves.</summary>
    private sealed class GetAccess(ITypeSymbol archetype, ITypeSymbol? component, string componentText, Location location)
    {
        internal ITypeSymbol Archetype { get; } = archetype;

        internal ITypeSymbol? Component { get; } = component;

        internal string ComponentText { get; } = componentText;

        internal Location Location { get; } = location;
    }

    private static void ReportGetAccesses(SourceProductionContext context, ImmutableArray<GetAccess?> accesses, MembershipIndex memberships)
    {
        foreach (var access in accesses)
        {
            if (access!.Component is INamedTypeSymbol component && access.Archetype is INamedTypeSymbol archetype)
            {
                var proof = memberships.Prove(archetype, component, out var cycle);
                if (proof == MembershipProof.Proven)
                {
                    continue;
                }

                if (proof == MembershipProof.GroupCycle)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.GroupCycle, access.Location, component.ToDisplayString(), archetype.ToDisplayString(), cycle));
                    continue;
                }
            }

            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ComponentMembership, access.Location, access.Component?.ToDisplayString() ?? access.ComponentText,
                access.Archetype.ToDisplayString()));
        }
    }

    private static GetAccess? ReadGetAccess(GeneratorSyntaxContext context)
    {
        var name = (GenericNameSyntax)context.Node;
        var receiver = name.Parent is MemberAccessExpressionSyntax memberAccess
            ? memberAccess.Expression
            : name.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression;
        if (receiver is null)
        {
            return null;
        }

        var entityType = context.SemanticModel.GetTypeInfo(receiver).Type as INamedTypeSymbol;
        if (name.Parent is MemberBindingExpressionSyntax && entityType?.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            entityType = entityType.TypeArguments[0] as INamedTypeSymbol;
        }

        if (entityType is null || entityType.ContainingNamespace.ToDisplayString() != "StarEcs" || entityType.Name != "Entity" || entityType.Arity is < 1 or > 2)
        {
            return null;
        }

        var componentSyntax = name.TypeArgumentList.Arguments[0];
        return new(entityType.TypeArguments[entityType.Arity - 1], context.SemanticModel.GetTypeInfo(componentSyntax).Type, componentSyntax.ToString(), componentSyntax.GetLocation());
    }

    /// <summary>The types named by a StarEcs attribute's <c>params Type[]</c> argument. A null list reads as one null entry.</summary>
    private static ImmutableArray<ITypeSymbol?> GetTypeArguments(AttributeData attribute)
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

    private static void GenerateQueries(SourceProductionContext context, ImmutableArray<IMethodSymbol> queryCandidates, MembershipIndex memberships)
    {
        var queries = new List<QueryModel>();
        foreach (var method in Distinct(queryCandidates).OrderBy(static method => method.ToDisplayString(), StringComparer.Ordinal))
        {
            var query = CreateQueryModel(context, method, memberships);
            if (query is not null)
            {
                queries.Add(query);
            }
        }

        if (queries.Count != 0)
        {
            context.AddSource("StarEcs.Queries.g.cs", SourceText.From(EmitQueries(queries), Encoding.UTF8));
        }
    }

    /// <summary>
    /// Reads a query. With no archetype named it matches archetypes at runtime by its components and <c>[Without]</c> exclusions; with one or more named, every
    /// named archetype must provably have every queried component (D17). The optional entity is a typed entity for one archetype and an AnyEntity otherwise.
    /// </summary>
    private static QueryModel? CreateQueryModel(SourceProductionContext context, IMethodSymbol method, MembershipIndex memberships)
    {
        var attribute = method.GetAttributes().First(IsQueryAttribute);
        var declarationViolation = GetQueryDeclarationViolation(method);
        if (declarationViolation is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidQuery, GetLocation(method), method.ToDisplayString(), declarationViolation));
            return null;
        }

        var archetypes = ReadQueryArchetypes(context, method, attribute);
        if (archetypes is null)
        {
            return null;
        }

        var without = ReadWithout(context, method, argumentFree: archetypes.Length == 0);
        if (without is null)
        {
            return null;
        }

        var parameters = new List<QueryParameterModel>(method.Parameters.Length);
        var components = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var hasEntity = false;
        var isValid = true;
        foreach (var parameter in method.Parameters)
        {
            if (IsEntity(parameter.Type) || IsAnyEntity(parameter.Type))
            {
                var entity = (INamedTypeSymbol)parameter.Type;
                var validEntity = !hasEntity && parameter.RefKind == RefKind.None && method.Arity == 1 &&
                    SymbolEqualityComparer.Default.Equals(entity.TypeArguments[0], method.TypeParameters[0]) &&
                    (archetypes.Length == 1
                        ? IsEntity(entity) && entity.Arity == 2 && SymbolEqualityComparer.Default.Equals(entity.TypeArguments[1], archetypes[0])
                        : IsAnyEntity(entity));
                if (!validEntity)
                {
                    ReportInvalidQueryParameter(context, method, parameter, archetypes.Length == 1
                        ? "the optional entity must be a by-value Entity<TWorld, TArchetype> for this query"
                        : "the optional entity must be a by-value AnyEntity<TWorld> for a query that does not name exactly one archetype");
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
                    ReportInvalidQueryParameter(context, method, parameter, $"component '{parameter.Type.ToDisplayString()}' must be a struct");
                    isValid = false;
                    continue;
                }

                if (!ProveQueryComponent(context, method, parameter, component, archetypes, memberships))
                {
                    isValid = false;
                    continue;
                }

                if (!components.Add(component))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.DuplicateQueryComponent, GetLocation(parameter), method.ToDisplayString(), component.ToDisplayString()));
                    isValid = false;
                    continue;
                }

                if (without.Contains(component, SymbolEqualityComparer.Default))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidWithout, GetLocation(parameter), method.ToDisplayString(),
                        $"'{component.ToDisplayString()}' is also a queried component"));
                    isValid = false;
                    continue;
                }

                parameters.Add(new(parameter, parameter.RefKind == RefKind.In ? QueryParameterKind.Read : QueryParameterKind.Write));
                continue;
            }

            if (parameter.RefKind != RefKind.None)
            {
                ReportInvalidQueryParameter(context, method, parameter, "only by-value uniform, in component, and ref component parameters are supported");
                isValid = false;
                continue;
            }

            if (parameter.Type.IsRefLikeType || parameter.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer ||
                method.Arity == 1 && ContainsTypeParameter(parameter.Type, method.TypeParameters[0]))
            {
                ReportInvalidQueryParameter(context, method, parameter, "uniform arguments must be storable independently of the query world");
                isValid = false;
                continue;
            }

            parameters.Add(new(parameter, QueryParameterKind.Uniform));
        }

        if (isValid && archetypes.Length == 0 && components.Count == 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidQuery, GetLocation(method), method.ToDisplayString(),
                "an argument-free query needs at least one in or ref component"));
            return null;
        }

        return isValid ? new(method, archetypes, without, parameters.ToArray()) : null;
    }

    /// <summary>The named archetypes, none for an argument-free query. A repeated, null or invalid archetype is a diagnostic.</summary>
    private static INamedTypeSymbol[]? ReadQueryArchetypes(SourceProductionContext context, IMethodSymbol method, AttributeData attribute)
    {
        var targets = GetTypeArguments(attribute);
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var archetypes = new List<INamedTypeSymbol>(targets.Length);
        foreach (var target in targets)
        {
            if (target is not null && !seen.Add(target))
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.RepeatedAttributeType, GetLocation(attribute, method), method.ToDisplayString(), target.ToDisplayString(), "Query"));
                return null;
            }

            if (target is not INamedTypeSymbol archetype || !IsArchetype(archetype) || GetArchetypeViolation(archetype) is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidQueryTarget, GetLocation(attribute, method), method.ToDisplayString(), target?.ToDisplayString() ?? "<null>"));
                return null;
            }

            archetypes.Add(archetype);
        }

        return archetypes.ToArray();
    }

    /// <summary>The components the query's <c>[Without]</c> attributes exclude, which only an argument-free query may have.</summary>
    private static INamedTypeSymbol[]? ReadWithout(SourceProductionContext context, IMethodSymbol method, bool argumentFree)
    {
        var attributes = method.GetAttributes().Where(static attribute => IsStarEcsAttribute(attribute, "WithoutAttribute")).ToArray();
        if (attributes.Length == 0)
        {
            return Array.Empty<INamedTypeSymbol>();
        }

        if (!argumentFree)
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidWithout, GetLocation(attributes[0], method), method.ToDisplayString(),
                "[Without] is allowed only on an argument-free [Query]"));
            return null;
        }

        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var without = new List<INamedTypeSymbol>();
        foreach (var attribute in attributes)
        {
            var types = GetTypeArguments(attribute);
            if (types.Length == 0)
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidWithout, GetLocation(attribute, method), method.ToDisplayString(), "a [Without] must name a component"));
                return null;
            }

            foreach (var type in types)
            {
                if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct, IsRefLikeType: false } component || IsInGenericType(component))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidWithout, GetLocation(attribute, method), method.ToDisplayString(),
                        $"'{type?.ToDisplayString() ?? "<null>"}' is not an eligible component type"));
                    return null;
                }

                if (!seen.Add(component))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.RepeatedAttributeType, GetLocation(attribute, method), method.ToDisplayString(), component.ToDisplayString(), "Without"));
                    return null;
                }

                without.Add(component);
            }
        }

        return without.ToArray();
    }

    /// <summary>Whether every named archetype provably has the component. An argument-free query matches at runtime, so it needs no proof.</summary>
    private static bool ProveQueryComponent(SourceProductionContext context, IMethodSymbol method, IParameterSymbol parameter, INamedTypeSymbol component,
        INamedTypeSymbol[] archetypes, MembershipIndex memberships)
    {
        foreach (var archetype in archetypes)
        {
            var proof = memberships.Prove(archetype, component, out var cycle);
            if (proof == MembershipProof.GroupCycle)
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.GroupCycle, GetLocation(parameter), component.ToDisplayString(), archetype.ToDisplayString(), cycle));
                return false;
            }

            if (proof == MembershipProof.NotProven)
            {
                ReportInvalidQueryParameter(context, method, parameter, $"component '{component.ToDisplayString()}' does not belong to archetype '{archetype.ToDisplayString()}'");
                return false;
            }
        }

        return true;
    }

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

        if (method.ContainingType is null || method.ContainingType.TypeKind is not (TypeKind.Class or TypeKind.Struct) || IsInGenericType(method.ContainingType))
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

        return null;
    }

    private static bool IsWorldConstrained(ITypeParameterSymbol parameter) => parameter.HasValueTypeConstraint && !parameter.HasUnmanagedTypeConstraint &&
        !parameter.HasConstructorConstraint && !parameter.HasNotNullConstraint && !parameter.HasReferenceTypeConstraint && !parameter.AllowsRefLikeType &&
        parameter.ConstraintTypes.Length == 1 && parameter.ConstraintTypes[0] is INamedTypeSymbol constraint && IsWorldInterface(constraint);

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

    private static bool IsArchetype(INamedTypeSymbol type) => type.AllInterfaces.Any(IsArchetypeInterface);

    private static bool IsArchetypeInterface(INamedTypeSymbol type) => type is { Name: "IArchetype", Arity: 0, ContainingType: null } &&
        type.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static bool IsWorldInterface(INamedTypeSymbol type) => type is { Name: "IWorld", Arity: 0, ContainingType: null } && type.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static bool IsEntity(ITypeSymbol type) => type is INamedTypeSymbol { Name: "Entity", Arity: 1 or 2 } entity && entity.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static bool IsAnyEntity(ITypeSymbol type) => type is INamedTypeSymbol { Name: "AnyEntity", Arity: 1 } entity && entity.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static bool IsQueryAttribute(AttributeData attribute) => attribute.AttributeClass is { MetadataName: "QueryAttribute" } attributeClass &&
        attributeClass.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static void ReportInvalidQueryParameter(SourceProductionContext context, IMethodSymbol method, IParameterSymbol parameter, string violation) =>
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidQueryParameter, GetLocation(parameter), method.ToDisplayString(), parameter.Name, violation));

    private static IEnumerable<IMethodSymbol> Distinct(ImmutableArray<IMethodSymbol> candidates)
    {
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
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

    private static bool IsComponentAttribute(AttributeData attribute) => attribute.AttributeClass is { MetadataName: "PartOfAttribute" } attributeClass &&
        attributeClass.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static Location GetLocation(ISymbol symbol) => symbol.Locations.FirstOrDefault(static location => location.IsInSource) ?? Location.None;

    private static Location GetLocation(AttributeData attribute, ISymbol fallback) => attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? GetLocation(fallback);

    private static string GetNamespaceName(INamedTypeSymbol type) => type.ContainingNamespace.IsGlobalNamespace ? string.Empty : type.ContainingNamespace.ToDisplayString();

    private static string EmitQueries(IReadOnlyList<QueryModel> queries)
    {
        var source = new StringBuilder("#nullable enable\n\n");
        for (var index = 0; index < queries.Count; index++)
        {
            EmitQuery(source, queries[index], index);
        }

        return source.ToString();
    }

    private static void EmitQuery(StringBuilder source, QueryModel query, int queryIndex)
    {
        var containingType = query.Method.ContainingType;
        var namespaceName = GetNamespaceName(containingType);
        var indent = 0;
        if (!string.IsNullOrEmpty(namespaceName))
        {
            source.Append("namespace ").Append(namespaceName).AppendLine();
            AppendLine(source, indent, "{");
            indent++;
        }

        var containingTypes = GetContainingTypes(containingType);
        containingTypes.Add(containingType);
        foreach (var type in containingTypes)
        {
            AppendLine(source, indent, GetDeclaration(type));
            AppendLine(source, indent, "{");
            indent++;
        }

        var stateName = "__StarEcsQueryState" + queryIndex;
        EmitQueryState(source, indent, query, stateName);
        source.AppendLine();
        EmitQueryMethods(source, indent, query, stateName);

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

    private static void EmitQueryState(StringBuilder source, int indent, QueryModel query, string stateName)
    {
        var archetype = query.HasSingleArchetype ? query.Archetypes[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) : "__StarEcsArchetype";
        var targetType = query.Method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var uniforms = query.Parameters.Where(static parameter => parameter.Kind == QueryParameterKind.Uniform).ToArray();
        var components = query.Parameters.Where(static parameter => parameter.Kind is QueryParameterKind.Read or QueryParameterKind.Write).ToArray();

        var jobInterface = query.HasSingleArchetype ? "global::StarEcs.Scheduling.IRangeJob" : "global::StarEcs.IArchetypeRangeJob";
        AppendLine(source, indent, "private readonly struct " + stateName + "<TWorld> : " + jobInterface + " where TWorld : struct, global::StarEcs.IWorld");
        AppendLine(source, indent, "{");
        indent++;
        if (!query.Method.IsStatic)
        {
            AppendLine(source, indent, "private readonly " + targetType + " _target;");
        }

        for (var index = 0; index < uniforms.Length; index++)
        {
            AppendLine(source, indent, "private readonly " + uniforms[index].Parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " _uniform" + index + ";");
        }

        if (!query.Method.IsStatic || uniforms.Length != 0)
        {
            source.AppendLine();
        }

        var constructorParameters = new List<string>();
        if (!query.Method.IsStatic)
        {
            constructorParameters.Add(targetType + " target");
        }

        for (var index = 0; index < uniforms.Length; index++)
        {
            constructorParameters.Add(uniforms[index].Parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " uniform" + index);
        }

        if (constructorParameters.Count != 0)
        {
            AppendLine(source, indent, "internal " + stateName + "(" + string.Join(", ", constructorParameters) + ")");
            AppendLine(source, indent, "{");
            if (!query.Method.IsStatic)
            {
                AppendLine(source, indent + 1, "_target = target;");
            }

            for (var index = 0; index < uniforms.Length; index++)
            {
                AppendLine(source, indent + 1, "_uniform" + index + " = uniform" + index + ";");
            }

            AppendLine(source, indent, "}");
            source.AppendLine();
        }

        AppendLine(source, indent, query.HasSingleArchetype
            ? "public void ExecuteRange(int start, int end)"
            : "public void ExecuteRange<__StarEcsArchetype>(int __starEcsArchetypeId, int start, int end) where __StarEcsArchetype : struct, global::StarEcs.IArchetype");
        AppendLine(source, indent, "{");
        indent++;
        AppendLine(source, indent, "var generations = global::StarEcs.GeneratedQuery.GetGenerations<TWorld, " + archetype + ">();");
        for (var index = 0; index < components.Length; index++)
        {
            var componentType = components[index].Parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            AppendLine(source, indent, "var component" + index + " = global::StarEcs.GeneratedQuery.GetComponents<");
            AppendLine(source, indent + 1, "TWorld,");
            AppendLine(source, indent + 1, archetype + ",");
            AppendLine(source, indent + 1, componentType + ">();");
        }

        AppendLine(source, indent, "for (var slot = start; slot < end; slot++)");
        AppendLine(source, indent, "{");
        indent++;
        AppendLine(source, indent, "var generation = global::System.Threading.Volatile.Read(ref generations[slot]);");
        AppendLine(source, indent, "if (generation == 0)");
        AppendLine(source, indent, "{");
        AppendLine(source, indent + 1, "continue;");
        AppendLine(source, indent, "}");
        source.AppendLine();
        EmitCallbackInvocation(source, indent, query, query.HasSingleArchetype
            ? "global::StarEcs.GeneratedQuery.CreateEntity<TWorld, " + archetype + ">(slot, generation)"
            : "global::StarEcs.GeneratedQuery.CreateAnyEntity<TWorld>(__starEcsArchetypeId, slot, generation)");
        indent--;
        AppendLine(source, indent, "}");
        indent--;
        AppendLine(source, indent, "}");
        indent--;
        AppendLine(source, indent, "}");
    }

    private static void EmitCallbackInvocation(StringBuilder source, int indent, QueryModel query, string entity)
    {
        var arguments = new List<string>(query.Parameters.Length);
        var componentIndex = 0;
        var uniformIndex = 0;
        foreach (var parameter in query.Parameters)
        {
            switch (parameter.Kind)
            {
                case QueryParameterKind.Entity:
                    arguments.Add(entity);
                    break;
                case QueryParameterKind.Read:
                    arguments.Add("in component" + componentIndex++ + "[slot]");
                    break;
                case QueryParameterKind.Write:
                    arguments.Add("ref component" + componentIndex++ + "[slot]");
                    break;
                case QueryParameterKind.Uniform:
                    arguments.Add("_uniform" + uniformIndex++);
                    break;
            }
        }

        var target = query.Method.IsStatic
            ? query.Method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "."
            : "_target.";
        var typeArguments = query.Method.Arity == 1 ? "<TWorld>" : string.Empty;
        if (arguments.Count == 0)
        {
            AppendLine(source, indent, target + EscapeIdentifier(query.Method.Name) + typeArguments + "();");
            return;
        }

        AppendLine(source, indent, target + EscapeIdentifier(query.Method.Name) + typeArguments + "(");
        for (var index = 0; index < arguments.Count; index++)
        {
            AppendLine(source, indent + 1, arguments[index] + (index == arguments.Count - 1 ? ");" : ","));
        }
    }

    private static void EmitQueryMethods(StringBuilder source, int indent, QueryModel query, string stateName)
    {
        var methodName = EscapeIdentifier(query.Method.Name + "Query");
        var staticKeyword = query.Method.IsStatic ? "static " : string.Empty;
        var uniforms = query.Parameters.Where(static parameter => parameter.Kind == QueryParameterKind.Uniform).ToArray();
        var uniformDeclarations = uniforms.Select(static parameter =>
            parameter.Parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " " + EscapeIdentifier(parameter.Parameter.Name)).ToArray();
        var uniformArguments = uniforms.Select(static parameter => EscapeIdentifier(parameter.Parameter.Name)).ToArray();
        var occupiedNames = new HashSet<string>(uniforms.Select(static parameter => parameter.Parameter.Name), StringComparer.Ordinal);
        var worldTypeName = GetGeneratedName("__StarEcsWorld", occupiedNames);
        var usedLengthName = GetGeneratedName("__starEcsUsedLength", occupiedNames);
        var stateVariableName = GetGeneratedName("__starEcsState", occupiedNames);
        var stateArguments = new List<string>();
        if (!query.Method.IsStatic)
        {
            stateArguments.Add("this");
        }

        stateArguments.AddRange(uniformArguments);
        if (!query.HasSingleArchetype)
        {
            EmitQueryTypeLists(source, indent, query, stateName);
        }

        EmitDefaultQueryMethod(source, indent, staticKeyword, methodName, uniformDeclarations, uniformArguments);
        source.AppendLine();
        EmitTypedQueryMethodDeclaration(source, indent, staticKeyword, methodName, worldTypeName, uniformDeclarations);
        AppendLine(source, indent + 1, "where " + worldTypeName + " : struct, global::StarEcs.IWorld");
        AppendLine(source, indent, "{");
        indent++;
        var state = stateName + "<" + worldTypeName + ">";
        if (query.HasSingleArchetype)
        {
            var archetype = query.Archetypes[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            AppendLine(source, indent, "global::StarEcs.GeneratedQuery.ValidateWorld<" + worldTypeName + ", " + archetype + ">();");
            AppendLine(source, indent, "if (global::StarEcs.GeneratedQuery.GetActiveCount<" + worldTypeName + ", " + archetype + ">() == 0)");
            AppendLine(source, indent, "{");
            AppendLine(source, indent + 1, "return default;");
            AppendLine(source, indent, "}");
            source.AppendLine();
            AppendLine(source, indent, "var " + usedLengthName + " = global::StarEcs.GeneratedQuery.GetUsedLength<" + worldTypeName + ", " + archetype + ">();");
            AppendLine(source, indent, "var " + stateVariableName + " = new " + state + "(" + string.Join(", ", stateArguments) + ");");
            AppendLine(source, indent, "return global::StarEcs.GeneratedQuery.Schedule<" + worldTypeName + ", " + state + ">(" + stateVariableName + ", " + usedLengthName + ");");
        }
        else
        {
            var queryName = "\"" + query.Method.ContainingType.ToDisplayString() + "." + query.Method.Name + "\"";
            var schedule = query.Archetypes.Length == 0
                ? "ScheduleMatching<" + worldTypeName + ", " + state + ">(" + stateVariableName + ", " + queryName + ", " + stateName + "Components, " + stateName + "Without);"
                : "ScheduleNamed<" + worldTypeName + ", " + state + ">(" + stateVariableName + ", " + queryName + ", " + stateName + "Archetypes);";
            AppendLine(source, indent, "var " + stateVariableName + " = new " + state + "(" + string.Join(", ", stateArguments) + ");");
            AppendLine(source, indent, "return global::StarEcs.GeneratedQuery." + schedule);
        }

        indent--;
        AppendLine(source, indent, "}");
    }

    /// <summary>The types a cross-archetype query resolves its archetypes from at runtime, once per world type.</summary>
    private static void EmitQueryTypeLists(StringBuilder source, int indent, QueryModel query, string stateName)
    {
        if (query.Archetypes.Length == 0)
        {
            var components = query.Parameters.Where(static parameter => parameter.Kind is QueryParameterKind.Read or QueryParameterKind.Write).Select(static parameter => parameter.Parameter.Type);
            EmitTypeList(source, indent, stateName + "Components", components);
            EmitTypeList(source, indent, stateName + "Without", query.Without);
        }
        else
        {
            EmitTypeList(source, indent, stateName + "Archetypes", query.Archetypes);
        }

        source.AppendLine();
    }

    private static void EmitTypeList(StringBuilder source, int indent, string name, IEnumerable<ITypeSymbol> types)
    {
        var entries = types.Select(static type => "typeof(" + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")");
        AppendLine(source, indent, "private static readonly global::System.Type[] " + name + " = new global::System.Type[] { " + string.Join(", ", entries) + " };");
    }

    private static string GetGeneratedName(string preferredName, ISet<string> occupiedNames)
    {
        while (!occupiedNames.Add(preferredName))
        {
            preferredName += "_";
        }

        return preferredName;
    }

    private static void EmitDefaultQueryMethod(StringBuilder source, int indent, string staticKeyword, string methodName, IReadOnlyList<string> declarations,
        IReadOnlyList<string> arguments)
    {
        if (declarations.Count == 0)
        {
            AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.Scheduling.JobHandle " + methodName + "() => " + methodName + "<global::StarEcs.MainWorld>();");
            return;
        }

        AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.Scheduling.JobHandle " + methodName + "(");
        for (var index = 0; index < declarations.Count; index++)
        {
            AppendLine(source, indent + 1, declarations[index] + (index == declarations.Count - 1 ? ") =>" : ","));
        }

        AppendLine(source, indent + 1, methodName + "<global::StarEcs.MainWorld>(");
        for (var index = 0; index < arguments.Count; index++)
        {
            AppendLine(source, indent + 2, arguments[index] + (index == arguments.Count - 1 ? ");" : ","));
        }
    }

    private static void EmitTypedQueryMethodDeclaration(StringBuilder source, int indent, string staticKeyword, string methodName, string worldTypeName,
        IReadOnlyList<string> declarations)
    {
        if (declarations.Count == 0)
        {
            AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.Scheduling.JobHandle " + methodName + "<" + worldTypeName + ">()");
            return;
        }

        AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.Scheduling.JobHandle " + methodName + "<" + worldTypeName + ">(");
        for (var index = 0; index < declarations.Count; index++)
        {
            AppendLine(source, indent + 1, declarations[index] + (index == declarations.Count - 1 ? ")" : ","));
        }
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

    private enum QueryParameterKind
    {
        Entity,
        Read,
        Write,
        Uniform,
    }

    private sealed class QueryModel
    {
        internal QueryModel(IMethodSymbol method, INamedTypeSymbol[] archetypes, INamedTypeSymbol[] without, QueryParameterModel[] parameters)
        {
            Method = method;
            Archetypes = archetypes;
            Without = without;
            Parameters = parameters;
        }

        internal IMethodSymbol Method { get; }

        /// <summary>The named archetypes: none for an argument-free query, which matches at runtime.</summary>
        internal INamedTypeSymbol[] Archetypes { get; }

        internal INamedTypeSymbol[] Without { get; }

        internal QueryParameterModel[] Parameters { get; }

        /// <summary>A query over exactly one archetype keeps the direct single-archetype job and typed entity.</summary>
        internal bool HasSingleArchetype => Archetypes.Length == 1;
    }

    private sealed class QueryParameterModel
    {
        internal QueryParameterModel(IParameterSymbol parameter, QueryParameterKind kind)
        {
            Parameter = parameter;
            Kind = kind;
        }

        internal IParameterSymbol Parameter { get; }

        internal QueryParameterKind Kind { get; }
    }

    private static void AppendLine(StringBuilder source, int indent, string value) => source.Append(' ', indent * 4).AppendLine(value);
}
