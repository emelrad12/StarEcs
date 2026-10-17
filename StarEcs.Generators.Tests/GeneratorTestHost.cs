using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace StarEcs.Generators.Tests;

internal static class GeneratorTestHost
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(static path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(global::StarEcs.IArchetype).Assembly.Location),
    ];

    /// <summary>Runs the generator over <paramref name="source"/>, which may reference assemblies compiled by <see cref="CompileReference"/>.</summary>
    internal static GeneratorTestResult Run(string source, params MetadataReference[] references)
    {
        var compilation = CreateCompilation("GeneratorTests", source, references);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new EcsGenerator().AsSourceGenerator()], parseOptions: ParseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        return new((CSharpCompilation)output, driver.GetRunResult());
    }

    /// <summary>Compiles another assembly, without the generator, for a test compilation to reference.</summary>
    internal static MetadataReference CompileReference(string name, string source, params MetadataReference[] references)
    {
        using var image = new MemoryStream();
        var emitted = CreateCompilation(name, source, references).Emit(image);
        if (!emitted.Success)
        {
            throw new InvalidOperationException($"Reference {name} does not compile: " + string.Join(Environment.NewLine, emitted.Diagnostics));
        }

        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private static CSharpCompilation CreateCompilation(string name, string source, MetadataReference[] references) => CSharpCompilation.Create(
        name,
        [CSharpSyntaxTree.ParseText(source, ParseOptions)],
        [.. References, .. references],
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
}

internal readonly record struct GeneratorTestResult(CSharpCompilation Compilation, GeneratorDriverRunResult RunResult)
{
    internal IEnumerable<Diagnostic> Diagnostics => RunResult.Diagnostics.Concat(Compilation.GetDiagnostics());

    internal string GeneratedSource => string.Join(Environment.NewLine,
        RunResult.Results.SelectMany(static result => result.GeneratedSources).Select(static source => source.SourceText.ToString()));
}
