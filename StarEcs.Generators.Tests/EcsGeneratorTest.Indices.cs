using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>
    /// A per-entity query's indices are slots, so the scheduler may cut its ranges at any entity; a vectorized query's are pieces of its vector size, which the
    /// walk gets as slots (runtime weight hints spec C7).
    /// </summary>
    [TestClass]
    public class Indices
    {
        private const string Schema = """
            using System;
            using StarEcs;
            using StarEcs.Scheduling;
            namespace Game;
            [Component] public struct Position;
            [WithComponent(typeof(Position))] public struct Ship : IArchetype;
            [WithComponent(typeof(Position))] public struct Wall : IArchetype;
            """;

        [TestMethod]
        public void Generate_SingleArchetypeQuery_SchedulesItsSlotsAndWalksThemAsTheRange()
        {
            var result = Run("[Query(typeof(Ship))]", "ref Position position");

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, "global::StarEcs.GeneratedQuery.GetIndexCount<__StarEcsWorld, global::Game.Ship>(1);");
            StringAssert.Contains(result.GeneratedSource, "__starEcsIndexCount, global::StarEcs.Scheduling.JobWeightHint.");
            StringAssert.Contains(result.GeneratedSource, "                start,");
            StringAssert.Contains(result.GeneratedSource, "                end);");
        }

        [TestMethod]
        public void Generate_SingleArchetypeVectorizedQuery_SchedulesItsPiecesAndWalksThemAsSlots()
        {
            var result = Run("[VectorizedQuery(typeof(Ship), VectorSize = 16)]", "QueryBatch batch, Span<Position> positions");

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, "global::StarEcs.GeneratedQuery.GetIndexCount<__StarEcsWorld, global::Game.Ship>(16);");
            StringAssert.Contains(result.GeneratedSource, "start * 16,");
            StringAssert.Contains(result.GeneratedSource, "end * 16);");
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship), typeof(Wall))]", "ref Position position", "ScheduleNamed<", 1, DisplayName = "named archetypes")]
        [DataRow("[Query]", "ref Position position", "ScheduleMatching<", 1, DisplayName = "argument-free")]
        [DataRow("[VectorizedQuery(typeof(Ship), typeof(Wall), VectorSize = 8)]", "QueryBatch batch, Span<Position> positions", "ScheduleNamed<", 8,
            DisplayName = "vectorized, named archetypes")]
        [DataRow("[VectorizedQuery(VectorSize = 8)]", "QueryBatch batch, Span<Position> positions", "ScheduleMatching<", 8, DisplayName = "vectorized, argument-free")]
        public void Generate_CrossArchetypeQuery_PassesTheSlotsPerIndexToTheScheduleCall(string attribute, string parameters, string schedule, int slotsPerIndex)
        {
            var result = Run(attribute, parameters);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, schedule);
            StringAssert.Contains(result.GeneratedSource, $", {slotsPerIndex}, global::StarEcs.Scheduling.JobWeightHint.Huge);");
        }

        private static GeneratorTestResult Run(string attribute, string parameters) => GeneratorTestHost.Run(Schema + $$"""

            public static partial class QuerySystem
            {
                {{attribute}} private static void Move<TWorld>({{parameters}}) where TWorld : struct, IWorld { }
            }
            """);
    }
}
