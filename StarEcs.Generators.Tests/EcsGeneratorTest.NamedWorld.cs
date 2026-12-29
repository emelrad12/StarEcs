using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>A callback without a type parameter names its world in its entity handle or its batch, and the generated method then runs only in that world.</summary>
    [TestClass]
    public class NamedWorld
    {
        private const string Schema = """
            using System;
            using StarEcs;
            namespace Game;
            public readonly struct MainWorld : IWorld;
            public readonly struct OtherWorld : IWorld;
            [Component] public struct Position;
            [Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; }
            [Tag] public struct Dead;
            [Tag] public struct Hidden;
            [WithComponent(typeof(Position), typeof(Body)), WithTag(typeof(Dead), typeof(Hidden))] public partial struct Ship : IArchetype;
            [WithComponent(typeof(Position), typeof(Body)), WithTag(typeof(Dead), typeof(Hidden))] public partial struct Wall : IArchetype;
            """;

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", "Entity<MainWorld, Ship> ship, ref Position position", DisplayName = "typed handle")]
        [DataRow("[Query(typeof(Ship))]", "Entity<MainWorld, Ship> ship", DisplayName = "typed handle alone")]
        [DataRow("[Query]", "Entity<MainWorld> entity, ref Position position", DisplayName = "world handle, argument-free")]
        [DataRow("[Query(typeof(Ship), typeof(Wall))]", "Entity<MainWorld> entity, ref Position position", DisplayName = "world handle, several archetypes")]
        [DataRow("[Query(typeof(Ship)), IfTag(typeof(Dead)), IfNotTag(typeof(Hidden))]", "Entity<MainWorld, Ship> ship, Body.Ref body", DisplayName = "filters and columns")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<MainWorld, Ship> batch, Span<Position> positions", DisplayName = "typed batch")]
        [DataRow("[VectorizedQuery(VectorSize = 8)]", "QueryBatch<MainWorld> batch, Span<Position> positions", DisplayName = "world batch, argument-free")]
        [DataRow("[VectorizedQuery(typeof(Ship), typeof(Wall), VectorSize = 8), IfTag(typeof(Dead))]", "QueryBatch<MainWorld> batch, Body.Columns bodies",
            DisplayName = "world batch, several archetypes")]
        public void Generate_HandleNamesTheWorld_IsCalledWithoutAWorld(string attribute, string parameters)
        {
            var result = Run(attribute, "Move", parameters, "QuerySystem.MoveQuery().Complete()");

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        public void Generate_HandleNamesTheWorld_KeepsTheOtherArguments()
        {
            var result = Run("[Query(typeof(Ship))]", "Move", "float delta, Entity<MainWorld, Ship> ship, int step", "QuerySystem.MoveQuery(0.5f, 3).Complete()");

            GeneratorAssert.NoCompilationErrors(result);
        }

        [TestMethod]
        public void Generate_WorldIsPrivateToTheQuerysType_Compiles()
        {
            var result = GeneratorTestHost.Run(Schema + """

                public static partial class QuerySystem
                {
                    private readonly struct Hall : IWorld;
                    [Query(typeof(Ship))] private static void Move(Entity<Hall, Ship> ship) { }
                    public static void Call() => MoveQuery().Complete();
                }
                """);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("MainWorld", DisplayName = "the same world")]
        [DataRow("OtherWorld", DisplayName = "another world")]
        public void Generate_CallNamesAWorldToo_DoesNotCompile(string world)
        {
            var result = Run("[Query(typeof(Ship))]", "Move", "Entity<MainWorld, Ship> ship", $"QuerySystem.MoveQuery<{world}>().Complete()");

            var error = Assert.ContainsSingle(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error, result.Diagnostics);
            Assert.AreEqual("CS0308", error.Id);
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", "ref Position position", DisplayName = "per entity")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch batch, Span<Position> positions", DisplayName = "vectorized")]
        public void Generate_NothingNamesTheWorld_EachCallNamesIt(string attribute, string parameters)
        {
            var result = Run(attribute, "Move", parameters, "QuerySystem.MoveQuery<OtherWorld>().Complete()");

            GeneratorAssert.NoCompilationErrors(result);
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", "Entity<MainWorld, Ship> ship", DisplayName = "typed handle")]
        [DataRow("[Query]", "Entity<MainWorld> entity, ref Position position", DisplayName = "world handle")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<MainWorld, Ship> batch", DisplayName = "typed batch")]
        [DataRow("[VectorizedQuery(VectorSize = 8)]", "QueryBatch<MainWorld> batch, Span<Position> positions", DisplayName = "world batch")]
        public void Analyze_CallbackIsAlsoGenericOverTheWorld_SaysToDropTheTypeParameter(string attribute, string parameters)
        {
            var result = Run(attribute, "Move<TWorld>", parameters + ") where TWorld : struct, IWorld { } private static void Unused(", "0.ToString()");

            var diagnostic = Assert.ContainsSingle(static diagnostic => diagnostic.Id.StartsWith("SECS", StringComparison.Ordinal), result.Diagnostics);
            Assert.AreEqual("SECS008", diagnostic.Id);
            Assert.Contains("it names world 'Game.MainWorld', but the callback is generic over its world; drop the type parameter 'TWorld' or name it here",
                diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", "Entity<MainWorld, Wall> wall", "the optional entity must be a by-value", DisplayName = "handle of another archetype")]
        [DataRow("[Query(typeof(Ship))]", "in Entity<MainWorld, Ship> ship", "the optional entity must be a by-value", DisplayName = "handle by reference")]
        [DataRow("[Query]", "Entity<MainWorld> first, Entity<MainWorld> second, ref Position position", "the optional entity must be a by-value", DisplayName = "two handles")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch<MainWorld> batch", "the batch must be", DisplayName = "world batch on one archetype")]
        public void Analyze_HandleDoesNotFitTheQuery_ReportsAnInvalidQueryParameter(string attribute, string parameters, string message)
        {
            var result = Run(attribute, "Move", parameters, "0.ToString()");

            var diagnostic = Assert.ContainsSingle(static diagnostic => diagnostic.Id.StartsWith("SECS", StringComparison.Ordinal), result.Diagnostics);
            Assert.AreEqual("SECS008", diagnostic.Id);
            Assert.Contains(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        private static GeneratorTestResult Run(string attribute, string callback, string parameters, string call) => GeneratorTestHost.Run(Schema + $$"""

            public static partial class QuerySystem
            {
                {{attribute}} private static void {{callback}}({{parameters}}) { }
            }

            public static class Caller
            {
                public static void Call() => {{call}};
            }
            """);
    }
}
