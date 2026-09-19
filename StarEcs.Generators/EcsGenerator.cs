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
    private const string QueryAttributeName = "StarEcs.QueryAttribute`1";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var archetypes = context.SyntaxProvider.ForAttributeWithMetadataName(ArchetypeAttributeName, static (node, _) => node is TypeDeclarationSyntax,
            static (attributeContext, _) => (INamedTypeSymbol)attributeContext.TargetSymbol).Collect();

        var components = context.SyntaxProvider.ForAttributeWithMetadataName(ComponentAttributeName, static (node, _) => node is TypeDeclarationSyntax,
            static (attributeContext, _) => (INamedTypeSymbol)attributeContext.TargetSymbol).Collect();

        var queries = context.SyntaxProvider.ForAttributeWithMetadataName(QueryAttributeName, static (node, _) => node is MethodDeclarationSyntax,
            static (attributeContext, _) => (IMethodSymbol)attributeContext.TargetSymbol).Collect();

        var invalidComponentAccesses = context.SyntaxProvider.CreateSyntaxProvider(static (node, _) => IsGetAccess(node),
            static (syntaxContext, _) => AnalyzeGetAccess(syntaxContext)).Where(static diagnostic => diagnostic is not null);

        context.RegisterSourceOutput(archetypes.Combine(components), static (productionContext, candidates) => Generate(productionContext, candidates.Left, candidates.Right));
        context.RegisterSourceOutput(queries, static (productionContext, candidates) => GenerateQueries(productionContext, candidates));
        context.RegisterSourceOutput(invalidComponentAccesses, static (productionContext, diagnostic) => productionContext.ReportDiagnostic(diagnostic!));
    }

    private static bool IsGetAccess(SyntaxNode node) => node is GenericNameSyntax
    {
        Identifier.ValueText: "Get",
        TypeArgumentList.Arguments.Count: 1,
    } && node.Parent is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax;

    private static Diagnostic? AnalyzeGetAccess(GeneratorSyntaxContext context)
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

        var archetype = entityType.TypeArguments[entityType.Arity - 1];
        var componentSyntax = name.TypeArgumentList.Arguments[0];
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

    private static void GenerateQueries(SourceProductionContext context, ImmutableArray<IMethodSymbol> queryCandidates)
    {
        var queries = new List<QueryModel>();
        foreach (var method in Distinct(queryCandidates).OrderBy(static method => method.ToDisplayString(), StringComparer.Ordinal))
        {
            var query = CreateQueryModel(context, method);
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

    private static QueryModel? CreateQueryModel(SourceProductionContext context, IMethodSymbol method)
    {
        var attribute = method.GetAttributes().First(IsQueryAttribute);
        var declarationViolation = GetQueryDeclarationViolation(method);
        if (declarationViolation is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidQuery, GetLocation(method), method.ToDisplayString(), declarationViolation));
            return null;
        }

        var archetype = attribute.AttributeClass!.TypeArguments[0] as INamedTypeSymbol;
        if (archetype is null || !IsArchetype(archetype) || GetArchetypeViolation(archetype) is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidQueryTarget, GetLocation(attribute, method), method.ToDisplayString(),
                archetype?.ToDisplayString() ?? "<unknown>"));
            return null;
        }

        var parameters = new List<QueryParameterModel>(method.Parameters.Length);
        var components = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var hasEntity = false;
        var isValid = true;
        foreach (var parameter in method.Parameters)
        {
            if (IsEntity(parameter.Type))
            {
                var entity = parameter.Type as INamedTypeSymbol;
                var validEntity = !hasEntity && parameter.RefKind == RefKind.None && entity?.Arity == 2 && method.Arity == 1 &&
                    SymbolEqualityComparer.Default.Equals(entity.TypeArguments[0], method.TypeParameters[0]) &&
                    SymbolEqualityComparer.Default.Equals(entity.TypeArguments[1], archetype);
                if (!validEntity)
                {
                    ReportInvalidQueryParameter(context, method, parameter, "the optional entity must be a by-value Entity<TWorld, TArchetype> for this query");
                    isValid = false;
                    continue;
                }

                hasEntity = true;
                parameters.Add(new(parameter, QueryParameterKind.Entity));
                continue;
            }

            if (parameter.RefKind is RefKind.In or RefKind.Ref)
            {
                if (parameter.Type is not INamedTypeSymbol component || !HasMembership(component, archetype))
                {
                    ReportInvalidQueryParameter(context, method, parameter, $"component '{parameter.Type.ToDisplayString()}' does not belong to archetype '{archetype.ToDisplayString()}'");
                    isValid = false;
                    continue;
                }

                if (!components.Add(component))
                {
                    context.ReportDiagnostic(Diagnostic.Create(Diagnostics.DuplicateQueryComponent, GetLocation(parameter), method.ToDisplayString(), component.ToDisplayString()));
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

        return isValid ? new(method, archetype, parameters.ToArray()) : null;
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

        if (method.Arity > 1 || method.Arity == 1 && HasConstraints(method.TypeParameters[0]))
        {
            return "it may declare only one unconstrained world type parameter";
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

    private static bool HasConstraints(ITypeParameterSymbol parameter) => parameter.HasConstructorConstraint || parameter.HasNotNullConstraint ||
        parameter.HasReferenceTypeConstraint || parameter.HasUnmanagedTypeConstraint || parameter.HasValueTypeConstraint || parameter.ConstraintTypes.Length != 0;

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

    private static bool IsArchetype(INamedTypeSymbol type) => type.GetAttributes().Any(static attribute =>
        attribute.AttributeClass is { MetadataName: "ArchetypeAttribute" } attributeClass && attributeClass.ContainingNamespace.ToDisplayString() == "StarEcs");

    private static bool IsEntity(ITypeSymbol type) => type is INamedTypeSymbol { Name: "Entity", Arity: 1 or 2 } entity && entity.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static bool IsQueryAttribute(AttributeData attribute) => attribute.AttributeClass is { MetadataName: "QueryAttribute`1" } attributeClass &&
        attributeClass.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static void ReportInvalidQueryParameter(SourceProductionContext context, IMethodSymbol method, IParameterSymbol parameter, string violation) =>
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidQueryParameter, GetLocation(parameter), method.ToDisplayString(), parameter.Name, violation));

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
            return "it and its containing types must be accessible from the generated schema module";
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

        if (component.IsRefLikeType)
        {
            return "it must not be a ref struct";
        }

        return IsAccessibleFromModule(component) ? null : "it and its containing types must be accessible from the generated schema module";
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

    private static bool IsComponentAttribute(AttributeData attribute) => attribute.AttributeClass is { MetadataName: "ComponentOfAttribute`1" } attributeClass &&
        attributeClass.ContainingNamespace.ToDisplayString() == "StarEcs";

    private static Location GetLocation(ISymbol symbol) => symbol.Locations.FirstOrDefault(static location => location.IsInSource) ?? Location.None;

    private static Location GetLocation(AttributeData attribute, ISymbol fallback) => attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? GetLocation(fallback);

    private static string GetMetadataName(INamedTypeSymbol type)
    {
        if (type.ContainingType is not null)
        {
            return GetMetadataName(type.ContainingType) + "+" + type.MetadataName;
        }

        var namespaceName = GetNamespaceName(type);
        return string.IsNullOrEmpty(namespaceName) ? type.MetadataName : namespaceName + "." + type.MetadataName;
    }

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
        var archetype = query.Archetype.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var targetType = query.Method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var uniforms = query.Parameters.Where(static parameter => parameter.Kind == QueryParameterKind.Uniform).ToArray();
        var components = query.Parameters.Where(static parameter => parameter.Kind is QueryParameterKind.Read or QueryParameterKind.Write).ToArray();

        AppendLine(source, indent, "private sealed class " + stateName + "<TWorld> : global::StarEcs.JobState<TWorld>");
        AppendLine(source, indent, "{");
        indent++;
        AppendLine(source, indent, "internal static readonly global::StarEcs.PermissionRequest[] Requests =");
        AppendLine(source, indent, "[");
        AppendLine(source, indent + 1, "global::StarEcs.GeneratedQuery.StructuralRead<TWorld, " + archetype + ">(),");
        foreach (var component in components.OrderBy(static parameter => GetMetadataName((INamedTypeSymbol)parameter.Parameter.Type), StringComparer.Ordinal))
        {
            var access = component.Kind == QueryParameterKind.Read ? "Read" : "Write";
            var componentType = component.Parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            AppendLine(source, indent + 1, "global::StarEcs.GeneratedQuery." + access + "<TWorld, " + archetype + ", " + componentType + ">(),");
        }

        AppendLine(source, indent, "];");
        source.AppendLine();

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

        AppendLine(source, indent, "internal " + stateName + "(" + string.Join(", ", constructorParameters) + ") : base(Requests)");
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
        AppendLine(source, indent, "protected override void ExecuteRange(int start, int end)");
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
        EmitCallbackInvocation(source, indent, query, archetype);
        indent--;
        AppendLine(source, indent, "}");
        indent--;
        AppendLine(source, indent, "}");
        indent--;
        AppendLine(source, indent, "}");
    }

    private static void EmitCallbackInvocation(StringBuilder source, int indent, QueryModel query, string archetype)
    {
        var arguments = new List<string>(query.Parameters.Length);
        var componentIndex = 0;
        var uniformIndex = 0;
        foreach (var parameter in query.Parameters)
        {
            switch (parameter.Kind)
            {
                case QueryParameterKind.Entity:
                    arguments.Add("global::StarEcs.GeneratedQuery.CreateEntity<TWorld, " + archetype + ">(slot, generation)");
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
        var archetype = query.Archetype.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var methodName = EscapeIdentifier(query.Method.Name + "Query");
        var staticKeyword = query.Method.IsStatic ? "static " : string.Empty;
        var uniforms = query.Parameters.Where(static parameter => parameter.Kind == QueryParameterKind.Uniform).ToArray();
        var uniformDeclarations = uniforms.Select(static parameter =>
            parameter.Parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + " " + EscapeIdentifier(parameter.Parameter.Name)).ToArray();
        var uniformArguments = uniforms.Select(static parameter => EscapeIdentifier(parameter.Parameter.Name)).ToArray();
        var occupiedNames = new HashSet<string>(uniforms.Select(static parameter => parameter.Parameter.Name), StringComparer.Ordinal);
        var worldTypeName = GetGeneratedName("__StarEcsWorld", occupiedNames);
        var permissionsName = GetGeneratedName("__starEcsPermissions", occupiedNames);
        var usedLengthName = GetGeneratedName("__starEcsUsedLength", occupiedNames);
        var stateVariableName = GetGeneratedName("__starEcsState", occupiedNames);

        EmitDefaultQueryMethod(source, indent, staticKeyword, methodName, uniformDeclarations, uniformArguments);
        source.AppendLine();
        EmitTypedQueryMethodDeclaration(source, indent, staticKeyword, methodName, worldTypeName, uniformDeclarations);
        AppendLine(source, indent, "{");
        indent++;
        AppendLine(source, indent, "global::StarEcs.GeneratedQuery.ValidateWorld<" + worldTypeName + ">();");
        AppendLine(source, indent, "var " + permissionsName + " = " + stateName + "<" + worldTypeName + ">.Requests;");
        AppendLine(source, indent, "global::StarEcs.GeneratedQuery.Acquire(" + permissionsName + ", 0, 1);");
        AppendLine(source, indent, "if (global::StarEcs.GeneratedQuery.GetActiveCount<" + worldTypeName + ", " + archetype + ">() == 0)");
        AppendLine(source, indent, "{");
        AppendLine(source, indent + 1, "global::StarEcs.GeneratedQuery.Release(" + permissionsName + ", 0, 1);");
        AppendLine(source, indent + 1, "return default;");
        AppendLine(source, indent, "}");
        source.AppendLine();
        AppendLine(source, indent, "try");
        AppendLine(source, indent, "{");
        AppendLine(source, indent + 1, "global::StarEcs.GeneratedQuery.Acquire(" + permissionsName + ", 1, " + permissionsName + ".Length - 1);");
        AppendLine(source, indent, "}");
        AppendLine(source, indent, "catch");
        AppendLine(source, indent, "{");
        AppendLine(source, indent + 1, "global::StarEcs.GeneratedQuery.Release(" + permissionsName + ", 0, 1);");
        AppendLine(source, indent + 1, "throw;");
        AppendLine(source, indent, "}");
        source.AppendLine();
        AppendLine(source, indent, "var " + usedLengthName + " = global::StarEcs.GeneratedQuery.GetUsedLength<" + worldTypeName + ", " + archetype + ">();");
        AppendLine(source, indent, stateName + "<" + worldTypeName + "> " + stateVariableName + ";");
        AppendLine(source, indent, "try");
        AppendLine(source, indent, "{");
        var stateArguments = new List<string>();
        if (!query.Method.IsStatic)
        {
            stateArguments.Add("this");
        }

        stateArguments.AddRange(uniformArguments);
        AppendLine(source, indent + 1, stateVariableName + " = new(" + string.Join(", ", stateArguments) + ");");
        AppendLine(source, indent, "}");
        AppendLine(source, indent, "catch");
        AppendLine(source, indent, "{");
        AppendLine(source, indent + 1, "global::StarEcs.GeneratedQuery.Release(" + permissionsName + ", 0, " + permissionsName + ".Length);");
        AppendLine(source, indent + 1, "throw;");
        AppendLine(source, indent, "}");
        source.AppendLine();
        AppendLine(source, indent,
            "return global::StarEcs.GeneratedQuery.Schedule<" + worldTypeName + ">(" + stateVariableName + ", " + usedLengthName + ");");
        indent--;
        AppendLine(source, indent, "}");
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
            AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.JobHandle " + methodName + "() => " + methodName + "<global::StarEcs.MainWorld>();");
            return;
        }

        AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.JobHandle " + methodName + "(");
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
            AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.JobHandle " + methodName + "<" + worldTypeName + ">()");
            return;
        }

        AppendLine(source, indent, "public " + staticKeyword + "global::StarEcs.JobHandle " + methodName + "<" + worldTypeName + ">(");
        for (var index = 0; index < declarations.Count; index++)
        {
            AppendLine(source, indent + 1, declarations[index] + (index == declarations.Count - 1 ? ")" : ","));
        }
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
            .AppendLine(";");
        EmitMutationDispatch(source, archetypes, componentsByArchetype);
        source.AppendLine("    }")
            .AppendLine("}");
        return source.ToString();
    }

    private static void EmitMutationDispatch(StringBuilder source, IReadOnlyList<INamedTypeSymbol> archetypes,
        IReadOnlyDictionary<INamedTypeSymbol, List<INamedTypeSymbol>> componentsByArchetype)
    {
        EmitMutationExpressionSwitch(source, archetypes, "global::StarEcs.PermissionRequest", "GetStructuralWrite<TWorld>", string.Empty,
            static archetype => "global::StarEcs.GeneratedMutation.StructuralWrite<TWorld, " + archetype + ">()");
        EmitMutationExpressionSwitch(source, archetypes, "global::StarEcs.ArchetypeMutationState", "GetMutationState<TWorld>", string.Empty,
            static archetype => "global::StarEcs.GeneratedMutation.GetState<TWorld, " + archetype + ">()");
        EmitMutationExpressionSwitch(source, archetypes, "bool", "IsAlive<TWorld>", ", int slot, uint generation",
            static archetype => "global::StarEcs.GeneratedMutation.IsAlive<TWorld, " + archetype + ">(slot, generation)");
        EmitMutationExpressionSwitch(source, archetypes, "global::StarEcs.PreparedArchetypeStorage", "Prepare<TWorld>",
            ", int requiredCapacity, int requiredFreeSlotCapacity", static (_, index) => "Prepare" + index + "<TWorld>(requiredCapacity, requiredFreeSlotCapacity)");
        EmitMutationStatementSwitch(source, archetypes, "Publish<TWorld>", ", global::StarEcs.PreparedArchetypeStorage prepared",
            static (_, index) => "Publish" + index + "<TWorld>(prepared)");
        EmitMutationExpressionSwitch(source, archetypes, "global::StarEcs.GeneratedEntity", "Spawn<TWorld>", string.Empty,
            static archetype => "global::StarEcs.GeneratedMutation.Spawn<TWorld, " + archetype + ">()");
        EmitMutationStatementSwitch(source, archetypes, "Destroy<TWorld>", ", int slot, uint generation",
            static archetype => "global::StarEcs.GeneratedMutation.Destroy<TWorld, " + archetype + ">(slot, generation)");

        for (var index = 0; index < archetypes.Count; index++)
        {
            var archetype = archetypes[index];
            var qualifiedArchetype = archetype.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var components = componentsByArchetype[archetype].OrderBy(GetMetadataName, StringComparer.Ordinal).ToArray();
            EmitPrepareHelper(source, index, qualifiedArchetype, components);
            EmitPublishHelper(source, index, qualifiedArchetype, components);
        }
    }

    private static void EmitMutationExpressionSwitch(StringBuilder source, IReadOnlyList<INamedTypeSymbol> archetypes, string returnType, string method,
        string parameters, Func<string, string> getExpression) =>
        EmitMutationExpressionSwitch(source, archetypes, returnType, method, parameters, (archetype, _) => getExpression(archetype));

    private static void EmitMutationExpressionSwitch(StringBuilder source, IReadOnlyList<INamedTypeSymbol> archetypes, string returnType, string method,
        string parameters, Func<string, int, string> getExpression)
    {
        source.AppendLine()
            .Append("        public override ").Append(returnType).Append(' ').Append(method).Append("(int localId").Append(parameters).AppendLine(") =>")
            .AppendLine("            localId switch")
            .AppendLine("            {");
        for (var index = 0; index < archetypes.Count; index++)
        {
            var archetype = archetypes[index].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            source.Append("                ").Append(index).Append(" => ").Append(getExpression(archetype, index)).AppendLine(",");
        }

        source.AppendLine("                _ => throw new global::System.ArgumentOutOfRangeException(nameof(localId)),")
            .AppendLine("            };");
    }

    private static void EmitMutationStatementSwitch(StringBuilder source, IReadOnlyList<INamedTypeSymbol> archetypes, string method, string parameters,
        Func<string, string> getStatement) =>
        EmitMutationStatementSwitch(source, archetypes, method, parameters, (archetype, _) => getStatement(archetype));

    private static void EmitMutationStatementSwitch(StringBuilder source, IReadOnlyList<INamedTypeSymbol> archetypes, string method, string parameters,
        Func<string, int, string> getStatement)
    {
        source.AppendLine()
            .Append("        public override void ").Append(method).Append("(int localId").Append(parameters).AppendLine(")")
            .AppendLine("        {")
            .AppendLine("            switch (localId)")
            .AppendLine("            {");
        for (var index = 0; index < archetypes.Count; index++)
        {
            var archetype = archetypes[index].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            source.Append("                case ").Append(index).AppendLine(":")
                .Append("                    ").Append(getStatement(archetype, index)).AppendLine(";")
                .AppendLine("                    return;");
        }

        source.AppendLine("                default:")
            .AppendLine("                    throw new global::System.ArgumentOutOfRangeException(nameof(localId));")
            .AppendLine("            }")
            .AppendLine("        }");
    }

    private static void EmitPrepareHelper(StringBuilder source, int index, string archetype, IReadOnlyList<INamedTypeSymbol> components)
    {
        source.AppendLine()
            .Append("        private static global::StarEcs.PreparedArchetypeStorage Prepare").Append(index)
            .AppendLine("<TWorld>(int requiredCapacity, int requiredFreeSlotCapacity)")
            .AppendLine("        {")
            .Append("            var prepared = global::StarEcs.GeneratedMutation.Prepare<TWorld, ").Append(archetype)
            .Append(">(requiredCapacity, requiredFreeSlotCapacity, ").Append(components.Count).AppendLine(");")
            .AppendLine("            if (!prepared.CapacityChanged)")
            .AppendLine("            {")
            .AppendLine("                return prepared;")
            .AppendLine("            }")
            .AppendLine();
        for (var componentIndex = 0; componentIndex < components.Count; componentIndex++)
        {
            source.Append("            prepared.SetComponent(").Append(componentIndex).Append(", global::StarEcs.GeneratedStorage.CopyComponents<TWorld, ")
                .Append(archetype).Append(", ").Append(components[componentIndex].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                .AppendLine(">(prepared.Capacity));");
        }

        source.AppendLine("            return prepared;")
            .AppendLine("        }");
    }

    private static void EmitPublishHelper(StringBuilder source, int index, string archetype, IReadOnlyList<INamedTypeSymbol> components)
    {
        source.AppendLine()
            .Append("        private static void Publish").Append(index).AppendLine("<TWorld>(global::StarEcs.PreparedArchetypeStorage prepared)")
            .AppendLine("        {");
        for (var componentIndex = 0; componentIndex < components.Count; componentIndex++)
        {
            var component = components[componentIndex].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            source.Append("            var component").Append(componentIndex).Append(" = prepared.CapacityChanged ? prepared.GetComponent<").Append(component)
                .Append('>').Append('(').Append(componentIndex).AppendLine(") : null;");
        }

        if (components.Count != 0)
        {
            source.AppendLine();
        }

        source.Append("            global::StarEcs.GeneratedMutation.Publish<TWorld, ").Append(archetype).AppendLine(">(prepared);");
        for (var componentIndex = 0; componentIndex < components.Count; componentIndex++)
        {
            var component = components[componentIndex].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            source.Append("            if (component").Append(componentIndex).AppendLine(" is not null)")
                .AppendLine("            {")
                .Append("                global::StarEcs.GeneratedStorage.PublishComponents<TWorld, ").Append(archetype).Append(", ").Append(component)
                .Append(">(component").Append(componentIndex).AppendLine(");")
                .AppendLine("            }");
        }

        source.AppendLine("        }");
    }

    private static void EmitArchetype(StringBuilder source, INamedTypeSymbol archetype, int localId, IReadOnlyList<INamedTypeSymbol> components)
    {
        var namespaceName = GetNamespaceName(archetype);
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

    private enum QueryParameterKind
    {
        Entity,
        Read,
        Write,
        Uniform,
    }

    private sealed class QueryModel
    {
        internal QueryModel(IMethodSymbol method, INamedTypeSymbol archetype, QueryParameterModel[] parameters)
        {
            Method = method;
            Archetype = archetype;
            Parameters = parameters;
        }

        internal IMethodSymbol Method { get; }

        internal INamedTypeSymbol Archetype { get; }

        internal QueryParameterModel[] Parameters { get; }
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
