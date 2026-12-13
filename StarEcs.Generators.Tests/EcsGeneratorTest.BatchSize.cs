using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>
    /// A query's <c>[Query(BatchSize = …)]</c> is the unit it is scheduled and walked in, 256 when not set (batched queries spec C1, C2, D5). The walk gets each
    /// range as slots, the batch range times the batch size.
    /// </summary>
    [TestClass]
    public class BatchSize
    {
        private const string Schema = """
            using StarEcs;
            using StarEcs.Scheduling;
            namespace Game;
            [Component] public struct Position;
            [WithComponent(typeof(Position))] public struct Ship : IArchetype;
            [WithComponent(typeof(Position))] public struct Wall : IArchetype;
            """;

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", 256, DisplayName = "default")]
        [DataRow("[Query(typeof(Ship), BatchSize = 1)]", 1, DisplayName = "one")]
        [DataRow("[Query(typeof(Ship), BatchSize = 64, Weight = JobWeightHint.Huge)]", 64, DisplayName = "64 with a weight")]
        public void Generate_SingleArchetypeQuery_SchedulesItsBatchesAndWalksThemAsSlots(string attribute, int batchSize)
        {
            var result = GeneratorTestHost.Run(Snippet(attribute));

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, $"global::StarEcs.GeneratedQuery.GetBatchCount<__StarEcsWorld, global::Game.Ship>({batchSize});");
            StringAssert.Contains(result.GeneratedSource, $"__starEcsBatchCount, {batchSize}, global::StarEcs.Scheduling.JobWeightHint.");
            StringAssert.Contains(result.GeneratedSource, $"start * {batchSize},");
            StringAssert.Contains(result.GeneratedSource, $"end * {batchSize});");
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship), typeof(Wall), BatchSize = 8)]", "ScheduleNamed<", DisplayName = "named archetypes")]
        [DataRow("[Query(BatchSize = 8)]", "ScheduleMatching<", DisplayName = "argument-free")]
        public void Generate_CrossArchetypeQuery_PassesItsBatchSizeToTheScheduleCall(string attribute, string schedule)
        {
            var result = GeneratorTestHost.Run(Snippet(attribute));

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, schedule);
            StringAssert.Contains(result.GeneratedSource, ", 8, global::StarEcs.Scheduling.JobWeightHint.Medium);");
            StringAssert.Contains(result.GeneratedSource, "start * 8,");
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(3)]
        [DataRow(-4)]
        [DataRow(512)]
        public void Analyze_BatchSizeNotAPowerOfTwoFrom1To256_ReportsAnInvalidQueryAndGeneratesNothing(int batchSize)
        {
            var result = GeneratorTestHost.Run(Snippet($"[Query(typeof(Ship), BatchSize = {batchSize})]"));

            var diagnostic = result.Diagnostics.Single(static diagnostic => diagnostic.Id.StartsWith("SECS", StringComparison.Ordinal));
            Assert.AreEqual("SECS006", diagnostic.Id);
            StringAssert.Contains(diagnostic.GetMessage(), "BatchSize must be a power of two from 1 to 256");
            Assert.IsEmpty(result.RunResult.GeneratedTrees);
        }

        private static string Snippet(string attribute) => Schema + $$"""

            public static partial class QuerySystem
            {
                {{attribute}} private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
            }
            """;
    }
}
