using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    /// <summary>An archetype provably has what its components need, although it does not name it.</summary>
    [TestClass]
    public class Needs
    {
        private const string Parts = """
            using StarEcs;
            [Component] public struct Aim;
            [Component] public struct Ammo;
            [Tag] public struct Loaded;

            """;

        /// <summary>Code that reaches the component <c>Aim</c> and the tag <c>Loaded</c> of a ship by its archetype.</summary>
        private const string Access = """

            public static class Access
            {
                public static bool Read<TWorld>(Entity<TWorld, Ship> ship) where TWorld : struct, IWorld { ref Aim aim = ref ship.Get<Aim>(); return ship.HasTag<Loaded>(); }
            }
            """;

        [TestMethod]
        [DataRow("[Component, Needs(typeof(Aim), typeof(Loaded))] public struct Gun; [WithComponent(typeof(Gun))] public struct Ship : IArchetype;", DisplayName = "of the archetype's component")]
        [DataRow("[Component, Needs(typeof(Aim), typeof(Loaded))] public struct Gun; [ComponentGroup, WithComponent(typeof(Gun))] public struct Guns; " +
            "[WithGroup(typeof(Guns))] public struct Ship : IArchetype;", DisplayName = "of a group's component")]
        [DataRow("public struct Ship : IArchetype; [Component, PartOf(typeof(Ship)), Needs(typeof(Aim), typeof(Loaded))] public struct Gun;", DisplayName = "of a component that adds itself")]
        [DataRow("[Component, Needs(typeof(Shooting))] public struct Gun; [ComponentGroup, WithComponent(typeof(Aim)), WithTag(typeof(Loaded))] public struct Shooting; " +
            "[WithComponent(typeof(Gun))] public struct Ship : IArchetype;", DisplayName = "by a group")]
        [DataRow("[Component, Needs(typeof(Turret))] public struct Gun; [Component, Needs(typeof(Gun), typeof(Aim), typeof(Loaded))] public struct Turret; " +
            "[WithComponent(typeof(Gun))] public struct Ship : IArchetype;", DisplayName = "by what the component needs")]
        public void Get_WhatAComponentNeeds_IsProven(string declarations)
        {
            var result = GeneratorTestHost.Run(Parts + declarations + Access);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("[WithComponent(typeof(Library.Gun))] public struct Ship : StarEcs.IArchetype;", "", DisplayName = "named by the archetype")]
        [DataRow("public struct Ship : StarEcs.IArchetype;", "[StarEcs.Component, StarEcs.PartOf(typeof(Game.Ship)), StarEcs.Needs(typeof(Library.Gun))] public struct Turret;",
            DisplayName = "needed by a mod's component that adds itself")]
        public void Get_NeedsAcrossAssemblies_AreProven(string archetype, string extension)
        {
            var library = GeneratorTestHost.CompileReference("Library", "using StarEcs; namespace Library; [Component] public struct Aim; [Component, Needs(typeof(Aim))] public struct Gun;");
            var game = GeneratorTestHost.CompileReference("Game", "using StarEcs; namespace Game; " + archetype, library);
            var mod = GeneratorTestHost.CompileReference("Mod", "namespace Mod; public struct Marker; " + extension, library, game);

            var result = GeneratorTestHost.Run("""
                using StarEcs;
                public static class Access
                {
                    public static ref Library.Aim Get<TWorld>(ref Entity<TWorld, Game.Ship> entity) where TWorld : struct, IWorld => ref entity.Get<Library.Aim>();
                }
                """, library, game, mod);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        public void Get_WhatNoComponentOfTheArchetypeNeeds_IsNotProven()
        {
            var result = GeneratorTestHost.Run(Parts + "[Component, Needs(typeof(Aim), typeof(Loaded))] public struct Gun; [WithComponent(typeof(Ammo))] public struct Ship : IArchetype;" + Access);

            Assert.AreSequenceEqual(["SECS005", "SECS015"], result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id), SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void Get_NeededGroupInACycle_ReportsTheCycle()
        {
            var result = GeneratorTestHost.Run(Parts + """
                [Component, Needs(typeof(A))] public struct Gun;
                [ComponentGroup, WithGroup(typeof(B)), WithComponent(typeof(Aim)), WithTag(typeof(Loaded))] public struct A;
                [ComponentGroup, WithGroup(typeof(A))] public struct B;
                [WithComponent(typeof(Gun))] public struct Ship : IArchetype;
                """ + Access);

            Assert.Contains("SECS013", result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id));
        }

        /// <summary>A need is no path by which a member reaches an archetype, so it repeats nothing.</summary>
        [TestMethod]
        [DataRow("[WithComponent(typeof(Gun), typeof(Aim))] public struct Ship : IArchetype;", DisplayName = "the archetype's own")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Aim))] public struct Body; [WithComponent(typeof(Gun)), WithGroup(typeof(Body))] public struct Ship : IArchetype;", DisplayName = "a group's")]
        [DataRow("[Component, Needs(typeof(Aim))] public struct Laser; [WithComponent(typeof(Gun), typeof(Laser))] public struct Ship : IArchetype;", DisplayName = "another component's need")]
        public void Analyze_ArchetypeThatHasWhatIsNeeded_ReportsNothing(string declarations)
        {
            var result = GeneratorTestHost.Run(Parts + "[Component, Needs(typeof(Aim))] public struct Gun; " + declarations);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }
    }
}
