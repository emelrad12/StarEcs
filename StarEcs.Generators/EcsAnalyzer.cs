using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace StarEcs.Generators;

/// <summary>
/// Reports every StarEcs diagnostic, so that <see cref="EcsGenerator"/> carries no locations and stays incremental. Each compilation snapshot gets one
/// membership index, built lazily. Running StarEcs consumers with analyzers disabled is unsupported.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EcsAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Diagnostics.ComponentMembership, Diagnostics.InvalidQuery,
        Diagnostics.InvalidQueryTarget, Diagnostics.InvalidQueryParameter, Diagnostics.DuplicateQueryComponent, Diagnostics.RepeatedAttributeType, Diagnostics.GroupCycle,
        Diagnostics.InvalidWithout, Diagnostics.TagMembership, Diagnostics.InvalidTagFilter, Diagnostics.ColumnarNotPartial, Diagnostics.ColumnarStructWay,
        Diagnostics.ColumnarViewForm, Diagnostics.InvalidSchemaDeclaration, Diagnostics.RepeatedMember, Diagnostics.MemberRole, Diagnostics.UncommittedSpawn,
        Diagnostics.DroppedHandle, Diagnostics.DirectChangeInQuery, Diagnostics.InvalidManager, Diagnostics.InvalidUpdateMethod, Diagnostics.UndeclaredManager,
        Diagnostics.MaybeDeadEntity);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(static start =>
        {
            var memberships = new MembershipIndex(start.Compilation);
            var destroys = new DestroyIndex(start.Compilation);
            start.RegisterSymbolAction(symbolContext => AnalyzeQuery(symbolContext, memberships), SymbolKind.Method);
            start.RegisterSymbolAction(ManagerRules.AnalyzeUpdateMethod, SymbolKind.Method);
            start.RegisterSymbolAction(AnalyzeColumnarDeclaration, SymbolKind.NamedType);
            start.RegisterSymbolAction(symbolContext => SchemaRules.Analyze(symbolContext, memberships), SymbolKind.NamedType);
            start.RegisterSymbolAction(ManagerRules.AnalyzeManager, SymbolKind.NamedType);
            start.RegisterSyntaxNodeAction(nodeContext => AnalyzeTypedAccess(nodeContext, memberships), SyntaxKind.GenericName, SyntaxKind.IdentifierName);
            start.RegisterOperationAction(AnalyzeMemberRole, OperationKind.Invocation, OperationKind.MethodReference);
            start.RegisterOperationAction(AnalyzeDirectChange, OperationKind.Invocation);
            start.RegisterOperationAction(ManagerRules.AnalyzeGet, OperationKind.Invocation);
            start.RegisterOperationAction(AnalyzeDroppedHandle, OperationKind.ExpressionStatement);
            start.RegisterOperationBlockAction(SpawnCommitRule.Analyze);
            start.RegisterOperationBlockAction(blockContext => LivenessRule.Analyze(blockContext, destroys));
        });
    }

    private static void AnalyzeQuery(SymbolAnalysisContext context, MembershipIndex memberships)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.GetAttributes().Any(StarEcsSymbols.IsAnyQueryAttribute))
        {
            new QueryReader(context.ReportDiagnostic, memberships).Read(method);
            return;
        }

        // A tag filter or [Without] exclusion only means something on a query, so a stray one is an error rather than silently ignored.
        foreach (var filter in method.GetAttributes().Where(StarEcsSymbols.IsTagFilterAttribute))
        {
            var location = filter.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? method.Locations.FirstOrDefault() ?? Location.None;
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidTagFilter, location, method.ToDisplayString(), "[IfTag] and [IfNotTag] are allowed only on a [Query] or [VectorizedQuery]"));
        }

        foreach (var without in method.GetAttributes().Where(static attribute => StarEcsSymbols.IsStarEcsAttribute(attribute, "WithoutAttribute")))
        {
            var location = without.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? method.Locations.FirstOrDefault() ?? Location.None;
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.InvalidWithout, location, method.ToDisplayString(), "[Without] is allowed only on an argument-free [Query] or [VectorizedQuery]"));
        }
    }

    /// <summary>A columnar component gets its views only when it and every containing type are partial.</summary>
    private static void AnalyzeColumnarDeclaration(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind == TypeKind.Struct && StarEcsSymbols.IsColumnar(type) && StarEcsSymbols.FindNonPartial(type) is { } nonPartial)
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ColumnarNotPartial, type.Locations.FirstOrDefault() ?? Location.None, type.ToDisplayString(),
                nonPartial.ToDisplayString()));
        }
    }

    /// <summary>
    /// Reports a type accessed as a component or tag that is none. This covers every handle, since the world and plain handles have no archetype to prove
    /// membership in. A generic helper's own type parameter is not known here, so the runtime checks it. The access that <see cref="AnalyzeTypedAccess"/> proves
    /// is left to it.
    /// </summary>
    private static void AnalyzeMemberRole(OperationAnalysisContext context)
    {
        var method = context.Operation is IInvocationOperation call ? call.TargetMethod : ((IMethodReferenceOperation)context.Operation).Method;
        var isQuestion = method.Name is "Has" or "ArchetypeHasTag";
        var isTag = method.Name is "HasTag" or "SetTag" or "ClearTag" or "ArchetypeHasTag";
        if (!isQuestion && !isTag && method.Name is not ("Get" or "Set" or "Read") || method.TypeArguments.Length != 1 ||
            method.TypeArguments[0] is not INamedTypeSymbol { TypeKind: not TypeKind.Error } member || !StarEcsSymbols.IsEntityAccess(method.ContainingType) ||
            !isQuestion && StarEcsSymbols.IsTypedAccess(method.ContainingType) || (isTag ? StarEcsSymbols.IsTag(member) : StarEcsSymbols.IsComponent(member)))
            return;

        var reason = isTag ? "not marked [Tag]" : StarEcsSymbols.IsTag(member) ? "a tag, not a component" : "not marked [Component]";
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.MemberRole, context.Operation.Syntax.GetLocation(), member.ToDisplayString(), method.Name, reason));
    }

    /// <summary>
    /// Reports a direct spawn or destroy written in a query callback, also inside its lambdas and local functions. The callback runs on several threads while its
    /// query reads the storage that the change would move.
    /// </summary>
    private static void AnalyzeDirectChange(OperationAnalysisContext context)
    {
        if (((IInvocationOperation)context.Operation).TargetMethod is not { Name: "Spawn" or "Destroy" } change || !StarEcsSymbols.IsStarEcsType(change.ContainingType, "Ecs", 0) ||
            context.ContainingSymbol is not IMethodSymbol callback || !callback.GetAttributes().Any(StarEcsSymbols.IsAnyQueryAttribute))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.DirectChangeInQuery, context.Operation.Syntax.GetLocation(), callback.ToDisplayString(), change.Name));
    }

    /// <summary>
    /// Reports a statement that drops the handle a query, or a method that returns one's handle, gave back. The scheduler's own methods are left out, because a
    /// job group can wait for their jobs.
    /// </summary>
    private static void AnalyzeDroppedHandle(OperationAnalysisContext context)
    {
        var dropped = ((IExpressionStatementOperation)context.Operation).Operation;
        if (dropped is IConditionalAccessOperation conditional) dropped = conditional.WhenNotNull;
        if (dropped is not IInvocationOperation { Type: { } type, TargetMethod: { } method } || !StarEcsSymbols.IsJobHandle(type) || StarEcsSymbols.IsInSchedulingNamespace(method.ContainingType))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.DroppedHandle, dropped.Syntax.GetLocation(), method.Name));
    }

    /// <summary>
    /// Proves the membership behind a typed entity's bare <c>Get&lt;TComponent&gt;()</c>, <c>Set</c>, <c>Read</c> and <c>TColumnar.Of(entity)</c>, and its
    /// <c>HasTag</c>, <c>SetTag</c> and <c>ClearTag</c>, including method groups and conditional access. The same members of a spawn reservation, a buffered
    /// spawn and an archetype validator's read-only view are proven the same way. <c>Set</c> and <c>Of</c> may infer type arguments from their arguments, so
    /// they are also read without type arguments. <c>ArchetypeHasTag</c> asks the question, so like <c>Has</c> it needs no proof.
    /// </summary>
    private static void AnalyzeTypedAccess(SyntaxNodeAnalysisContext context, MembershipIndex memberships)
    {
        var name = (SimpleNameSyntax)context.Node;
        var text = name.Identifier.ValueText;
        var generic = name as GenericNameSyntax;
        if (text == "Of")
        {
            AnalyzeColumnarOf(context, name, generic, memberships);
            return;
        }

        var isTag = text is "HasTag" or "SetTag" or "ClearTag";
        var isComponent = text is "Get" or "Set" or "Read";
        if (!isTag && !isComponent || generic is null && text != "Set" || generic is not null && generic.TypeArgumentList.Arguments.Count != 1 ||
            name.Parent is not (MemberAccessExpressionSyntax or MemberBindingExpressionSyntax) || name.Parent is MemberAccessExpressionSyntax { Name: var accessed } && accessed != name)
            return;

        // Get on any handle has no element to return for a columnar component.
        if (text == "Get" && generic is not null &&
            context.SemanticModel.GetTypeInfo(generic.TypeArgumentList.Arguments[0], context.CancellationToken).Type is { } requested && StarEcsSymbols.IsColumnar(requested) &&
            context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol is IMethodSymbol { ContainingType: var handle } && StarEcsSymbols.IsEntityHandle(handle))
        {
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ColumnarStructWay, generic.TypeArgumentList.Arguments[0].GetLocation(), requested.ToDisplayString(),
                "return a reference to", $"use Set, Read or {requested.Name}.Of(entity)"));
            return;
        }

        var receiver = name.Parent is MemberAccessExpressionSyntax memberAccess
            ? memberAccess.Expression
            : name.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression;
        if (receiver is null) return;

        var entityType = context.SemanticModel.GetTypeInfo(receiver, context.CancellationToken).Type as INamedTypeSymbol;
        if (name.Parent is MemberBindingExpressionSyntax && entityType?.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            entityType = entityType.TypeArguments[0] as INamedTypeSymbol;
        if (entityType is null || !StarEcsSymbols.IsTypedAccess(entityType)) return;

        var archetype = entityType.TypeArguments[1];
        SyntaxNode componentSyntax;
        ITypeSymbol? component;
        if (generic is not null)
        {
            componentSyntax = generic.TypeArgumentList.Arguments[0];
            component = context.SemanticModel.GetTypeInfo(componentSyntax, context.CancellationToken).Type;
        }
        else
        {
            componentSyntax = name;
            var symbolInfo = context.SemanticModel.GetSymbolInfo(name, context.CancellationToken);
            if (symbolInfo.Symbol is IMethodSymbol { TypeArguments.Length: 1 } resolved) component = resolved.TypeArguments[0];
            else if (symbolInfo.CandidateSymbols.FirstOrDefault() is IMethodSymbol { TypeArguments.Length: 1 } candidate &&
                !SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], candidate.TypeParameters[0]))
                component = candidate.TypeArguments[0];
            else return;
        }

        ReportUnprovenAccess(context, memberships, archetype, component, isTag, componentSyntax);
    }

    /// <summary>Reports an access whose membership is not proven, at <paramref name="syntax"/>. Only named types can be proven.</summary>
    private static void ReportUnprovenAccess(SyntaxNodeAnalysisContext context, MembershipIndex memberships, ITypeSymbol archetype, ITypeSymbol? member, bool isTag, SyntaxNode syntax)
    {
        Diagnostic CreateUnproven() => Diagnostic.Create(isTag ? Diagnostics.TagMembership : Diagnostics.ComponentMembership, syntax.GetLocation(),
            member?.ToDisplayString() ?? syntax.ToString(), archetype.ToDisplayString());

        var violation = archetype is INamedTypeSymbol namedArchetype && member is INamedTypeSymbol namedMember
            ? memberships.GetViolation(namedArchetype, namedMember, isTag, syntax.GetLocation(), CreateUnproven)
            : CreateUnproven();
        if (violation is not null) context.ReportDiagnostic(violation);
    }

    private static void AnalyzeColumnarOf(SyntaxNodeAnalysisContext context, SimpleNameSyntax name, GenericNameSyntax? generic, MembershipIndex memberships)
    {
        if (generic is not null && generic.TypeArgumentList.Arguments.Count != 2 ||
            name.Parent is not MemberAccessExpressionSyntax { Name: var accessed } || accessed != name)
            return;

        var symbolInfo = context.SemanticModel.GetSymbolInfo(name, context.CancellationToken);
        var method = symbolInfo.Symbol as IMethodSymbol ?? symbolInfo.CandidateSymbols.OfType<IMethodSymbol>()
            .FirstOrDefault(static candidate => candidate is { IsStatic: true, Name: "Of", TypeArguments.Length: 2, Parameters.Length: 1 });
        if (method is not { IsStatic: true, Name: "Of", TypeArguments.Length: 2, Parameters.Length: 1, ContainingType: { } component } ||
            !StarEcsSymbols.IsColumnar(component) || !StarEcsSymbols.IsTypedEntity(method.OriginalDefinition.Parameters[0].Type))
            return;

        var archetype = method.TypeArguments[1];
        if (archetype.TypeKind == TypeKind.Error || SymbolEqualityComparer.Default.Equals(archetype, method.TypeParameters[1])) return;

        ReportUnprovenAccess(context, memberships, archetype, component, isTag: false, generic is not null ? generic.TypeArgumentList.Arguments[1] : name);
    }
}
