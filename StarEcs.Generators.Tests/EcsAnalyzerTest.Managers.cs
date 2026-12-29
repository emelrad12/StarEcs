using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    private const string InvalidManagerDiagnostic = "SECS026";
    private const string InvalidUpdateMethodDiagnostic = "SECS027";
    private const string UndeclaredManagerDiagnostic = "SECS028";

    /// <summary>What the update runtime rejects about a manager when it is created, as far as one compilation shows it.</summary>
    [TestClass]
    public class Managers
    {
        [TestMethod]
        public void Analyze_ValidManagers_ReportsNothing()
        {
            var result = Run("""
                [IsManager] public sealed class Clock { public Clock(ManagerBag managers) { } }
                [IsManager] internal sealed class Radar { private Radar(ManagerBag managers) { } }
                [IsManager, RequiresManager(typeof(Clock)), RequiresManager(typeof(Radar))]
                public sealed class Mover
                {
                    private readonly Clock _clock;
                    private readonly ManagerBag _managers;
                    public Mover(ManagerBag managers) { _clock = managers.Get<Clock>(); _managers = managers; _ = managers.Get<Radar>(); }
                    [UpdatesIn(typeof(Moving))] private void Move(UpdateContext context) => _ = _managers.Get<Other>();
                    [UpdatesIn(typeof(AfterMoving))] public void Finish(UpdateContext context) { }
                }
                [IsManager] public sealed class Other(ManagerBag managers) { public ManagerBag Managers { get; } = managers; }
                [IsManager, RequiresManager(typeof(Clock))] public sealed class Primary(ManagerBag managers) { public Clock Clock { get; } = managers.Get<Clock>(); }
                [IsManager] public sealed class Lazy { public Lazy(ManagerBag managers) => Get = () => managers.Get<Clock>(); public Func<Clock> Get { get; } }
                public sealed class NoManager { public NoManager(ManagerBag managers) => managers.Get<Clock>(); }
                """);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("[IsManager] public sealed class Mover;", "Manager 'Mover' is invalid: it needs a constructor that takes one ManagerBag", DisplayName = "no constructor")]
        [DataRow("[IsManager] public sealed class Mover { public Mover(object managers) { } }", "it needs a constructor that takes one ManagerBag", DisplayName = "constructor taking an object")]
        [DataRow("[IsManager] public sealed class Mover { public Mover(ManagerBag managers, int count) { } }", "it needs a constructor that takes one ManagerBag",
            DisplayName = "constructor taking more")]
        [DataRow("[IsManager] public abstract class Mover { protected Mover(ManagerBag managers) { } }", "it must be a concrete, non-generic class", DisplayName = "abstract")]
        [DataRow("[IsManager] public static class Mover;", "it must be a concrete, non-generic class", DisplayName = "static")]
        [DataRow("[IsManager] public sealed class Mover<T> { public Mover(ManagerBag managers) { } }", "it must be a concrete, non-generic class", DisplayName = "generic")]
        [DataRow("public sealed class Mover { public Mover(ManagerBag managers) { } [UpdatesIn(typeof(Moving))] private void Move(UpdateContext context) { } }", "it must be marked [IsManager]",
            DisplayName = "update method without the mark")]
        [DataRow("[RequiresManager(typeof(Clock))] public sealed class Mover { public Mover(ManagerBag managers) { } }", "it must be marked [IsManager]", DisplayName = "dependency without the mark")]
        public void Analyze_InvalidManager_ReportsTheRule(string manager, string rule) => AssertReported(manager, InvalidManagerDiagnostic, rule);

        [TestMethod]
        [DataRow("[UpdatesIn(typeof(Moving))] private int Move(UpdateContext context) => 0;", DisplayName = "result")]
        [DataRow("[UpdatesIn(typeof(Moving))] private static void Move(UpdateContext context) { }", DisplayName = "static")]
        [DataRow("[UpdatesIn(typeof(Moving))] private void Move() { }", DisplayName = "no context")]
        [DataRow("[UpdatesIn(typeof(Moving))] private void Move(UpdateContext context, int count) { }", DisplayName = "more parameters")]
        [DataRow("[UpdatesIn(typeof(Moving))] private void Move(in UpdateContext context) { }", DisplayName = "context by reference")]
        [DataRow("[UpdatesIn(typeof(Moving))] private void Move(object context) { }", DisplayName = "another parameter type")]
        [DataRow("[UpdatesIn(typeof(Moving))] private void Move<T>(UpdateContext context) { }", DisplayName = "generic")]
        [DataRow("[UpdatesIn(typeof(Moving))] private async void Move(UpdateContext context) => await System.Threading.Tasks.Task.Yield();", DisplayName = "async")]
        public void Analyze_InvalidUpdateMethodShape_ReportsTheRule(string method) => AssertReported("[IsManager] public sealed class Mover { public Mover(ManagerBag managers) { } " + method + " }",
            InvalidUpdateMethodDiagnostic, "it must be an instance, non-generic, non-async void method that takes one UpdateContext");

        [TestMethod]
        [DataRow("typeof(NoStage)", "it updates in 'NoStage', which is not a stage", DisplayName = "class that is no stage")]
        [DataRow("typeof(int)", "it updates in 'int', which is not a stage", DisplayName = "int")]
        [DataRow("null!", "it updates in a null stage", DisplayName = "null")]
        public void Analyze_UpdateMethodInAWrongStage_ReportsTheRule(string stage, string rule) => AssertReported(
            "[IsManager] public sealed class Mover { public Mover(ManagerBag managers) { } [UpdatesIn(" + stage + ")] private void Move(UpdateContext context) { } }",
            InvalidUpdateMethodDiagnostic, rule);

        [TestMethod]
        [DataRow("[IsManager] public sealed class Mover { public Mover(ManagerBag managers) => managers.Get<Clock>(); }", DisplayName = "no dependency")]
        [DataRow("[IsManager, RequiresManager(typeof(Radar))] public sealed class Mover { " +
            "public Mover(ManagerBag managers) { ArgumentNullException.ThrowIfNull(managers); _ = managers.Get<Clock>(); } }",
            DisplayName = "another dependency")]
        [DataRow("[IsManager] public sealed class Mover(ManagerBag managers) { public Clock Clock { get; } = managers.Get<Clock>(); }", DisplayName = "primary constructor, property")]
        [DataRow("[IsManager] public sealed class Mover(ManagerBag managers) { public readonly Clock Clock = managers.Get<Clock>(); }", DisplayName = "primary constructor, field")]
        public void Analyze_ConstructorGettingAnUndeclaredManager_ReportsIt(string manager) => AssertReported(manager, UndeclaredManagerDiagnostic,
            "Manager 'Mover' gets 'Clock' while it is constructed, but does not name it in [RequiresManager]");

        private static void AssertReported(string manager, string id, string message)
        {
            var result = Run(manager + """

                [IsManager] public sealed class Clock { public Clock(ManagerBag managers) { } }
                [IsManager] public sealed class Radar { public Radar(ManagerBag managers) { } }
                """);

            GeneratorAssert.NoCompilationErrors(result);
            var diagnostic = Assert.ContainsSingle(result.AnalyzerDiagnostics);
            Assert.AreEqual(id, diagnostic.Id);
            Assert.Contains(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        private static GeneratorTestResult Run(string managers) => GeneratorTestHost.Run("""
            using System;
            using StarEcs;
            [IsStage] public sealed class Moving;
            [IsStageThatUpdatesAfter(typeof(Moving))] public sealed class AfterMoving;
            public sealed class NoStage;

            """ + managers);
    }
}
