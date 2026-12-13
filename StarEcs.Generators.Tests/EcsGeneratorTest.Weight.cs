using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>A query's <c>[Query(Weight = …)]</c> reaches its schedule call as a constant, and a query without it schedules as Medium (lock-free job completion spec C11).</summary>
    [TestClass]
    public class Weight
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
        [DataRow("[Query(typeof(Ship), Weight = JobWeightHint.Tiny)]", "global::StarEcs.Scheduling.JobWeightHint.Tiny", DisplayName = "one archetype, Tiny")]
        [DataRow("[Query(typeof(Ship), typeof(Wall), Weight = JobWeightHint.Huge)]", "global::StarEcs.Scheduling.JobWeightHint.Huge", DisplayName = "named archetypes, Huge")]
        [DataRow("[Query(Weight = JobWeightHint.Small)]", "global::StarEcs.Scheduling.JobWeightHint.Small", DisplayName = "argument-free, Small")]
        [DataRow("[Query(typeof(Ship))]", "global::StarEcs.Scheduling.JobWeightHint.Medium", DisplayName = "one archetype, no weight")]
        [DataRow("[Query]", "global::StarEcs.Scheduling.JobWeightHint.Medium", DisplayName = "argument-free, no weight")]
        public void Generate_QueryWeight_PassesTheHintToTheScheduleCall(string attribute, string weight)
        {
            var result = GeneratorTestHost.Run(Schema + $$"""

                public static partial class QuerySystem
                {
                    {{attribute}} private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
                }
                """);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, ", " + weight + ");");
        }
    }
}
