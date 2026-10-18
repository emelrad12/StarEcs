using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

[TestClass]
public partial class EcsGeneratorTest
{
    [TestClass]
    public class Diagnostics
    {
        [TestMethod]
        public void Generate_InvalidQueriesAndGetAccess_ReportsNothing()
        {
            var result = GeneratorTestHost.Run(TestSources.InvalidDeclarations);

            Assert.IsEmpty(result.RunResult.Diagnostics, string.Join(Environment.NewLine, result.RunResult.Diagnostics.Select(static diagnostic => diagnostic.ToString())));
        }
    }

    [TestClass]
    public class Files
    {
        [TestMethod]
        public void Generate_QueriesInSeveralTypes_EmitsOneFileNamedAfterEachDeclaringType()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                [Component] public struct Position;
                namespace Game
                {
                    [WithComponent(typeof(Position))] public struct Ship : IArchetype;
                    public static partial class Movement
                    {
                        [Query(typeof(Ship))] private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
                    }

                    public static partial class Outer
                    {
                        [Query(typeof(Ship))] private static void Hold<TWorld>(ref Position position) where TWorld : struct, IWorld { }

                        public static partial class Inner
                        {
                            [Query(typeof(Ship))] private static void Turn<TWorld>(ref Position position) where TWorld : struct, IWorld { }
                        }
                    }
                }

                public static partial class Queries
                {
                    [Query(typeof(Game.Ship))] private static void Visit() { }
                }
                """);

            GeneratorAssert.NoCompilationErrors(result);
            CollectionAssert.AreEquivalent(
                new[] { "Game.Movement.Queries.g.cs", "Game.Outer.Queries.g.cs", "Game.Outer+Inner.Queries.g.cs", "Queries.Queries.g.cs" }, result.HintNames.ToArray());
        }

        [TestMethod]
        public void Generate_TypeNamesDifferingOnlyByCase_SuffixesTheLaterFileInOrdinalOrder()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                [Component] public struct Position;
                [WithComponent(typeof(Position))] public struct Ship : IArchetype;
                public static partial class mover
                {
                    [Query(typeof(Ship))] private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
                }

                public static partial class Mover
                {
                    [Query(typeof(Ship))] private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
                }
                """);

            GeneratorAssert.NoCompilationErrors(result);
            CollectionAssert.AreEquivalent(new[] { "Game.Mover.Queries.g.cs", "Game.mover_2.Queries.g.cs" }, result.HintNames.ToArray());
        }
    }

    [TestClass]
    public class StateNames
    {
        [TestMethod]
        public void Generate_SingleArchetypeQuery_NamesItsStateAfterTheCallback()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                [Component] public struct Position;
                [WithComponent(typeof(Position))] public struct Ship : IArchetype;
                public static partial class QuerySystem
                {
                    [Query(typeof(Ship))] private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
                }
                """);

            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, "private readonly struct __StarEcsMoveState<TWorld>");
            Assert.DoesNotContain("__StarEcsQueryState", result.GeneratedSource);
        }

        [TestMethod]
        [DataRow("[Query]", "__StarEcsMoveStateComponents", DisplayName = "argument-free components")]
        [DataRow("[Query]", "__StarEcsMoveStateWithout", DisplayName = "argument-free exclusions")]
        [DataRow("[Query(typeof(Ship), typeof(Wall))]", "__StarEcsMoveStateArchetypes", DisplayName = "several archetypes")]
        public void Generate_CrossArchetypeQuery_NamesItsStateAndTypeListsAfterTheCallback(string attribute, string typeList)
        {
            var result = GeneratorTestHost.Run($$"""
                using StarEcs;
                namespace Game;
                [Component] public struct Position;
                [WithComponent(typeof(Position))] public struct Ship : IArchetype;
                [WithComponent(typeof(Position))] public struct Wall : IArchetype;
                public static partial class QuerySystem
                {
                    {{attribute}}
                    private static void Move<TWorld>(AnyEntity<TWorld> entity, ref Position position) where TWorld : struct, IWorld { }
                }
                """);

            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, "private readonly struct __StarEcsMoveState<TWorld>");
            StringAssert.Contains(result.GeneratedSource, "private static readonly global::System.Type[] " + typeList + " =");
            Assert.DoesNotContain("__StarEcsQueryState", result.GeneratedSource);
        }
    }
}
