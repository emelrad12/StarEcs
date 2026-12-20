using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Compiles schema declarations into assemblies loaded in their own context, so a runtime schema test sees only the declarations it compiled. Each source
/// becomes one assembly that references the earlier ones, and every source starts with <c>using StarEcs;</c>. The StarEcs generator runs on each, as it does
/// in a real build, so a columnar component gets its views (columnar components spec D3).
/// </summary>
internal static class SchemaAssemblies
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);
    private static readonly MetadataReference[] FrameworkReferences =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(static path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(IArchetype).Assembly.Location),
    ];

    internal static Assembly[] Load(params string[] sources)
    {
        var context = new AssemblyLoadContext(nameof(SchemaAssemblies));
        var references = new List<MetadataReference>(FrameworkReferences);
        var assemblies = new Assembly[sources.Length];
        for (var index = 0; index < sources.Length; index++)
        {
            var compilation = CSharpCompilation.Create(
                $"Schema{index}",
                [CSharpSyntaxTree.ParseText("using StarEcs;\n" + sources[index], ParseOptions)],
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
            CSharpGeneratorDriver.Create([new global::StarEcs.Generators.EcsGenerator().AsSourceGenerator()], parseOptions: ParseOptions)
                .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _);
            using var image = new MemoryStream();
            var emitted = generated.Emit(image);
            if (!emitted.Success)
            {
                var errors = emitted.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
                throw new InvalidOperationException("Schema source does not compile: " + string.Join(Environment.NewLine, errors));
            }

            references.Add(MetadataReference.CreateFromImage(image.ToArray()));
            image.Position = 0;
            assemblies[index] = context.LoadFromStream(image);
        }

        return assemblies;
    }

    /// <summary>Builds the schema of the compiled sources and returns the problems it reports, or fails when it reports none.</summary>
    internal static string BuildFailure(params string[] sources) =>
        Assert.ThrowsExactly<InvalidOperationException>(() => RuntimeSchema.Build(Load(sources))).Message;
}
