using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>
    /// A <c>[VectorizedQuery(VectorSize = …)]</c> takes one <c>QueryBatch</c> and its components as spans; its ranges count pieces of that size, which the walk gets
    /// as slots (batched queries spec C1, C4, C9, D14; runtime weight hints spec C6, C7).
    /// </summary>
    [TestClass]
    public class Vectorized
    {
        private const string Schema = """
            using System;
            using StarEcs;
            namespace Game;
            [Component] public struct Position;
            [Component] public struct Velocity;
            [Component] public struct Unrelated;
            [WithComponent(typeof(Position), typeof(Velocity))] public struct Ship : IArchetype;
            [WithComponent(typeof(Position), typeof(Velocity))] public struct Wall : IArchetype;
            """;

        [TestMethod]
        public void Generate_SingleArchetypeVectorizedQuery_WalksPiecesAndPassesTypedBatchAndSpans()
        {
            var result = Run("[VectorizedQuery(typeof(Ship), VectorSize = 8)]",
                "QueryBatch<TWorld, Ship> batch, Span<Position> positions, ReadOnlySpan<Velocity> velocities, float deltaTime");

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            StringAssert.Contains(source, "global::StarEcs.GeneratedQuery.WalkBatches(");
            StringAssert.Contains(source, "start * 8,");
            StringAssert.Contains(source, "end * 8);");
            StringAssert.Contains(source, "public static int VectorSize => 8;");
            StringAssert.Contains(source, "global::StarEcs.GeneratedQuery.CreateBatch<TWorld, global::Game.Ship>(batch, _generations)");
            StringAssert.Contains(source, "new global::System.Span<global::Game.Position>(_component0, batch.FirstSlot, batch.Length)");
            StringAssert.Contains(source, "new global::System.ReadOnlySpan<global::Game.Velocity>(_component1, batch.FirstSlot, batch.Length)");
        }

        [TestMethod]
        [DataRow("[VectorizedQuery(typeof(Ship), typeof(Wall), VectorSize = 64)]", DisplayName = "named archetypes")]
        [DataRow("[VectorizedQuery(VectorSize = 32)]", DisplayName = "argument-free")]
        public void Generate_CrossArchetypeVectorizedQuery_PassesAWorldBatch(string attribute)
        {
            var result = Run(attribute, "QueryBatch<TWorld> batch, Span<Position> positions");

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, "global::StarEcs.GeneratedQuery.CreateBatch<TWorld>(batch, _generations, _archetypeId)");
        }

        [TestMethod]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8), IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", "QueryBatch<TWorld, Ship>", "global::Game.Ship",
            DisplayName = "one archetype")]
        [DataRow("[VectorizedQuery(typeof(Ship), typeof(Wall), VectorSize = 8), IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", "QueryBatch<TWorld>", "__StarEcsArchetype",
            DisplayName = "named archetypes")]
        [DataRow("[VectorizedQuery(VectorSize = 8), IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", "QueryBatch<TWorld>", "__StarEcsArchetype", DisplayName = "argument-free")]
        public void Generate_VectorizedQueryWithFilters_PassesRequiredAndExcludedTagWordsToTheBatchWalk(string attribute, string batch, string archetype)
        {
            var result = GeneratorTestHost.Run(Schema + $$"""

                [Tag] public struct Dead;
                [Tag] public struct Hidden;
                [ComponentGroup, PartOf(typeof(Ship), typeof(Wall)), WithTag(typeof(Dead), typeof(Hidden))] public struct Tags;

                public static partial class QuerySystem
                {
                    {{attribute}} private static void Move<TWorld>({{batch}} batch, Span<Position> positions) where TWorld : struct, IWorld { }
                }
                """);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            StringAssert.Contains(source, "global::StarEcs.GeneratedQuery.WalkBatches(");
            StringAssert.Contains(source, $"[global::StarEcs.GeneratedQuery.GetTagWords<TWorld, {archetype}, global::Game.Dead>()]");
            StringAssert.Contains(source, $"[global::StarEcs.GeneratedQuery.GetTagWords<TWorld, {archetype}, global::Game.Hidden>()]");
            StringAssert.Contains(source, "public static int VectorSize => 8;");
        }

        [TestMethod]
        public void Generate_VectorizedQueryWithoutWorldParameter_PassesThePlainBatchAndReadsNoGenerations()
        {
            var result = GeneratorTestHost.Run(Schema + """

                public static partial class QuerySystem
                {
                    [VectorizedQuery(typeof(Ship), VectorSize = 16)] private static void Move(QueryBatch batch, Span<Position> positions) { }
                }
                """);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, "global::StarEcs.GeneratedQuery.WalkBatches(");
            Assert.DoesNotContain("GetGenerations", result.GeneratedSource);
        }

        [TestMethod]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 3)]", "VectorSize must be a power of two from 1 to 256", DisplayName = "not a power of two")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 0)]", "VectorSize must be a power of two from 1 to 256", DisplayName = "zero")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 512)]", "VectorSize must be a power of two from 1 to 256", DisplayName = "too large")]
        public void Analyze_InvalidVectorSize_ReportsAnInvalidQueryAndGeneratesNothing(string attribute, string message)
        {
            var result = Run(attribute, "QueryBatch<TWorld, Ship> batch, Span<Position> positions");

            AssertSingleDiagnostic(result, "SECS006", message);
            Assert.IsEmpty(result.RunResult.GeneratedTrees);
        }

        [TestMethod]
        public void Analyze_VectorizedQueryWithoutVectorSize_ReportsAnInvalidQueryAndGeneratesNothing()
        {
            var result = Run("[VectorizedQuery(typeof(Ship))]", "QueryBatch<TWorld, Ship> batch, Span<Position> positions");

            AssertSingleDiagnostic(result, "SECS006", "a [VectorizedQuery] needs a VectorSize");
            Assert.IsEmpty(result.RunResult.GeneratedTrees);
        }

        [TestMethod]
        public void Analyze_QueryAndVectorizedQueryOnOneMethod_ReportsAnInvalidQueryAndGeneratesNothing()
        {
            var result = Run("[Query(typeof(Ship)), VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<TWorld, Ship> batch, Span<Position> positions");

            AssertSingleDiagnostic(result, "SECS006", "it may have [Query] or [VectorizedQuery], not both");
            Assert.IsEmpty(result.RunResult.GeneratedTrees);
        }

        [TestMethod]
        public void Analyze_VectorizedQueryWithoutQueryBatch_ReportsAnInvalidQuery()
        {
            var result = Run("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "Span<Position> positions");

            AssertSingleDiagnostic(result, "SECS006", "a vectorized query takes one QueryBatch parameter");
        }

        [TestMethod]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<TWorld, Ship> batch, ref Position position",
            "a vectorized query takes components as Span<T> or ReadOnlySpan<T>", DisplayName = "reference component")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<TWorld, Ship> batch, Entity<TWorld, Ship> entity, Span<Position> positions",
            "a vectorized query gets entity handles from its QueryBatch", DisplayName = "entity parameter")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<TWorld, Ship> first, QueryBatch<TWorld, Ship> second, Span<Position> positions",
            "a vectorized query takes one QueryBatch parameter", DisplayName = "repeated batch")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<TWorld> batch, Span<Position> positions",
            "the batch must be QueryBatch<TWorld, TArchetype> or QueryBatch for this query", DisplayName = "world batch on one archetype")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<TWorld, Wall> batch, Span<Position> positions",
            "the batch must be QueryBatch<TWorld, TArchetype> or QueryBatch for this query", DisplayName = "batch of another archetype")]
        [DataRow("[VectorizedQuery(typeof(Ship), typeof(Wall), VectorSize = 8)]", "QueryBatch<TWorld, Ship> batch, Span<Position> positions",
            "the batch must be QueryBatch<TWorld> or QueryBatch for a query that does not name exactly one archetype", DisplayName = "typed batch on two archetypes")]
        [DataRow("[Query(typeof(Ship))]", "Span<Position> positions",
            "span components need [VectorizedQuery]", DisplayName = "span on a per-entity query")]
        [DataRow("[Query(typeof(Ship))]", "QueryBatch<TWorld, Ship> batch, ref Position position",
            "a QueryBatch needs [VectorizedQuery]", DisplayName = "batch on a per-entity query")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<TWorld, Ship> batch, Span<Unrelated> unrelated",
            "component 'Game.Unrelated' does not belong to archetype 'Game.Ship'", DisplayName = "span of a component the archetype lacks")]
        public void Analyze_InvalidVectorizedParameter_ReportsAnInvalidQueryParameter(string attribute, string parameters, string message)
        {
            var result = Run(attribute, parameters);

            AssertSingleDiagnostic(result, "SECS008", message);
        }

        [TestMethod]
        public void Analyze_SameComponentAsTwoSpans_ReportsADuplicateComponent()
        {
            var result = Run("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<TWorld, Ship> batch, Span<Position> first, ReadOnlySpan<Position> second");

            AssertSingleDiagnostic(result, "SECS009", "Game.Position");
        }

        private static GeneratorTestResult Run(string attribute, string parameters) => GeneratorTestHost.Run(Schema + $$"""

            public static partial class QuerySystem
            {
                {{attribute}} private static void Move<TWorld>({{parameters}}) where TWorld : struct, IWorld { }
            }
            """);

        private static void AssertSingleDiagnostic(GeneratorTestResult result, string id, string message)
        {
            var diagnostics = result.Diagnostics.Where(static diagnostic => diagnostic.Id.StartsWith("SECS", StringComparison.Ordinal)).ToArray();
            Assert.HasCount(1, diagnostics, string.Join(Environment.NewLine, diagnostics.Select(static diagnostic => diagnostic.ToString())));
            Assert.AreEqual(id, diagnostics[0].Id);
            StringAssert.Contains(diagnostics[0].GetMessage(), message);
        }
    }
}
