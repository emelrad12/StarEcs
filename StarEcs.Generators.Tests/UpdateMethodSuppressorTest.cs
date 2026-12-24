using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

/// <summary>The rule that asks for static methods is silent on update methods only. A stand-in for the rule reports every method.</summary>
[TestClass]
public class UpdateMethodSuppressorTest
{
    public TestContext TestContext { get; set; }

    [TestMethod]
    [DataRow("[UpdatesIn(typeof(Stage))] public void Move(UpdateContext context) { }", 0, DisplayName = "update method")]
    [DataRow("[UpdatesIn(typeof(Stage))] private void Move(UpdateContext context) { }", 0, DisplayName = "private update method")]
    [DataRow("public void Move(UpdateContext context) { }", 1, DisplayName = "method without [UpdatesIn]")]
    [DataRow("[System.Obsolete] public void Move(UpdateContext context) { }", 1, DisplayName = "method with another attribute")]
    public async Task ReportSuppressions_StaticMethodRule_IsSilentOnUpdateMethodsOnly(string method, int reported)
    {
        var compilation = GeneratorTestHost.Compile(GeneratorTestHost.Parse($"using StarEcs; public sealed class Stage; public sealed class Mover {{ {method} }}"));

        var analyzed = new CompilationWithAnalyzers(compilation, [new StaticMethodRule(), new UpdateMethodSuppressor()], options: null);
        var diagnostics = await analyzed.GetAnalyzerDiagnosticsAsync(TestContext.CancellationToken);

        Assert.IsEmpty(compilation.GetDiagnostics(TestContext.CancellationToken).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.HasCount(reported, diagnostics);
    }

#pragma warning disable RS1029, RS1036, RS1041, RS2008 // These rules are for analyzers that ship. This one only stands in for the SDK's.
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class StaticMethodRule : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor Rule = new("CA1822", "Mark members as static", "Mark '{0}' as static", "Performance", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSymbolAction(static symbolContext =>
            {
                if (symbolContext.Symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } method)
                    symbolContext.ReportDiagnostic(Diagnostic.Create(Rule, method.Locations[0], method.Name));
            }, SymbolKind.Method);
        }
    }
#pragma warning restore RS1029, RS1036, RS1041, RS2008
}
