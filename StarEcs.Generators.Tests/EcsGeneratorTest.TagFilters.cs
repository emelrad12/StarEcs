using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>
    /// Every generated query walks the alive words through the runtime walk, passing the filter tags' words to it (entity tags spec C15, C20, P15). A query
    /// without filters emits no tag code, and the generation is read only for visited slots, when the callback takes the entity.
    /// </summary>
    [TestClass]
    public class TagFilters
    {
        private const string Schema = """
            using StarEcs;
            namespace Game;
            [Tag] public struct Dead;
            [Tag] public struct Hidden;
            [Component] public struct Position;
            [WithComponent(typeof(Position)), WithTag(typeof(Dead), typeof(Hidden))] public struct Ship : IArchetype;
            """;

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", DisplayName = "one archetype")]
        [DataRow("[Query]", DisplayName = "argument-free")]
        public void Generate_QueryWithoutTagFilters_EmitsNoTagCode(string attribute)
        {
            var result = GeneratorTestHost.Run(Snippet(attribute));

            GeneratorAssert.NoCompilationErrors(result);
            Assert.DoesNotContain("Tag", result.GeneratedSource);
        }

        [TestMethod]
        public void Generate_UnfilteredQuery_WalksTheAliveBits()
        {
            var result = GeneratorTestHost.Run(Snippet("[Query(typeof(Ship))]"));

            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, "global::StarEcs.GeneratedQuery.GetAliveWords<TWorld, global::Game.Ship>()");
            StringAssert.Contains(result.GeneratedSource, "global::StarEcs.GeneratedQuery.WalkSlots(");
            StringAssert.Contains(result.GeneratedSource, "global::StarEcs.GeneratedQuery.GetIndexCount<");
            Assert.DoesNotContain("for (var slot", result.GeneratedSource);
            Assert.DoesNotContain("GetGenerations", result.GeneratedSource);
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship)), IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", "global::Game.Ship", DisplayName = "one archetype")]
        [DataRow("[Query(typeof(Ship), typeof(Ship2)), IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", "__StarEcsArchetype", DisplayName = "named archetypes")]
        [DataRow("[Query, IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", "__StarEcsArchetype", DisplayName = "argument-free")]
        public void Generate_QueryWithFilters_PassesRequiredAndExcludedTagWordsToTheWalk(string attribute, string archetype)
        {
            var result = GeneratorTestHost.Run(Snippet(attribute));

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            StringAssert.Contains(source, $"[global::StarEcs.GeneratedQuery.GetTagWords<TWorld, {archetype}, global::Game.Dead>()]");
            StringAssert.Contains(source, $"[global::StarEcs.GeneratedQuery.GetTagWords<TWorld, {archetype}, global::Game.Hidden>()]");
            StringAssert.Contains(source, "global::StarEcs.GeneratedQuery.WalkSlots(");
        }

        [TestMethod]
        public void Generate_ArgumentFreeQueryWithFilters_PassesTheTagListsToMatching()
        {
            var result = GeneratorTestHost.Run(Snippet("[Query, IfTag(typeof(Dead))]"));

            StringAssert.Contains(result.GeneratedSource,
                "ScheduleMatching<__StarEcsWorld, __StarEcsMoveState<__StarEcsWorld>>(__starEcsState, \"Game.QuerySystem.Move\", __StarEcsMoveStateComponents, __StarEcsMoveStateWithout, " +
                "__StarEcsMoveStateIfTags, __StarEcsMoveStateIfNotTags, 1, global::StarEcs.Scheduling.JobWeightHint.Huge);");
        }

        [TestMethod]
        public void Generate_ArgumentFreeQueryWithoutFilters_PassesNoTagsToMatching()
        {
            var result = GeneratorTestHost.Run(Snippet("[Query]"));

            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, "__StarEcsMoveStateWithout, [], [], 1, global::StarEcs.Scheduling.JobWeightHint.Huge);");
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", "Entity<TWorld, Ship> entity, ", DisplayName = "one archetype")]
        [DataRow("[Query]", "Entity<TWorld> entity, ", DisplayName = "argument-free")]
        public void Generate_EntityParameter_ReadsTheGenerationOnlyForVisitedSlots(string attribute, string entity)
        {
            var result = GeneratorTestHost.Run(Snippet(attribute, entity));

            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            int visit = source.IndexOf("public void VisitWord(int first, ulong bits)", StringComparison.Ordinal);
            Assert.IsGreaterThan(-1, visit);
            var generation = "global::System.Threading.Volatile.Read(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref __starEcsGenerationRef, __starEcsIndex))";
            Assert.IsGreaterThan(visit, source.IndexOf(generation, StringComparison.Ordinal));
        }

        private static string Snippet(string attribute, string entity = "") => Schema + $$"""

            [WithComponent(typeof(Position)), WithTag(typeof(Dead), typeof(Hidden))] public struct Ship2 : IArchetype;
            public static partial class QuerySystem
            {
                {{attribute}} private static void Move<TWorld>({{entity}}ref Position position) where TWorld : struct, IWorld { }
            }
            """;
    }
}
