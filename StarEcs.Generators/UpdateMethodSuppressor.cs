using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace StarEcs.Generators;

/// <summary>
/// Silences the rule that asks for a static method (CA1822) on update methods. The update runtime calls them on their manager and rejects a static one at
/// startup, so following the rule would break the program.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UpdateMethodSuppressor : DiagnosticSuppressor
{
    private static readonly SuppressionDescriptor InstanceMethod = new("SECSS001", "CA1822", "An update method must be an instance method of its manager.");

    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } = ImmutableArray.Create(InstanceMethod);

    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            if (diagnostic.Location.SourceTree is not { } tree) continue;
            var declaration = tree.GetRoot(context.CancellationToken).FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<MethodDeclarationSyntax>();
            if (declaration is null || context.GetSemanticModel(tree).GetDeclaredSymbol(declaration, context.CancellationToken) is not IMethodSymbol method) continue;
            if (method.GetAttributes().Any(StarEcsSymbols.IsUpdatesInAttribute)) context.ReportSuppression(Suppression.Create(InstanceMethod, diagnostic));
        }
    }
}
