using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>
    /// Tag filters add a per-slot test resolved outside the loop, and nothing else; a query without filters emits exactly what it did before tags (entity
    /// tags spec P9, P10).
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
        [DataRow("[Query(typeof(Ship)), IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", DisplayName = "one archetype")]
        [DataRow("[Query(typeof(Ship), typeof(Ship2)), IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", DisplayName = "named archetypes")]
        [DataRow("[Query, IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", DisplayName = "argument-free")]
        public void Generate_QueryWithFilters_ResolvesTheFilterOutsideTheLoopAndTestsEachSlot(string attribute)
        {
            var result = GeneratorTestHost.Run(Snippet(attribute));

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            StringAssert.Contains(source, "__StarEcsMoveStateIfTags = new global::System.Type[] { typeof(global::Game.Dead) };");
            StringAssert.Contains(source, "__StarEcsMoveStateIfNotTags = new global::System.Type[] { typeof(global::Game.Hidden) };");
            Assert.IsLessThan(source.IndexOf("for (var slot", StringComparison.Ordinal), source.IndexOf("global::StarEcs.GeneratedQuery.GetTagFilter<", StringComparison.Ordinal));
            StringAssert.Contains(source, "if (!__starEcsTags.Matches(slot))");
        }

        [TestMethod]
        public void Generate_ArgumentFreeQueryWithFilters_PassesTheTagListsToMatching()
        {
            var result = GeneratorTestHost.Run(Snippet("[Query, IfTag(typeof(Dead))]"));

            StringAssert.Contains(result.GeneratedSource,
                "ScheduleMatching<__StarEcsWorld, __StarEcsMoveState<__StarEcsWorld>>(__starEcsState, \"Game.QuerySystem.Move\", __StarEcsMoveStateComponents, __StarEcsMoveStateWithout, " +
                "__StarEcsMoveStateIfTags, __StarEcsMoveStateIfNotTags);");
        }

        private static string Snippet(string attribute) => Schema + $$"""

            [WithComponent(typeof(Position)), WithTag(typeof(Dead), typeof(Hidden))] public struct Ship2 : IArchetype;
            public static partial class QuerySystem
            {
                {{attribute}} private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
            }
            """;
    }
}
