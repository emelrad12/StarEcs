using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    private const string UncommittedSpawnDiagnostic = "SECS023";

    /// <summary>
    /// A spawn is committed on every path that ends normally, or handed on to code that can commit it. Each body is tried with a direct and a buffered spawn:
    /// <c>SPAWN</c> stands for the call that opens it and <c>OPEN</c> for its type.
    /// </summary>
    [TestClass]
    public class SpawnCommits
    {
        [TestMethod]
        [DataRow("SPAWN.Commit();", DisplayName = "at once")]
        [DataRow("var ship = SPAWN; ship.Set(new Position()); ship.SetTag<Dead>(); ship.Commit();", DisplayName = "after writes")]
        [DataRow("var ship = SPAWN; if (flag) ship.SetTag<Dead>(); ship.Commit();", DisplayName = "after a branch")]
        [DataRow("var ship = SPAWN; if (flag) { ship.Commit(); return; } ship.SetTag<Dead>(); ship.Commit();", DisplayName = "on both paths")]
        [DataRow("var ship = SPAWN; if (flag) throw new InvalidOperationException(); ship.Commit();", DisplayName = "unless it throws")]
        [DataRow("for (var i = 0; i < 3; i++) { var ship = SPAWN; ship.Set(new Position { X = i }); ship.Commit(); }", DisplayName = "in a loop")]
        [DataRow("OPEN ship; if (flag) ship = SPAWN; else ship = SPAWN; ship.Commit();", DisplayName = "assigned on two paths")]
        [DataRow("var ship = flag ? SPAWN : SPAWN; ship.Commit();", DisplayName = "chosen by a condition")]
        [DataRow("OPEN ship; ship = flag ? SPAWN : SPAWN; ship.Commit();", DisplayName = "assigned by a condition")]
        [DataRow("while (true) { var ship = SPAWN; ship.Commit(); if (flag) break; }", DisplayName = "in a loop without an end")]
        [DataRow("var ship = SPAWN; try { ship.SetTag<Dead>(); ship.Commit(); } catch (InvalidOperationException) { }", DisplayName = "in a try block")]
        [DataRow("var ship = SPAWN; var copy = ship; ship = Open(); ship.Commit(); copy.Commit();", DisplayName = "overwritten with a copy left")]
        [DataRow("var ship = SPAWN; ship.Set(flag ? new Position() : default); ship.Commit();", DisplayName = "after a conditional write")]
        [DataRow("var ship = SPAWN; try { ship.SetTag<Dead>(); } finally { ship.Commit(); }", DisplayName = "in a finally block")]
        [DataRow("var ship = SPAWN; Finish(ship);", DisplayName = "passed on")]
        [DataRow("Finish(SPAWN);", DisplayName = "passed on at once")]
        [DataRow("var ship = SPAWN; var copy = ship; copy.Commit();", DisplayName = "through a copy")]
        [DataRow("Open().Commit();", DisplayName = "opened by another method")]
        [DataRow("Action spawn = () => { var ship = SPAWN; ship.Commit(); }; spawn();", DisplayName = "in a lambda")]
        public void Analyze_CommittedSpawn_ReportsNothing(string body)
        {
            foreach (var result in RunBoth(body))
            {
                GeneratorAssert.NoCompilationErrors(result);
                GeneratorAssert.NoStarEcsDiagnostics(result);
            }
        }

        [TestMethod]
        [DataRow("SPAWN;", DisplayName = "dropped")]
        [DataRow("_ = SPAWN;", DisplayName = "discarded")]
        [DataRow("SPAWN.Set(new Position());", DisplayName = "only written")]
        [DataRow("var ship = SPAWN; ship.Set(new Position()); ship.SetTag<Dead>();", DisplayName = "forgotten")]
        [DataRow("var ship = SPAWN; if (flag) return; ship.Commit();", DisplayName = "early return")]
        [DataRow("var ship = SPAWN; if (flag) ship.Commit();", DisplayName = "one branch")]
        [DataRow("for (var i = 0; i < 3; i++) { var ship = SPAWN; if (i == 1) continue; ship.Commit(); }", DisplayName = "skipped in a loop")]
        [DataRow("var ship = SPAWN; ship = Open(); ship.Commit();", DisplayName = "overwritten")]
        [DataRow("var ship = SPAWN; if (flag) { var copy = ship; copy.Commit(); } else { ship = Open(); ship.Commit(); }", DisplayName = "copied on one branch and overwritten on the other")]
        [DataRow("var ship = SPAWN; var copy = ship; ship = Open(); ship.Commit();", DisplayName = "copy left after original is overwritten")]
        [DataRow("var ship = SPAWN; try { ship.SetTag<Dead>(); } finally { if (flag) ship.Commit(); }", DisplayName = "conditionally committed in a finally block")]
        [DataRow("var ship = SPAWN; ship.Set(flag ? new Position() : default);", DisplayName = "after a conditional write")]
        [DataRow("var ship = SPAWN; var copy = ship; copy.SetTag<Dead>();", DisplayName = "copied")]
        [DataRow("var ship = Open(); ship.SetTag<Dead>();", DisplayName = "opened by another method")]
        [DataRow("Action spawn = () => { var ship = SPAWN; ship.SetTag<Dead>(); }; spawn();", DisplayName = "in a lambda")]
        [DataRow("Spawn(); void Spawn() { var ship = SPAWN; ship.SetTag<Dead>(); }", DisplayName = "in a local function")]
        public void Analyze_SpawnNotCommittedOnEveryPath_ReportsItOnce(string body)
        {
            foreach (var result in RunBoth(body))
            {
                GeneratorAssert.NoCompilationErrors(result);
                var diagnostic = Assert.ContainsSingle(result.AnalyzerDiagnostics);
                Assert.AreEqual(UncommittedSpawnDiagnostic, diagnostic.Id);
                Assert.Contains("is not committed on every path", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            }
        }

        [TestMethod]
        [DataRow("private readonly Entity _ship = Ecs.Spawn<MainWorld, Ship>().Entity;", DisplayName = "field initializer")]
        [DataRow("public Spawner() : this(Ecs.Spawn<MainWorld, Ship>().Entity) { } private Spawner(Entity ship) { }", DisplayName = "constructor initializer")]
        [DataRow("public Spawner() { var ship = Ecs.Spawn<MainWorld, Ship>(); }", DisplayName = "constructor")]
        [DataRow("public Entity Ship { get { var ship = Ecs.Spawn<MainWorld, Ship>(); return ship.Entity; } }", DisplayName = "property")]
        public void Analyze_SpawnNotCommittedOutsideAMethod_ReportsItOnce(string member)
        {
            var result = GeneratorTestHost.Run(Schema + "public sealed class Spawner { " + member + " }");

            GeneratorAssert.NoCompilationErrors(result);
            Assert.AreEqual(UncommittedSpawnDiagnostic, Assert.ContainsSingle(result.AnalyzerDiagnostics).Id);
        }

        [TestMethod]
        public void Analyze_TrackedCommit_ReportsNothing()
        {
            var result = RunBody("var ship = SPAWN; ship.Commit(out var pending); _ = pending;", "BufferedSpawn<MainWorld, Ship>", "Ecs.SpawnBuffered<MainWorld, Ship>()");

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        private const string Schema = """
            using System;
            using StarEcs;
            public struct MainWorld : IWorld;
            [Component] public struct Position { public float X; }
            [Tag] public struct Dead;
            [WithComponent(typeof(Position)), WithTag(typeof(Dead))] public struct Ship : IArchetype;

            """;

        private static GeneratorTestResult[] RunBoth(string body) =>
        [
            RunBody(body, "SpawnReservation<MainWorld, Ship>", "Ecs.Spawn<MainWorld, Ship>()"),
            RunBody(body, "BufferedSpawn<MainWorld, Ship>", "Ecs.SpawnBuffered<MainWorld, Ship>()"),
        ];

        private static GeneratorTestResult RunBody(string body, string type, string spawn) => GeneratorTestHost.Run(Schema + $$"""
            public static class Access
            {
                public static void Run(bool flag)
                {
                    {{body.Replace("SPAWN", spawn, StringComparison.Ordinal).Replace("OPEN", type, StringComparison.Ordinal)}}
                }

                private static {{type}} Open() => {{spawn}};

                private static void Finish({{type}} ship) => ship.Commit();
            }
            """);
    }
}
