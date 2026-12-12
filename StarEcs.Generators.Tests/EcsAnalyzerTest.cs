using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

[TestClass]
public partial class EcsAnalyzerTest
{
    private const string OverloadDiagnostic = "SECS006";

    [TestMethod]
    public void Analyze_InvalidQueriesAndGetAccess_ReportsEachDiagnostic()
    {
        var result = GeneratorTestHost.Run(TestSources.InvalidDeclarations);

        CollectionAssert.AreEquivalent(new[] { "SECS005", "SECS006", "SECS008" }, result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray());
    }

    [TestMethod]
    public void Analyze_OverloadedQueryCallbacks_ReportsEachAndGeneratesNeither()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component] public struct Position;
            [WithComponent(typeof(Position))] public struct Ship : IArchetype;
            public static partial class QuerySystem
            {
                [Query(typeof(Ship))] private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
                [Query(typeof(Ship))] private static void Move<TWorld>(ref Position position, int step) where TWorld : struct, IWorld { }
            }
            """);

        var overloads = result.AnalyzerDiagnostics.Where(static diagnostic => diagnostic.Id == OverloadDiagnostic).ToArray();
        Assert.HasCount(2, overloads);
        foreach (var overload in overloads)
        {
            StringAssert.Contains(overload.GetMessage(), "it must not share its name with another query callback in this type");
            Assert.IsTrue(overload.Location.IsInSource, "The diagnostic must point at the overloaded callback.");
        }

        Assert.DoesNotContain("MoveQuery", result.GeneratedSource);
    }

    [TestMethod]
    public void Analyze_QuerySharingItsNameWithANonQueryMethod_GeneratesTheQuery()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component] public struct Position;
            [WithComponent(typeof(Position))] public struct Ship : IArchetype;
            public static partial class QuerySystem
            {
                [Query(typeof(Ship))] private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
                private static void Move(int value) { }
            }
            """);

        GeneratorAssert.NoStarEcsDiagnostics(result);
        GeneratorAssert.NoCompilationErrors(result);
        StringAssert.Contains(result.GeneratedSource, "MoveQuery");
    }
}
