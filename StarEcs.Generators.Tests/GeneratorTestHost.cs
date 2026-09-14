using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace StarEcs.Generators.Tests;

internal static class GeneratorTestHost
{
    private const string Contracts = """
        namespace StarEcs
        {
            [global::System.AttributeUsage(
                global::System.AttributeTargets.Struct | global::System.AttributeTargets.Class)]
            public sealed class ArchetypeAttribute : global::System.Attribute;

            [global::System.AttributeUsage(
                global::System.AttributeTargets.Struct | global::System.AttributeTargets.Class,
                AllowMultiple = true)]
            public sealed class ComponentOfAttribute<TArchetype> : global::System.Attribute;

            [global::System.AttributeUsage(global::System.AttributeTargets.Method)]
            public sealed class QueryAttribute<TArchetype> : global::System.Attribute;

            public interface IArchetypeSchema<TArchetype>
                where TArchetype : struct, IArchetypeSchema<TArchetype>
            {
                static abstract int LocalId { get; }
                static abstract int ComponentCount { get; }
                static abstract SchemaModule Module { get; }
            }

            public abstract class SchemaModule
            {
                public abstract int ArchetypeCount { get; }
            }
        }
        """;

    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Select(static path => MetadataReference.CreateFromFile(path))
        .ToArray();

    internal static GeneratorTestResult Run(string source)
    {
        var compilation = CSharpCompilation.Create(
            "GeneratorTests",
            [
                CSharpSyntaxTree.ParseText(Contracts, ParseOptions),
                CSharpSyntaxTree.ParseText(source, ParseOptions),
            ],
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
