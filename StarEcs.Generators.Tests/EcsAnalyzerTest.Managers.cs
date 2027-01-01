using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    private const string InvalidManagerDiagnostic = "SECS026";
    private const string InvalidUpdateMethodDiagnostic = "SECS027";

    /// <summary>What the update runtime rejects about a manager when it is created, as far as one compilation shows it.</summary>
    [TestClass]
    public class Managers
    {
        [TestMethod]
        public void Analyze_ValidManagers_ReportsNothing()
        {
            var result = Run("""
                [IsManager] public sealed class Clock;
                [IsManager] internal sealed class Radar { private Radar() { } }
                [IsManager]
                internal sealed class Mover(Clock clock, Radar radar, Hooks hooks)
                {
                    public object[] Taken { get; } = [clock, radar, hooks];
                    [UpdatesIn(typeof(Moving))] private void Move(UpdateContext context) { }
                    [UpdatesIn(typeof(AfterMoving))] public void Finish(UpdateContext context) { }
                }
                [IsManager]
                public sealed class TwoConstructors
                {
                    public TwoConstructors(Clock clock) : this(clock, 1) { }
                    public TwoConstructors(Clock clock, int count) { }
                }
                [IsManager(FromHost = true)] public sealed class Launch { public Launch(string name) { } }
                [IsManager] public sealed class Launched { public Launched(Launch launch) { } }
                public sealed class NoManager { public NoManager(ManagerBag managers) => managers.Get<Clock>(); }
                """);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("[IsManager] public sealed class Mover { public Mover(object other) { } }", "Manager 'Mover' is invalid: it needs one constructor that takes only managers and Hooks",
            DisplayName = "constructor taking an object")]
        [DataRow("[IsManager] public sealed class Mover { public Mover(ManagerBag managers) { } }", "it needs one constructor that takes only managers and Hooks", DisplayName = "constructor taking the bag")]
        [DataRow("[IsManager] public sealed class Mover { public Mover(Clock clock, int count) { } }", "it needs one constructor that takes only managers and Hooks",
            DisplayName = "constructor taking more")]
        [DataRow("[IsManager] public sealed class Mover { public Mover(in Clock clock) { } }", "it needs one constructor that takes only managers and Hooks", DisplayName = "manager by reference")]
        [DataRow("[IsManager] public sealed class Mover { public Mover() { } public Mover(Clock clock) { } }", "it needs one constructor that takes only managers and Hooks",
            DisplayName = "two constructors taking managers")]
        [DataRow("[IsManager(FromHost = false)] public sealed class Mover { public Mover(object other) { } }", "it needs one constructor that takes only managers and Hooks",
            DisplayName = "not from the host")]
        [DataRow("[IsManager] public abstract class Mover;", "it must be a concrete, non-generic class", DisplayName = "abstract")]
        [DataRow("[IsManager] public static class Mover;", "it must be a concrete, non-generic class", DisplayName = "static")]
        [DataRow("[IsManager] public sealed class Mover<T>;", "it must be a concrete, non-generic class", DisplayName = "generic")]
        [DataRow("public sealed class Mover { [UpdatesIn(typeof(Moving))] private void Move(UpdateContext context) { } }", "it must be marked [IsManager]", DisplayName = "update method without the mark")]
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
        public void Analyze_InvalidUpdateMethodShape_ReportsTheRule(string method) => AssertReported("[IsManager] public sealed class Mover { " + method + " }",
            InvalidUpdateMethodDiagnostic, "it must be an instance, non-generic, non-async void method that takes one UpdateContext");

        [TestMethod]
        [DataRow("typeof(NoStage)", "it updates in 'NoStage', which is not a stage", DisplayName = "class that is no stage")]
        [DataRow("typeof(int)", "it updates in 'int', which is not a stage", DisplayName = "int")]
        [DataRow("null!", "it updates in a null stage", DisplayName = "null")]
        public void Analyze_UpdateMethodInAWrongStage_ReportsTheRule(string stage, string rule) => AssertReported(
            "[IsManager] public sealed class Mover { [UpdatesIn(" + stage + ")] private void Move(UpdateContext context) { } }",
            InvalidUpdateMethodDiagnostic, rule);

        private static void AssertReported(string manager, string id, string message)
        {
            var result = Run(manager + """

                [IsManager] public sealed class Clock;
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
