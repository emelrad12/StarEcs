using System.Globalization;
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

        Assert.AreSequenceEqual(["SECS005", "SECS006", "SECS008"], result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray(), SequenceOrder.InAnyOrder);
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
            Assert.Contains("it must not share its name with another query callback in this type", overload.GetMessage(CultureInfo.InvariantCulture));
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
        Assert.Contains("MoveQuery", result.GeneratedSource);
    }

    [TestMethod]
    public void Of_TypedHandleForArchetypeLackingColumnarComponent_ReportsSecs005()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; }
            [Component] public struct Plain;
            [WithComponent(typeof(Plain))] public struct Wall : IArchetype;
            public static class Access
            {
                public static double Read<TWorld>(Entity<TWorld, Wall> wall) where TWorld : struct, IWorld => Body.Of(wall).X;
            }
            """);

        Assert.Contains("SECS005", result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray());
    }

    [TestMethod]
    public void Analyze_ArgumentFreeQueryWithNonComponentStruct_ReportsInvalidQueryParameter()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component] public struct Plain;
            public struct UnmarkedStruct { public int V; }
            public static partial class QuerySystem
            {
                [Query]
                private static void Move<TWorld>(ref Plain plain, in UnmarkedStruct bad) where TWorld : struct, IWorld { }
            }
            """);

        Assert.Contains("SECS008", result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray());
    }

    [TestMethod]
    public void Analyze_ArgumentFreeQueryWithTagInWithout_ReportsInvalidWithout()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component] public struct Plain;
            [Tag] public struct Docked;
            public static partial class QuerySystem
            {
                [Query, Without(typeof(Docked))]
                private static void Move<TWorld>(ref Plain plain) where TWorld : struct, IWorld { }
            }
            """);

        Assert.Contains("SECS014", result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray());
    }

    [TestMethod]
    public void Analyze_StrayWithoutAttributeOnNonQueryMethod_ReportsInvalidWithout()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component] public struct Plain;
            public static class NotAQueryHolder
            {
                [Without(typeof(Plain))]
                private static void NotAQuery() { }
            }
            """);

        Assert.Contains("SECS014", result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray());
    }

    [TestMethod]
    public void Analyze_InvalidVectorizedQueryAttributes_NamesVectorizedQueryInsteadOfQuery()
    {
        var result = GeneratorTestHost.Run("""
            using System;
            using StarEcs;
            namespace Game;
            [Component] public struct Plain;
            [WithComponent(typeof(Plain))] public struct Wall : IArchetype;
            public static partial class QuerySystem
            {
                [VectorizedQuery(typeof(Wall), typeof(Wall), VectorSize = 8)]
                private static void Repeated<TWorld>(QueryBatch batch, Span<Plain> plains) where TWorld : struct, IWorld { }

                [VectorizedQuery(typeof(Wall), VectorSize = 8), Without(typeof(Plain))]
                private static void WithWithout<TWorld>(QueryBatch batch, Span<Plain> plains) where TWorld : struct, IWorld { }
            }
            """);

        var repeated = result.AnalyzerDiagnostics.Single(static diagnostic => diagnostic.Id == "SECS011");
        Assert.Contains("VectorizedQuery", repeated.GetMessage(CultureInfo.InvariantCulture));

        var invalidWithout = result.AnalyzerDiagnostics.Single(static diagnostic => diagnostic.Id == "SECS014");
        Assert.Contains("VectorizedQuery", invalidWithout.GetMessage(CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void SupportedDiagnostics_AllAnalyzerRuleIds_AreTrackedInAnalyzerReleasesUnshipped()
    {
        string unshippedPath = FindAnalyzerReleasesUnshippedPath();
        string content = File.ReadAllText(unshippedPath);

        foreach (var descriptor in new EcsAnalyzer().SupportedDiagnostics)
        {
            Assert.Contains(descriptor.Id, content);
        }
    }

    private static string FindAnalyzerReleasesUnshippedPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string direct = Path.Combine(dir.FullName, "StarEcs.Generators", "AnalyzerReleases.Unshipped.md");
            if (File.Exists(direct)) return direct;

            string nested = Path.Combine(dir.FullName, "StarEcs", "StarEcs.Generators", "AnalyzerReleases.Unshipped.md");
            if (File.Exists(nested)) return nested;
        }

        throw new FileNotFoundException("Could not locate StarEcs.Generators\\AnalyzerReleases.Unshipped.md from AppContext.BaseDirectory.");
    }
}
