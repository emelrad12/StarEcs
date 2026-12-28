using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    private const string DroppedHandleDiagnostic = "SECS024";
    private const string DirectChangeDiagnostic = "SECS025";

    /// <summary>Mistakes in what a query takes, in what its callback does, and in what its caller does with the job.</summary>
    [TestClass]
    public class Queries
    {
        [TestMethod]
        [DataRow("[Query(typeof(Ship))] private static void Move<TWorld>(ref Position position, Velocity velocity) where TWorld : struct, IWorld { }",
            "component 'Velocity' is taken by value, which would pass one value to every call; take it as in or ref", DisplayName = "named archetype")]
        [DataRow("[Query] private static void Move<TWorld>(ref Position position, Velocity velocity) where TWorld : struct, IWorld { }",
            "component 'Velocity' is taken by value, which would pass one value to every call; take it as in or ref", DisplayName = "argument-free")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)] private static void Move<TWorld>(QueryBatch batch, Span<Position> position, Velocity velocity) where TWorld : struct, IWorld { }",
            "component 'Velocity' is taken by value, which would pass one value to every call; take it as Span<Velocity> or ReadOnlySpan<Velocity>", DisplayName = "vectorized")]
        public void Analyze_ComponentTakenByValue_ReportsInvalidQueryParameter(string query, string rule)
        {
            var result = Run(query, "");

            var diagnostic = Assert.ContainsSingle(result.AnalyzerDiagnostics);
            Assert.AreEqual("SECS008", diagnostic.Id);
            Assert.Contains(rule, diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.DoesNotContain("MoveQuery", result.GeneratedSource);
        }

        [TestMethod]
        public void Analyze_ColumnarComponentTakenByValue_ReportsColumnarStructWay()
        {
            var result = Run("[Query] private static void Move<TWorld>(ref Position position, Body body) where TWorld : struct, IWorld { }", "");

            Assert.AreEqual("SECS018", Assert.ContainsSingle(result.AnalyzerDiagnostics).Id);
        }

        [TestMethod]
        [DataRow("float step", DisplayName = "number")]
        [DataRow("Settings settings", DisplayName = "unmarked struct")]
        [DataRow("Velocity[] velocities", DisplayName = "array of components")]
        public void Analyze_UniformTakenByValue_ReportsNothing(string parameter)
        {
            var result = Run($"[Query] private static void Move<TWorld>(ref Position position, {parameter}) where TWorld : struct, IWorld {{ }}", "");

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("FlyQuery<MainWorld>();", DisplayName = "statement")]
        [DataRow("Action fly = () => FlyQuery<MainWorld>();", DisplayName = "lambda without a result")]
        [DataRow("Wrapped();", DisplayName = "method returning a query's handle")]
        [DataRow("Ecs.ScheduleRange<MainWorld, Job>(default, 10, JobWeightHint.Tiny);", DisplayName = "the world's own range job")]
        [DataRow("Pilot? pilot = null; pilot?.SteerQuery<MainWorld>();", DisplayName = "conditional access")]
        public void Analyze_QueryHandleDropped_ReportsIt(string body)
        {
            var result = Run(Fly, body);

            GeneratorAssert.NoCompilationErrors(result);
            var diagnostic = Assert.ContainsSingle(result.AnalyzerDiagnostics);
            Assert.AreEqual(DroppedHandleDiagnostic, diagnostic.Id);
            Assert.Contains("nothing waits for its job", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("FlyQuery<MainWorld>().Complete();", DisplayName = "completed")]
        [DataRow("var fly = FlyQuery<MainWorld>(); fly.Complete();", DisplayName = "kept")]
        [DataRow("Func<JobHandle> fly = () => FlyQuery<MainWorld>();", DisplayName = "returned")]
        [DataRow("_ = FlyQuery<MainWorld>();", DisplayName = "discarded on purpose")]
        [DataRow("Scheduler.ParallelForAsync(0, 10, static _ => { });", DisplayName = "scheduler job")]
        public void Analyze_QueryHandleUsed_ReportsNothing(string body)
        {
            var result = Run(Fly, body);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("Ecs.Destroy(entity);", "Ecs.Destroy", "Ecs.DestroyBuffered", DisplayName = "destroy")]
        [DataRow("Ecs.Spawn<TWorld, Ship>().Commit();", "Ecs.Spawn", "Ecs.SpawnBuffered", DisplayName = "spawn")]
        [DataRow("Ecs.Spawn<MainWorld, Ship>().Commit();", "Ecs.Spawn", "Ecs.SpawnBuffered", DisplayName = "spawn in another world")]
        [DataRow("Action destroy = () => { if (entity.IsAlive) Ecs.Destroy(entity); }; destroy();", "Ecs.Destroy", "Ecs.DestroyBuffered", DisplayName = "destroy in a lambda")]
        [DataRow("Remove(); void Remove() => Ecs.Destroy(entity);", "Ecs.Destroy", "Ecs.DestroyBuffered", DisplayName = "destroy in a local function")]
        public void Analyze_DirectChangeInAQueryCallback_ReportsIt(string body, string change, string buffered)
        {
            var result = Run($"[Query] private static void Reap<TWorld>(Entity<TWorld> entity, ref Position position) where TWorld : struct, IWorld {{ {body} }}", "");

            GeneratorAssert.NoCompilationErrors(result);
            var diagnostic = Assert.ContainsSingle(result.AnalyzerDiagnostics);
            Assert.AreEqual(DirectChangeDiagnostic, diagnostic.Id);
            Assert.Contains(change, diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Contains(buffered, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        public void Analyze_DirectDestroyInAVectorizedQueryCallback_ReportsIt()
        {
            var result = Run("""
                [VectorizedQuery(typeof(Ship), VectorSize = 8)]
                private static void Reap<TWorld>(QueryBatch<TWorld, Ship> batch, Span<Position> position) where TWorld : struct, IWorld => Ecs.Destroy(batch.GetEntity(0));
                """, "");

            Assert.AreEqual(DirectChangeDiagnostic, Assert.ContainsSingle(result.AnalyzerDiagnostics).Id);
        }

        [TestMethod]
        public void Analyze_BufferedChangeInAQueryCallback_ReportsNothing()
        {
            var result = Run("""
                [Query] private static void Reap<TWorld>(Entity<TWorld> entity, ref Position position) where TWorld : struct, IWorld
                {
                    Ecs.DestroyBuffered(entity);
                    Ecs.SpawnBuffered<TWorld, Ship>().Commit();
                }
                """, "var ship = Ecs.Spawn<MainWorld, Ship>().Commit(); Ecs.Destroy(ship);");

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        private const string Fly = "[Query] private static void Fly<TWorld>(ref Position position) where TWorld : struct, IWorld { } private static JobHandle Wrapped() => FlyQuery<MainWorld>();";

        private static GeneratorTestResult Run(string query, string body) => GeneratorTestHost.Run($$"""
            #nullable enable
            using System;
            using StarEcs;
            using StarEcs.Scheduling;
            public struct MainWorld : IWorld;
            [Component] public struct Position { public float X; }
            [Component] public struct Velocity { public float X; }
            [Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; }
            public struct Settings { public float Drag; }
            public struct Job : IRangeJob { public void ExecuteRange(int start, int end) { } }
            [WithComponent(typeof(Position), typeof(Velocity))] public struct Ship : IArchetype;
            public partial class Pilot { [Query] private void Steer<TWorld>(ref Velocity velocity) where TWorld : struct, IWorld { } }
            public static partial class Flight
            {
                {{query}}
                public static void Run()
                {
                    {{body}}
                }
            }
            """);
    }
}
