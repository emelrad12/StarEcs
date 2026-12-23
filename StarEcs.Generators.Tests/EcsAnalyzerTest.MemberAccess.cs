using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    /// <summary>What a typed handle may access. The runtime builds and validates the schema, so the generator emits no code for it and only membership is proven.</summary>
    [TestClass]
    public sealed class MemberAccess
    {
        private const string ComponentMembershipDiagnostic = "SECS005";
        private const string InvalidAttributeTargetDiagnostic = "CS0592";
        private const string UnsatisfiedConstraintDiagnostic = "CS0315";
        private const string GroupCycleDiagnostic = "SECS013";

        [TestMethod]
        public void Generator_SchemaDeclarations_EmitNoSourceAndCompile()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                public struct Ship : IArchetype;
                [Component, PartOf(typeof(Ship))] public struct Position { public float X; }
                """);

            AssertNoCompilationErrors(result);
            Assert.IsEmpty(result.RunResult.Diagnostics);
            Assert.IsTrue(string.IsNullOrEmpty(result.GeneratedSource), "The generator must not emit schema source.");
        }

        [TestMethod]
        public void Spawn_NonArchetypeTypeArgument_DoesNotCompile()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                public readonly struct World : IWorld;
                public static class Access
                {
                    public static void SpawnVector() => Ecs.Spawn<World, System.Numerics.Vector2>().Commit();
                }
                """);

            AssertHasDiagnostic(result, UnsatisfiedConstraintDiagnostic);
        }

        [TestMethod]
        public void PartOf_OnClass_ReportsInvalidAttributeTarget()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                public struct Ship : IArchetype;
                [Component, PartOf(typeof(Ship))] public class ReferenceType;
                """);

            AssertHasDiagnostic(result, InvalidAttributeTargetDiagnostic);
        }

        [TestMethod]
        public void Get_of_declared_component_compiles()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                public struct EntityWithComponent : IArchetype;
                [Component, PartOf(typeof(EntityWithComponent))] public struct Position;
                public static class Access
                {
                    public static ref Position Get<TWorld>(ref Entity<TWorld, EntityWithComponent> entity) where TWorld : struct, IWorld => ref entity.Get<Position>();
                }
                """);

            AssertNoCompilationErrors(result);
        }

        [TestMethod]
        public void Get_of_component_listed_with_other_archetypes_compiles()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                public struct Asteroid : IArchetype;
                public struct Ship : IArchetype;
                [Component, PartOf(typeof(Asteroid), typeof(Ship))] public struct Position;
                public static class Access
                {
                    public static ref Position Get<TWorld>(ref Entity<TWorld, Ship> entity) where TWorld : struct, IWorld => ref entity.Get<Position>();
                }
                """);

            AssertNoCompilationErrors(result);
            Assert.IsEmpty(result.RunResult.Diagnostics);
        }

        [TestMethod]
        [DataRow("[WithComponent(typeof(Position))] public struct Ship : IArchetype;", DisplayName = "archetype declaration")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Body; [WithGroup(typeof(Body))] public struct Ship : IArchetype;", DisplayName = "group")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Core; [ComponentGroup, WithGroup(typeof(Core))] public struct Body; " +
            "[WithGroup(typeof(Body))] public struct Ship : IArchetype;",
            DisplayName = "nested group")]
        [DataRow("public struct Ship : IArchetype; [ComponentGroup, PartOf(typeof(Ship)), WithComponent(typeof(Position))] public struct ShipParts;", DisplayName = "group naming the archetype")]
        public void Get_ComponentReachingTheArchetypeThroughDeclarations_Compiles(string declarations)
        {
            var result = GeneratorTestHost.Run($$"""
                using StarEcs;
                namespace Game;
                [Component] public struct Position;
                {{declarations}}
                public static class Access
                {
                    public static ref Position Get<TWorld>(ref Entity<TWorld, Ship> entity) where TWorld : struct, IWorld => ref entity.Get<Position>();
                }
                """);

            AssertNoCompilationErrors(result);
            Assert.IsEmpty(result.RunResult.Diagnostics);
        }

        [TestMethod]
        public void Get_ComponentFromAGroupInAReferencedAssembly_Compiles()
        {
            var library = GeneratorTestHost.CompileReference("Library", """
                using StarEcs;
                namespace Library;
                [Component] public struct Position;
                [ComponentGroup, WithComponent(typeof(Position))] public struct Body;
                """);

            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                [WithGroup(typeof(Library.Body))] public struct Ship : IArchetype;
                public static class Access
                {
                    public static ref Library.Position Get<TWorld>(ref Entity<TWorld, Ship> entity) where TWorld : struct, IWorld => ref entity.Get<Library.Position>();
                }
                """, library);

            AssertNoCompilationErrors(result);
            Assert.IsEmpty(result.RunResult.Diagnostics);
        }

        [TestMethod]
        [DataRow("[Component, PartOf(typeof(Game.Ship))] public struct Fuel;", DisplayName = "component naming the archetype")]
        [DataRow("[Component] public struct Fuel; [ComponentGroup, PartOf(typeof(Game.Ship)), WithComponent(typeof(Fuel))] public struct ShipFuel;", DisplayName = "group naming the archetype")]
        public void Get_ComponentAModAddsToAReferencedArchetype_Compiles(string modDeclarations)
        {
            var game = GeneratorTestHost.CompileReference("Game", "namespace Game; public struct Ship : StarEcs.IArchetype;");
            var mod = GeneratorTestHost.CompileReference("Mod", "using StarEcs; namespace Mod; " + modDeclarations, game);

            var result = GeneratorTestHost.Run("""
                using StarEcs;
                public static class Access
                {
                    public static ref Mod.Fuel Get<TWorld>(ref Entity<TWorld, Game.Ship> entity) where TWorld : struct, IWorld => ref entity.Get<Mod.Fuel>();
                }
                """, game, mod);

            AssertNoCompilationErrors(result);
            Assert.IsEmpty(result.RunResult.Diagnostics);
        }

        [TestMethod]
        public void Get_ArchetypeWhoseGroupsFormACycle_ReportsGroupCycle()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                [Component] public struct Position;
                [ComponentGroup, WithGroup(typeof(B)), WithComponent(typeof(Position))] public struct A;
                [ComponentGroup, WithGroup(typeof(A))] public struct B;
                [WithGroup(typeof(A))] public struct Ship : IArchetype;
                public static class Access
                {
                    public static ref Position Get<TWorld>(ref Entity<TWorld, Ship> entity) where TWorld : struct, IWorld => ref entity.Get<Position>();
                }
                """);

            AssertHasDiagnostic(result, GroupCycleDiagnostic);
        }

        [TestMethod]
        public void Get_of_non_member_reports_component_membership_diagnostic()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                public struct EntityWithComponent : IArchetype;
                public struct MissingComponent;
                public static class Access
                {
                    public static ref MissingComponent Get<TWorld>(ref Entity<TWorld, EntityWithComponent> entity) where TWorld : struct, IWorld => ref entity.Get<MissingComponent>();
                }
                """);

            AssertHasDiagnostic(result, ComponentMembershipDiagnostic);
        }

        [TestMethod]
        public void Get_with_unresolved_component_type_reports_component_membership_diagnostic()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                public struct EntityWithComponent : IArchetype;
                public static class Access
                {
                    public static ref TComponent Get<TWorld, TComponent>(ref Entity<TWorld, EntityWithComponent> entity) where TWorld : struct, IWorld where TComponent : struct =>
                        ref entity.Get<TComponent>();
                }
                """);

            AssertHasDiagnostic(result, ComponentMembershipDiagnostic);
        }

        [TestMethod]
        [DataRow("Position", false)]
        [DataRow("MissingComponent", true)]
        [DataRow("TComponent", true)]
        public void Get_method_group_validates_component_membership(string component, bool invalid)
        {
            var result = GeneratorTestHost.Run($$"""
                using StarEcs;
                namespace Game;
                public struct Ship : IArchetype;
                [Component, PartOf(typeof(Ship))] public struct Position;
                public struct MissingComponent;
                public delegate ref T Getter<T>();
                public static class Access
                {
                    public static Getter<{{component}}> Bind<TWorld, TComponent>(Entity<TWorld, Ship> entity) where TWorld : struct, IWorld where TComponent : struct => entity.Get<{{component}}>;
                }
                """);

            AssertNoCompilationErrors(result);
            if (invalid)
            {
                AssertHasDiagnostic(result, ComponentMembershipDiagnostic);
            }
            else
            {
                Assert.IsEmpty(result.RunResult.Diagnostics);
            }
        }

        [TestMethod]
        [DataRow("Position", false)]
        [DataRow("MissingComponent", true)]
        public void Conditional_Get_validates_component_membership(string component, bool invalid)
        {
            var result = GeneratorTestHost.Run($$"""
                using StarEcs;
                namespace Game;
                public struct Ship : IArchetype;
                [Component, PartOf(typeof(Ship))] public struct Position;
                public struct MissingComponent;
                public static class Access
                {
                    public static {{component}}? Read<TWorld>(Entity<TWorld, Ship>? entity) where TWorld : struct, IWorld => entity?.Get<{{component}}>();
                }
                """);

            AssertNoCompilationErrors(result);
            if (invalid)
            {
                AssertHasDiagnostic(result, ComponentMembershipDiagnostic);
            }
            else
            {
                Assert.IsEmpty(result.RunResult.Diagnostics);
            }
        }

        [TestMethod]
        [DataRow("entity.Set(new MissingComponent())", DisplayName = "inferred Set")]
        [DataRow("entity.Set<MissingComponent>(default)", DisplayName = "explicit Set")]
        [DataRow("_ = entity.Read<MissingComponent>()", DisplayName = "Read")]
        [DataRow("maybe?.Set(new MissingComponent())", DisplayName = "conditional Set")]
        public void SetAndRead_ComponentTheArchetypeLacks_ReportsComponentMembership(string access)
        {
            var result = GeneratorTestHost.Run(ValueAccessSource(access));

            AssertNoCompilationErrors(result);
            AssertHasDiagnostic(result, ComponentMembershipDiagnostic);
        }

        [TestMethod]
        [DataRow("entity.Set(new Position())", DisplayName = "inferred Set")]
        [DataRow("entity.Set<Position>(default)", DisplayName = "explicit Set")]
        [DataRow("_ = entity.Read<Position>()", DisplayName = "Read")]
        public void SetAndRead_ComponentOfTheArchetype_ReportsNothing(string access)
        {
            var result = GeneratorTestHost.Run(ValueAccessSource(access));

            AssertNoCompilationErrors(result);
            Assert.IsEmpty(result.RunResult.Diagnostics);
            Assert.IsFalse(result.AnalyzerDiagnostics.Any(), string.Join(", ", result.AnalyzerDiagnostics.Select(static diagnostic => diagnostic.Id)));
        }

        private static string ValueAccessSource(string access) => $$"""
            using StarEcs;
            namespace Game;
            public struct Ship : IArchetype;
            [Component, PartOf(typeof(Ship))] public struct Position;
            public struct MissingComponent;
            public static class Access
            {
                public static void Run<TWorld>(Entity<TWorld, Ship> entity, Entity<TWorld, Ship>? maybe) where TWorld : struct, IWorld
                {
                    {{access}};
                }
            }
            """;

        private static void AssertHasDiagnostic(GeneratorTestResult result, string diagnosticId)
        {
            var diagnostics = result.Diagnostics.ToArray();
            var match = diagnostics.FirstOrDefault(diagnostic => diagnostic.Id == diagnosticId);
            Assert.IsNotNull(match, $"Expected {diagnosticId}. Diagnostics were: {string.Join(", ", diagnostics.Select(static diagnostic => diagnostic.Id))}");
            Assert.IsTrue(match.Location.IsInSource, $"{diagnosticId} must point to the invalid source declaration.");
        }

        private static void AssertNoCompilationErrors(GeneratorTestResult result)
        {
            var errors = result.Compilation.GetDiagnostics().Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors.Select(static error => error.ToString())));
        }
    }
}
