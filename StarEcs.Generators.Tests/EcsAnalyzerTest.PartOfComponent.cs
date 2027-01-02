using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    /// <summary>An archetype provably has what is part of one of its components, although neither names the other.</summary>
    [TestClass]
    public class PartOfComponent
    {
        private const string Parts = """
            using StarEcs;
            [Component] public struct Hull;

            """;

        /// <summary>Code that reaches the component <c>Radar</c> and the tag <c>Marked</c> of a ship by its archetype.</summary>
        private const string Access = """

            public static class Access
            {
                public static bool Read<TWorld>(Entity<TWorld, Ship> ship) where TWorld : struct, IWorld { ref Radar radar = ref ship.Get<Radar>(); return ship.HasTag<Marked>(); }
            }
            """;

        private const string Extensions = "[Component, PartOf(typeof(Hull))] public struct Radar; [Tag, PartOf(typeof(Hull))] public struct Marked; ";

        [TestMethod]
        [DataRow(Extensions + "[WithComponent(typeof(Hull))] public struct Ship : IArchetype;", DisplayName = "of the archetype's component")]
        [DataRow(Extensions + "[ComponentGroup, WithComponent(typeof(Hull))] public struct Body; [WithGroup(typeof(Body))] public struct Ship : IArchetype;", DisplayName = "of a group's component")]
        [DataRow(Extensions + "public struct Ship : IArchetype; [ComponentGroup, PartOf(typeof(Ship)), WithComponent(typeof(Hull))] public struct Body;", DisplayName = "of a group that adds itself")]
        [DataRow(Extensions + "[Component, Needs(typeof(Hull))] public struct Bridge; [WithComponent(typeof(Bridge))] public struct Ship : IArchetype;", DisplayName = "of what a component needs")]
        [DataRow("public struct Ship : IArchetype; [Component, PartOf(typeof(Ship))] public struct Bridge; [Component, PartOf(typeof(Bridge))] public struct Radar; " +
            "[Tag, PartOf(typeof(Radar))] public struct Marked;", DisplayName = "of a component that adds itself")]
        [DataRow("[ComponentGroup, PartOf(typeof(Hull)), WithComponent(typeof(Radar)), WithTag(typeof(Marked))] public struct Sensors; [Component] public struct Radar; " +
            "[Tag] public struct Marked; [WithComponent(typeof(Hull))] public struct Ship : IArchetype;", DisplayName = "by a group")]
        public void Get_WhatIsPartOfAComponent_IsProven(string declarations)
        {
            var result = GeneratorTestHost.Run(Parts + declarations + Access);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        public void Get_WhatAModAddsToAComponentOfAnotherAssembly_IsProven()
        {
            var game = GeneratorTestHost.CompileReference("Game", "using StarEcs; namespace Game; [Component] public struct Hull;");
            var ships = GeneratorTestHost.CompileReference("Ships", "using StarEcs; namespace Ships; [WithComponent(typeof(Game.Hull))] public struct Ship : IArchetype;", game);
            var radars = GeneratorTestHost.CompileReference("Radars", "using StarEcs; namespace Radars; [Component, PartOf(typeof(Game.Hull))] public struct Radar;", game);

            var result = GeneratorTestHost.Run("""
                using StarEcs;
                public static class Access
                {
                    public static ref Radars.Radar Get<TWorld>(ref Entity<TWorld, Ships.Ship> entity) where TWorld : struct, IWorld => ref entity.Get<Radars.Radar>();
                }
                """, game, ships, radars);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        public void Get_WhatIsPartOfAComponentThatTheArchetypeLacks_IsNotProven()
        {
            var result = GeneratorTestHost.Run(Parts + Extensions + "public struct Ship : IArchetype;" + Access);

            Assert.AreSequenceEqual(["SECS005", "SECS015"], result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id), SequenceOrder.InAnyOrder);
        }

        /// <summary>It is no path by which a member reaches an archetype, so it repeats nothing.</summary>
        [TestMethod]
        [DataRow("[WithComponent(typeof(Hull), typeof(Radar))] public struct Ship : IArchetype;", "", DisplayName = "the archetype's own")]
        [DataRow("[WithComponent(typeof(Hull))] public struct Ship : IArchetype;", ", PartOf(typeof(Ship))", DisplayName = "its own [PartOf] naming the archetype")]
        [DataRow("[Component, Needs(typeof(Radar))] public struct Aimer; [WithComponent(typeof(Hull), typeof(Aimer))] public struct Ship : IArchetype;", "", DisplayName = "another component's need")]
        public void Analyze_ArchetypeThatHasTheExtension_ReportsNothing(string ship, string otherPath)
        {
            var result = GeneratorTestHost.Run(Parts + $"[Component, PartOf(typeof(Hull)){otherPath}] public struct Radar; " + ship);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }
    }
}
