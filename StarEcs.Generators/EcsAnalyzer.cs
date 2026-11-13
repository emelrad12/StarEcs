using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace StarEcs.Generators;

/// <summary>
/// Reports every StarEcs diagnostic, so that <see cref="EcsGenerator"/> carries no locations and stays incremental (I1). Each compilation snapshot gets one
/// membership index, built lazily (I7). Running StarEcs consumers with analyzers disabled is unsupported (A1).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EcsAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Diagnostics.ComponentMembership, Diagnostics.InvalidQuery,
        Diagnostics.InvalidQueryTarget, Diagnostics.InvalidQueryParameter, Diagnostics.DuplicateQueryComponent, Diagnostics.RepeatedAttributeType, Diagnostics.GroupCycle,
        Diagnostics.InvalidWithout);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(static start =>
        {
            var memberships = new MembershipIndex(start.Compilation);
            start.RegisterSymbolAction(symbolContext => AnalyzeQuery(symbolContext, memberships), SymbolKind.Method);
            start.RegisterSyntaxNodeAction(nodeContext => AnalyzeGetAccess(nodeContext, memberships), SyntaxKind.GenericName);
        });
    }

    private static void AnalyzeQuery(SymbolAnalysisContext context, MembershipIndex memberships)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.GetAttributes().Any(StarEcsSymbols.IsQueryAttribute))
        {
            new QueryReader(context.ReportDiagnostic, memberships).Read(method);
        }
    }

    /// <summary>Proves the membership of a bare <c>Get&lt;TComponent&gt;()</c> on a StarEcs entity, including method groups and conditional access.</summary>
    private static void AnalyzeGetAccess(SyntaxNodeAnalysisContext context, MembershipIndex memberships)
    {
        var name = (GenericNameSyntax)context.Node;
        if (name.Identifier.ValueText != "Get" || name.TypeArgumentList.Arguments.Count != 1 || name.Parent is not (MemberAccessExpressionSyntax or MemberBindingExpressionSyntax))
        {
            return;
        }

        var receiver = name.Parent is MemberAccessExpressionSyntax memberAccess
            ? memberAccess.Expression
            : name.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault()?.Expression;
        if (receiver is null)
        {
            return;
        }

        var entityType = context.SemanticModel.GetTypeInfo(receiver, context.CancellationToken).Type as INamedTypeSymbol;
        if (name.Parent is MemberBindingExpressionSyntax && entityType?.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            entityType = entityType.TypeArguments[0] as INamedTypeSymbol;
        }

        if (entityType is null || !StarEcsSymbols.IsTypedEntity(entityType))
        {
            return;
        }

        var componentSyntax = name.TypeArgumentList.Arguments[0];
        var archetype = entityType.TypeArguments[1];
        var component = context.SemanticModel.GetTypeInfo(componentSyntax, context.CancellationToken).Type;
        if (component is INamedTypeSymbol namedComponent && archetype is INamedTypeSymbol namedArchetype)
        {
            var proof = memberships.Prove(namedArchetype, namedComponent, out var cycle);
            if (proof == MembershipProof.Proven)
            {
                return;
            }

            if (proof == MembershipProof.GroupCycle)
            {
                context.ReportDiagnostic(Diagnostic.Create(Diagnostics.GroupCycle, componentSyntax.GetLocation(), namedComponent.ToDisplayString(), namedArchetype.ToDisplayString(), cycle));
                return;
            }
        }

        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.ComponentMembership, componentSyntax.GetLocation(), component?.ToDisplayString() ?? componentSyntax.ToString(),
            archetype.ToDisplayString()));
    }
}
