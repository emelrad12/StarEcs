using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

/// <summary>
/// The analyzer proves the access of a spawn reservation, a buffered spawn and an archetype validator's read-only view as it proves the typed handle's.
/// Every snippet declares <c>Game.Ship</c> with <c>Position</c>, the columnar <c>Body</c> and the tag <c>Dead</c>; <c>Velocity</c> and <c>Other</c> are
/// declared but belong to no archetype.
/// </summary>
public partial class EcsAnalyzerTest
{
    [TestClass]
    public class SpawnAccess
    {
        [TestMethod]
        [DataRow("var reservation = Ecs.Spawn<TWorld, Ship>(); reservation.Get<Position>().X = 1; reservation.Set(new Body()); _ = reservation.Read<Body>(); " +
            "reservation.SetTag<Dead>(); reservation.ClearTag<Dead>(); _ = reservation.HasTag<Dead>(); reservation.Commit();", DisplayName = "reservation")]
        [DataRow("var spawn = Ecs.SpawnBuffered<TWorld, Ship>(); spawn.Set(new Position()); spawn.Set<Body>(default); spawn.SetTag<Dead>(); spawn.Commit();",
            DisplayName = "buffered spawn")]
        public void Analyze_SpawnAccessTheArchetypeHas_ReportsNothing(string body)
        {
            var result = GeneratorTestHost.Run(SpawnSnippet(body));

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
        }

        [TestMethod]
        public void Analyze_ArchetypeValidatorReadingWhatTheArchetypeHas_ReportsNothing()
        {
            var result = GeneratorTestHost.Run(SpawnSnippet("", "_ = entity.Read<Position>(); _ = entity.Read<Body>(); _ = entity.HasTag<Dead>(); _ = entity.Has<Velocity>();"));

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
        }

        [TestMethod]
        [DataRow("var reservation = Ecs.Spawn<TWorld, Ship>(); reservation.Get<Velocity>().X = 1; reservation.Commit();", ComponentMembershipDiagnostic, DisplayName = "reservation Get")]
        [DataRow("var reservation = Ecs.Spawn<TWorld, Ship>(); reservation.Set(new Velocity()); reservation.Commit();", ComponentMembershipDiagnostic, DisplayName = "reservation inferred Set")]
        [DataRow("var reservation = Ecs.Spawn<TWorld, Ship>(); _ = reservation.HasTag<Other>(); reservation.Commit();", TagMembershipDiagnostic, DisplayName = "reservation HasTag")]
        [DataRow("var spawn = Ecs.SpawnBuffered<TWorld, Ship>(); spawn.Set(new Velocity()); spawn.Commit();", ComponentMembershipDiagnostic, DisplayName = "buffered inferred Set")]
        [DataRow("var spawn = Ecs.SpawnBuffered<TWorld, Ship>(); spawn.SetTag<Other>(); spawn.Commit();", TagMembershipDiagnostic, DisplayName = "buffered SetTag")]
        public void Analyze_SpawnAccessTheArchetypeLacks_ReportsMembership(string body, string diagnostic)
        {
            var result = GeneratorTestHost.Run(SpawnSnippet(body));

            Assert.AreEqual(diagnostic, result.AnalyzerDiagnostics.Single().Id);
        }

        [TestMethod]
        [DataRow("_ = entity.Read<Velocity>();", ComponentMembershipDiagnostic, DisplayName = "Read")]
        [DataRow("_ = entity.HasTag<Other>();", TagMembershipDiagnostic, DisplayName = "HasTag")]
        public void Analyze_ArchetypeValidatorReadingWhatTheArchetypeLacks_ReportsMembership(string validation, string diagnostic)
        {
            var result = GeneratorTestHost.Run(SpawnSnippet("", validation));

            Assert.AreEqual(diagnostic, result.AnalyzerDiagnostics.Single().Id);
        }

        [TestMethod]
        public void Analyze_ReservationGetOfAColumnarComponent_ReportsSecs018()
        {
            var result = GeneratorTestHost.Run(SpawnSnippet("var reservation = Ecs.Spawn<TWorld, Ship>(); _ = reservation.Get<Body>(); reservation.Commit();"));

            Assert.AreEqual("SECS018", result.AnalyzerDiagnostics.Single().Id);
        }

        private static string SpawnSnippet(string body, string validation = "") => $$"""
            using StarEcs;
            namespace Game;
            [Tag] public struct Dead;
            [Tag] public struct Other;
            [Component] public struct Position { public float X; }
            [Component] public struct Velocity { public float X; }
            [Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; }
            [WithComponent(typeof(Position), typeof(Body)), WithTag(typeof(Dead))]
            public struct Ship : IArchetype, IArchetypeValidator<Ship>
            {
                public static void Validate<TWorld>(ReadOnlyEntity<TWorld, Ship> entity, ValidationContext context) where TWorld : struct, IWorld
                {
                    {{validation}}
                }
            }

            public static class Access
            {
                public static void Run<TWorld>() where TWorld : struct, IWorld
                {
                    {{body}}
                }
            }
            """;
    }
}
