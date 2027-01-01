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
                public sealed class Clock : Manager;
                internal sealed class Radar : Manager { private Radar() { } }
                internal sealed class Mover(Clock clock, Radar radar, Hooks hooks) : Manager
                {
                    public object[] Taken { get; } = [clock, radar, hooks];
                    [UpdatesIn(typeof(Moving))] private void Move(UpdateContext context) { }
                    [UpdatesIn(typeof(AfterMoving))] public void Finish(UpdateContext context) { }
                }
                public sealed class TwoConstructors : Manager
                {
                    public TwoConstructors(Clock clock) : this(clock, 1) { }
                    public TwoConstructors(Clock clock, int count) { }
                }
                public sealed class Launch : HostManager { public Launch(string name) { } }
                public sealed class Launched : Manager { public Launched(Launch launch) { } }
                public abstract class Shared(Clock clock, int count) : Manager { public Clock Clock => clock; public int Count => count; }
                public sealed class Sharing(Clock clock) : Shared(clock, 1);
                public sealed class NoManager { public NoManager(ManagerBag managers) => managers.Get<Clock>(); }
                """);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("public sealed class Mover : Manager { public Mover(object other) { } }", "Manager 'Mover' is invalid: it needs one constructor that takes only managers",
            DisplayName = "constructor taking an object")]
        [DataRow("public sealed class Mover : Manager { public Mover(ManagerBag managers) { } }", "it needs one constructor that takes only managers", DisplayName = "constructor taking the bag")]
        [DataRow("public sealed class Mover : Manager { public Mover(Clock clock, int count) { } }", "it needs one constructor that takes only managers",
            DisplayName = "constructor taking more")]
        [DataRow("public sealed class Mover : Manager { public Mover(in Clock clock) { } }", "it needs one constructor that takes only managers", DisplayName = "manager by reference")]
        [DataRow("public sealed class Mover : Manager { public Mover() { } public Mover(Clock clock) { } }", "it needs one constructor that takes only managers",
            DisplayName = "two constructors taking managers")]
        [DataRow("public sealed class Mover(object other) : Manager { public object Other => other; }", "it needs one constructor that takes only managers",
            DisplayName = "primary constructor taking an object")]
        [DataRow("public abstract class Mover : Manager { [UpdatesIn(typeof(Moving))] private void Move(UpdateContext context) { } }", "it must be a concrete, non-generic class",
            DisplayName = "abstract, with an update method")]
        [DataRow("public sealed class Mover<T> : Manager;", "it must be a concrete, non-generic class", DisplayName = "generic")]
        [DataRow("public sealed class Mover { [UpdatesIn(typeof(Moving))] private void Move(UpdateContext context) { } }", "it must derive from Manager", DisplayName = "update method in no manager")]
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
        public void Analyze_InvalidUpdateMethodShape_ReportsTheRule(string method) => AssertReported("public sealed class Mover : Manager { " + method + " }",
            InvalidUpdateMethodDiagnostic, "it must be an instance, non-generic, non-async void method that takes one UpdateContext");

        [TestMethod]
        [DataRow("typeof(NoStage)", "it updates in 'NoStage', which is not a stage", DisplayName = "class that is no stage")]
        [DataRow("typeof(int)", "it updates in 'int', which is not a stage", DisplayName = "int")]
        [DataRow("null!", "it updates in a null stage", DisplayName = "null")]
        public void Analyze_UpdateMethodInAWrongStage_ReportsTheRule(string stage, string rule) => AssertReported(
            "public sealed class Mover : Manager { [UpdatesIn(" + stage + ")] private void Move(UpdateContext context) { } }",
            InvalidUpdateMethodDiagnostic, rule);

        private static void AssertReported(string manager, string id, string message)
        {
            var result = Run(manager + """

                public sealed class Clock : Manager;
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
