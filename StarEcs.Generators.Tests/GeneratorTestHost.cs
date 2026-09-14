using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace StarEcs.Generators.Tests;

internal static class GeneratorTestHost
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);
    private static readonly MetadataReference[] References =
        [
            .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator)
                .Select(static path => MetadataReference.CreateFromFile(path)),
            MetadataReference.CreateFromFile(typeof(global::StarEcs.ArchetypeAttribute).Assembly.Location),
        ];

    internal static GeneratorTestResult Run(string source)
    {
        var compilation = CSharpCompilation.Create(
            "GeneratorTests",
            [CSharpSyntaxTree.ParseText(source, ParseOptions)],
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new EcsGenerator().AsSourceGenerator()],
            parseOptions: ParseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        return new((CSharpCompilation)output, driver.GetRunResult());
    }
}

internal readonly record struct GeneratorTestResult(
    CSharpCompilation Compilation,
    GeneratorDriverRunResult RunResult)
{
    internal IEnumerable<Diagnostic> Diagnostics =>
        RunResult.Diagnostics.Concat(Compilation.GetDiagnostics());

    internal string GeneratedSource => string.Join(
        Environment.NewLine,
        RunResult.Results.SelectMany(static result => result.GeneratedSources)
            .Select(static source => source.SourceText.ToString()));
}
