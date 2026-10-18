using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace StarEcs.Generators.Tests;

internal static class GeneratorTestHost
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(static path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(global::StarEcs.IArchetype).Assembly.Location),
    ];

    /// <summary>
    /// Runs the generator over <paramref name="source"/>, which may reference assemblies compiled by <see cref="CompileReference"/>, then runs
    /// <see cref="EcsAnalyzer"/> over the generated compilation.
    /// </summary>
    internal static GeneratorTestResult Run(string source, params MetadataReference[] references)
    {
        var compilation = CreateCompilation("GeneratorTests", [Parse(source)], references);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new EcsGenerator().AsSourceGenerator()], parseOptions: ParseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var analyzerDiagnostics = output.WithAnalyzers([new EcsAnalyzer()]).GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();

        return new((CSharpCompilation)output, driver.GetRunResult(), analyzerDiagnostics);
    }

    /// <summary>Compiles another assembly, without the generator, for a test compilation to reference.</summary>
    internal static MetadataReference CompileReference(string name, string source, params MetadataReference[] references)
    {
        using var image = new MemoryStream();
        var emitted = CreateCompilation(name, [Parse(source)], references).Emit(image);
        if (!emitted.Success)
        {
            throw new InvalidOperationException($"Reference {name} does not compile: " + string.Join(Environment.NewLine, emitted.Diagnostics));
        }

        return MetadataReference.CreateFromImage(image.ToArray());
    }

    /// <summary>A compilation of several source files, for tests that edit one file and run the generator again.</summary>
    internal static CSharpCompilation Compile(params SyntaxTree[] trees) => CreateCompilation("GeneratorTests", trees, []);

    internal static SyntaxTree Parse(string source) => CSharpSyntaxTree.ParseText(source, ParseOptions);

    /// <summary>A driver that records every pipeline step, so a second run can report which outputs it reused.</summary>
    internal static GeneratorDriver CreateTrackingDriver() => CSharpGeneratorDriver.Create([new EcsGenerator().AsSourceGenerator()], parseOptions: ParseOptions,
        driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    private static CSharpCompilation CreateCompilation(string name, SyntaxTree[] trees, MetadataReference[] references) => CSharpCompilation.Create(
        name,
        trees,
        [.. References, .. references],
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
}

internal readonly record struct GeneratorTestResult(CSharpCompilation Compilation, GeneratorDriverRunResult RunResult, ImmutableArray<Diagnostic> AnalyzerDiagnostics)
{
    internal IEnumerable<Diagnostic> Diagnostics => RunResult.Diagnostics.Concat(Compilation.GetDiagnostics()).Concat(AnalyzerDiagnostics);

    internal string GeneratedSource => string.Join(Environment.NewLine,
        RunResult.Results.SelectMany(static result => result.GeneratedSources).Select(static source => source.SourceText.ToString()));

    internal IEnumerable<string> HintNames => RunResult.Results.SelectMany(static result => result.GeneratedSources).Select(static source => source.HintName);
}
