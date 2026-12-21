using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>Every generated query job carries its source name, so the scheduler profiler shows <c>Type.Method</c> (scheduler profiler spec D4, P15).</summary>
    [TestClass]
    public class JobName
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
        [DataRow("[Query(typeof(Ship))]", DisplayName = "one archetype")]
        [DataRow("[Query(typeof(Ship), typeof(Wall))]", DisplayName = "named archetypes")]
        [DataRow("[Query]", DisplayName = "argument-free")]
        public void Generate_Query_NamesTheJobAfterTheDeclaringTypeAndMethod(string attribute)
        {
            var result = GeneratorTestHost.Run(Schema + $$"""

                public static partial class Outer
                {
                    public static partial class QuerySystem
                    {
                        {{attribute}} private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
                    }
                }
                """);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            StringAssert.Contains(result.GeneratedSource, "[global::StarEcs.Scheduling.JobName(\"QuerySystem.Move\")]");
        }
    }
}
