using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

/// <summary>Assertions shared by the generator and analyzer tests.</summary>
internal static class GeneratorAssert
{
    internal static void NoCompilationErrors(GeneratorTestResult result)
    {
        var errors = result.Compilation.GetDiagnostics().Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors.Select(static error => error.ToString())));
    }

    internal static void NoStarEcsDiagnostics(GeneratorTestResult result)
    {
        var diagnostics = result.Diagnostics.Where(static diagnostic => diagnostic.Id.StartsWith("SECS", StringComparison.Ordinal)).ToArray();
        Assert.IsEmpty(diagnostics, string.Join(Environment.NewLine, diagnostics.Select(static diagnostic => diagnostic.ToString())));
    }
}
