using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    [TestClass]
    public class Incrementality
    {
        private const string Declarations = """
            using StarEcs;
            namespace Game;
            [Component] public struct Position;
            [WithComponent(typeof(Position))] public struct Ship : IArchetype;
            public static class Unrelated
            {
                public static int Value() => 1;
            }
            """;

        private const string Movement = """
            using StarEcs;
            namespace Game;
            public static partial class Movement
            {
                [Query(typeof(Ship))] private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
            }
            """;

        private const string Steering = """
            using StarEcs;
            namespace Game;
            public static partial class Steering
            {
                [Query(typeof(Ship))] private static void Turn<TWorld>(ref Position position) where TWorld : struct, IWorld { }
            }
            """;

        private readonly SyntaxTree _declarations = GeneratorTestHost.Parse(Declarations);
        private readonly SyntaxTree _movement = GeneratorTestHost.Parse(Movement);
        private readonly CSharpCompilation _compilation;
        private readonly GeneratorDriver _driver;

        public Incrementality(TestContext testContext)
        {
            TestContext = testContext;
            _compilation = GeneratorTestHost.Compile(_declarations, _movement, GeneratorTestHost.Parse(Steering));
            _driver = GeneratorTestHost.CreateTrackingDriver().RunGenerators(_compilation, TestContext.CancellationToken);
        }

        [TestMethod]
        public void Generate_RerunWithoutChanges_CachesEveryOutput() => OutputSteps.AssertAllCached(_driver.RunGenerators(_compilation.Clone(), TestContext.CancellationToken));

        [TestMethod]
        public void Generate_FileWithoutQueriesAdded_CachesEveryOutput() =>
            OutputSteps.AssertAllCached(_driver.RunGenerators(_compilation.AddSyntaxTrees(GeneratorTestHost.Parse("namespace Game; public static class Extra { }")), TestContext.CancellationToken));

        [TestMethod]
        public void Generate_NonQueryMethodBodyEdited_CachesEveryOutput()
        {
            var edited = _compilation.ReplaceSyntaxTree(_declarations, GeneratorTestHost.Parse(Declarations.Replace("=> 1;", "=> 2;")));

            OutputSteps.AssertAllCached(_driver.RunGenerators(edited, TestContext.CancellationToken));
        }

        [TestMethod]
        public void Generate_OneTypesQueryEdited_RegeneratesOnlyThatTypesFile()
        {
            var edited = Movement.Replace("ref Position position)", "ref Position position, int step)");

            var reasons = OutputSteps.ReadReasons(_driver.RunGenerators(_compilation.ReplaceSyntaxTree(_movement, GeneratorTestHost.Parse(edited)), TestContext.CancellationToken));

            Assert.AreEqual(IncrementalStepRunReason.Modified, OutputSteps.ReasonFor(reasons, "Game.Movement.Queries.g.cs"));
            Assert.AreEqual(IncrementalStepRunReason.Cached, OutputSteps.ReasonFor(reasons, "Game.Steering.Queries.g.cs"));
        }

        [TestMethod]
        public void Generate_Models_HoldNoCompilerObjects() => OutputSteps.AssertModelsHoldNoCompilerObjects(_driver);

        public TestContext TestContext { get; }
    }
}

/// <summary>Reads what the driver's tracking recorded for each source output and the generator values that fed it.</summary>
file static class OutputSteps
{
    private const string SourceOutput = "SourceOutput";

    internal static void AssertAllCached(GeneratorDriver driver)
    {
        var reasons = ReadSteps(driver).SelectMany(static step => step.Outputs).Select(static output => output.Reason).ToArray();
        Assert.IsNotEmpty(reasons, "The generator registered no source output.");
        Assert.IsTrue(reasons.All(static reason => reason == IncrementalStepRunReason.Cached), "Source outputs ran again: " + string.Join(", ", reasons));
    }

    /// <summary>The reason each generated file's output was produced or reused in the driver's last run, keyed by hint name.</summary>
    internal static Dictionary<string, IncrementalStepRunReason> ReadReasons(GeneratorDriver driver)
    {
        var reasons = new Dictionary<string, IncrementalStepRunReason>(StringComparer.Ordinal);
        foreach (var output in ReadSteps(driver).SelectMany(static step => step.Outputs))
        {
            foreach (var hintName in ReadHintNames(output.Value))
            {
                reasons.Add(hintName, output.Reason);
            }
        }

        return reasons;
    }

    internal static IncrementalStepRunReason ReasonFor(Dictionary<string, IncrementalStepRunReason> reasons, string hintName)
    {
        Assert.IsTrue(reasons.TryGetValue(hintName, out var reason), $"No output wrote {hintName}. Outputs: {string.Join(", ", reasons.Keys)}");
        return reason;
    }

    /// <summary>Walks upstream from every source output through the steps that produce generator-defined values, and checks each value's object graph.</summary>
    internal static void AssertModelsHoldNoCompilerObjects(GeneratorDriver driver)
    {
        var generator = typeof(EcsGenerator).Assembly;
        var visited = new HashSet<IncrementalGeneratorRunStep>();
        var pending = new Stack<IncrementalGeneratorRunStep>(ReadSteps(driver));
        var checkedSteps = 0;
        while (pending.TryPop(out var step))
        {
            foreach (var (source, _) in step.Inputs)
            {
                if (!visited.Add(source) || !source.Outputs.Any(output => IsGeneratorValue(output.Value?.GetType(), generator)))
                {
                    continue;
                }

                foreach (var output in source.Outputs)
                {
                    AssertHoldsNoCompilerObjects(output.Value, source.Name ?? "step", new HashSet<object>(ReferenceEqualityComparer.Instance));
                }

                checkedSteps++;
                pending.Push(source);
            }
        }

        Assert.AreNotEqual(0, checkedSteps, "No pipeline step produced a generator-defined value.");
    }

    private static ImmutableArray<IncrementalGeneratorRunStep> ReadSteps(GeneratorDriver driver) =>
        driver.GetRunResult().Results.Single().TrackedOutputSteps.TryGetValue(SourceOutput, out var steps) ? steps : [];

    // Roslyn records a source output's value as a tuple whose first item holds the output's generated sources, of an internal type with a HintName property.
    private static IEnumerable<string> ReadHintNames(object value) =>
        ((IEnumerable)((ITuple)value)[0]!).Cast<object>().Select(static source => (string)source.GetType().GetProperty("HintName")!.GetValue(source)!);

    private static bool IsGeneratorValue(Type? type, Assembly generator) => type is not null && (type.Assembly == generator ||
        type.IsArray && IsGeneratorValue(type.GetElementType(), generator) || type.IsGenericType && type.GetGenericArguments().Any(argument => IsGeneratorValue(argument, generator)));

    private static void AssertHoldsNoCompilerObjects(object? value, string path, HashSet<object> visited)
    {
        if (value is null || value is string || value.GetType().IsPrimitive || value.GetType().IsEnum)
        {
            return;
        }

        Assert.IsFalse(value is ISymbol or SyntaxNode or SyntaxTree or Location or SemanticModel or Compilation, $"{path} holds a {value.GetType().Name}.");
        if (!value.GetType().IsValueType && !visited.Add(value))
        {
            return;
        }

        if (value is Array array)
        {
            for (var index = 0; index < array.Length; index++)
            {
                AssertHoldsNoCompilerObjects(array.GetValue(index), $"{path}[{index}]", visited);
            }

            return;
        }

        foreach (var field in value.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            AssertHoldsNoCompilerObjects(field.GetValue(value), path + "." + field.Name, visited);
        }
    }
}
