using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

[TestClass]
public sealed class ReviewBugReproductionsTest
{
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

        CollectionAssert.Contains(result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray(), "SECS005");
    }

    [TestMethod]
    public void Get_ThroughConstrainedIEntityWithTypedHandleLackingComponent_ReportsSecs005()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component] public struct Plain;
            [Component] public struct Fuel { public int V; }
            [WithComponent(typeof(Plain))] public struct Wall : IArchetype;
            public static class Access
            {
                private static ref T ReadGeneric<TEntity, T>(in TEntity entity) where TEntity : struct, IEntity where T : struct => ref entity.Get<T>();

                public static int Read<TWorld>(Entity<TWorld, Wall> wall) where TWorld : struct, IWorld => ReadGeneric<Entity<TWorld, Wall>, Fuel>(wall).V;
            }
            """);

        CollectionAssert.Contains(result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray(), "SECS005");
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

        CollectionAssert.Contains(result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray(), "SECS008");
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

        CollectionAssert.Contains(result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray(), "SECS014");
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

        CollectionAssert.Contains(result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id).ToArray(), "SECS014");
    }

    [TestMethod]
    public void Generate_ColumnarComponentWithReservedMethodName_EmitsNoConflictingViews()
    {
        var result = GeneratorTestHost.Run("""
            using StarEcs;
            namespace Game;
            [Component(Layout = ComponentLayout.Columns)]
            public partial struct Body
            {
                public double X;
                public void Ref() { }
            }
            """);

        GeneratorAssert.NoCompilationErrors(result);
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
        StringAssert.Contains(repeated.GetMessage(), "VectorizedQuery");

        var invalidWithout = result.AnalyzerDiagnostics.Single(static diagnostic => diagnostic.Id == "SECS014");
        StringAssert.Contains(invalidWithout.GetMessage(), "VectorizedQuery");
    }

    [TestMethod]
    public void SupportedDiagnostics_AllAnalyzerRuleIds_AreTrackedInAnalyzerReleasesUnshipped()
    {
        string unshippedPath = FindAnalyzerReleasesUnshippedPath();
        string content = File.ReadAllText(unshippedPath);

        foreach (var descriptor in new EcsAnalyzer().SupportedDiagnostics)
        {
            StringAssert.Contains(content, descriptor.Id);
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
