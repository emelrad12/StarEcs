using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

public partial class RuntimeSchemaTest
{
    [TestClass]
    public class Build
    {
        [TestMethod]
        public void Build_ComponentsOnSeveralArchetypes_GivesEachArchetypeItsComponentsInNameOrder()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("""
                namespace Game;
                public struct Ship : IArchetype;
                public struct Station : IArchetype;
                [Component, PartOf(typeof(Ship), typeof(Station))] public struct Position;
                [Component, PartOf(typeof(Ship))] public struct Fuel;
                [Component, PartOf(typeof(Station))] public struct Inventory { public string? Name; public int[]? Values; }
                """));

            Assert.AreSequenceEqual(["Game.Ship", "Game.Station"], schema.Archetypes.Select(archetype => archetype.Type.FullName).ToArray());
            Assert.AreSequenceEqual(["Game.Fuel", "Game.Position"], schema.Archetypes[0].Components.Select(component => component.FullName).ToArray());
            Assert.AreSequenceEqual(["Game.Inventory", "Game.Position"], schema.Archetypes[1].Components.Select(component => component.FullName).ToArray());
        }

        [TestMethod]
        [DataRow("public struct Zebra : IArchetype; public struct Alpha : IArchetype;", DisplayName = "zebra first")]
        [DataRow("public struct Alpha : IArchetype; public struct Zebra : IArchetype;", DisplayName = "alpha first")]
        public void Build_DeclarationOrder_GivesIdsInOrdinalNameOrder(string source)
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load(source));

            Assert.AreSequenceEqual(["Alpha", "Zebra"], schema.Archetypes.Select(archetype => archetype.Type.Name).ToArray());
            Assert.AreSequenceEqual([0, 1], schema.Archetypes.Select(archetype => archetype.Id).ToArray());
        }

        [TestMethod]
        [DataRow("public struct Generic<T> : IArchetype;", "Generic`1", "non-generic", DisplayName = "generic")]
        [DataRow("public ref struct StackOnly : IArchetype;", "StackOnly", "ref struct", DisplayName = "ref struct")]
        [DataRow("public class ReferenceType : IArchetype;", "ReferenceType", "must be a struct", DisplayName = "class")]
        [DataRow("public abstract class AbstractShip : IArchetype;", "AbstractShip", "must be a struct", DisplayName = "abstract class")]
        [DataRow("public interface IShip : IArchetype;", "IShip", "must be a struct", DisplayName = "interface")]
        [DataRow("public class Outer { private struct Ship : IArchetype; }", "Outer+Ship", "private", DisplayName = "private")]
        [DataRow("public class Outer { protected struct Ship : IArchetype; }", "Outer+Ship", "private", DisplayName = "protected")]
        [DataRow("public class Outer { private protected struct Ship : IArchetype; }", "Outer+Ship", "private", DisplayName = "private protected")]
        [DataRow("file struct Ship : IArchetype;", "Ship", "file-local", DisplayName = "file-local")]
        [DataRow("[Component] public struct Both : IArchetype;", "Both", "exactly one role marker", DisplayName = "also a component")]
        [DataRow("public struct Ship : IArchetype; [PartOf(typeof(Ship))] public struct Both : IArchetype;", "Both", "an archetype cannot carry [PartOf]", DisplayName = "part of another")]
        public void Build_InvalidArchetype_ReportsIt(string source, string type, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure(source);

            Assert.Contains(type, failure);
            Assert.Contains(rule, failure);
        }

        [TestMethod]
        [DataRow("[Component, PartOf(typeof(Ship))] public struct Generic<T>;", "Generic`1", "non-generic", DisplayName = "generic")]
        [DataRow("[Component, PartOf(typeof(Ship))] public ref struct StackOnly;", "StackOnly", "ref struct", DisplayName = "ref struct")]
        [DataRow("public class Outer { [Component, PartOf(typeof(Ship))] private struct Position; }", "Outer+Position", "private", DisplayName = "private")]
        public void Build_InvalidComponent_ReportsIt(string source, string type, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure("public struct Ship : IArchetype;\n" + source);

            Assert.Contains(type, failure);
            Assert.Contains(rule, failure);
        }

        [TestMethod]
        [DataRow("[Component, PartOf(typeof(NotAnArchetype))]", "neither an archetype in the schema nor a component", DisplayName = "non-archetype")]
        [DataRow("[Component, PartOf(null)]", "null archetype", DisplayName = "null list")]
        [DataRow("[Component, PartOf(typeof(Ship), null)]", "null archetype", DisplayName = "null entry")]
        [DataRow("[Component, PartOf]", "names no archetypes", DisplayName = "empty list")]
        [DataRow("[Component, PartOf(typeof(Ship), typeof(Ship))]", "more than once", DisplayName = "repeated in one attribute")]
        [DataRow("[Component, PartOf(typeof(Ship))][PartOf(typeof(Ship))]", "more than once", DisplayName = "repeated across attributes")]
        public void Build_InvalidPartOf_ReportsIt(string attribute, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure($"public struct Ship : IArchetype; public struct NotAnArchetype; {attribute} public struct Position;");

            Assert.Contains("Position", failure);
            Assert.Contains(rule, failure);
        }

        [TestMethod]
        public void Build_PartOfNamingAnArchetypeOutsideTheListedAssemblies_ReportsIt()
        {
            var assemblies = SchemaAssemblies.Load("namespace Core; public struct Ship : IArchetype;", "namespace Mod; [Component, PartOf(typeof(Core.Ship))] public struct Fuel;");

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => RuntimeSchema.Build([assemblies[1]]));
            Assert.Contains("Mod.Fuel", failure.Message);
            Assert.Contains("neither an archetype in the schema nor a component", failure.Message);
        }

        [TestMethod]
        public void Build_ArchetypesSharingAFullName_ReportsTheClash()
        {
            string failure = SchemaAssemblies.BuildFailure("namespace Game; public struct Ship : IArchetype;", "namespace Game; public struct Ship : IArchetype;");

            Assert.Contains("share the full name Game.Ship", failure);
        }

        [TestMethod]
        public void Build_ComponentsSharingAFullName_ReportsTheClash()
        {
            string failure = SchemaAssemblies.BuildFailure(
                "namespace Core { public struct Ship : IArchetype; } namespace Shared { [Component, PartOf(typeof(Core.Ship))] public struct Position; }",
                "namespace Other { public struct Boat : IArchetype; } namespace Shared { [Component, PartOf(typeof(Other.Boat))] public struct Position; }");

            Assert.Contains("share the full name Shared.Position", failure);
        }

        [TestMethod]
        public void Build_ArchetypeDeclaringComponentsAndNestedGroups_GetsEveryComponentOnce()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("""
                namespace Game;
                [Component] public struct Position;
                [Component] public struct Velocity;
                [Component] public struct Collider;
                [Component] public struct Health;
                [ComponentGroup, WithComponent(typeof(Position), typeof(Velocity))] public struct Moving;
                [ComponentGroup, WithGroup(typeof(Moving)), WithComponent(typeof(Collider))] public struct RigidBody;
                [WithGroup(typeof(RigidBody)), WithComponent(typeof(Health))] public struct Ship : IArchetype;
                [Component, PartOf(typeof(Ship))] public struct Cargo;
                """));

            Assert.AreSequenceEqual(["Game.Cargo", "Game.Collider", "Game.Health", "Game.Position", "Game.Velocity"],
                schema.Archetypes.Single().Components.Select(component => component.FullName).ToArray());
        }

        [TestMethod]
        public void Build_GroupFromAnUnlistedAssembly_ExpandsIt()
        {
            var assemblies = SchemaAssemblies.Load(
                "namespace Library; [Component] public struct Position; [ComponentGroup, WithComponent(typeof(Position))] public struct Body;",
                "namespace Game; [WithGroup(typeof(Library.Body))] public struct Ship : IArchetype;");

            RuntimeSchema schema = RuntimeSchema.Build([assemblies[1]]);

            Assert.AreSequenceEqual(["Library.Position"], schema.Archetypes.Single().Components.Select(component => component.FullName).ToArray());
        }

        [TestMethod]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Body; [WithGroup(typeof(Body)), WithComponent(typeof(Position))] public struct Ship : IArchetype;",
            DisplayName = "group and direct")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct A; [ComponentGroup, WithComponent(typeof(Position))] public struct B; " +
            "[WithGroup(typeof(A), typeof(B))] public struct Ship : IArchetype;",
            DisplayName = "two groups sharing")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Core; [ComponentGroup, WithGroup(typeof(Core))] public struct A; " +
            "[ComponentGroup, WithGroup(typeof(Core))] public struct B; [WithGroup(typeof(A), typeof(B))] public struct Ship : IArchetype;",
            DisplayName = "diamond")]
        [DataRow("[WithComponent(typeof(Position), typeof(Position))] public struct Ship : IArchetype;", DisplayName = "repeated in one attribute")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Body; [WithGroup(typeof(Body)), WithGroup(typeof(Body))] public struct Ship : IArchetype;",
            DisplayName = "group repeated")]
        [DataRow("[WithComponent(typeof(Cargo))] public struct Ship : IArchetype; [Component, PartOf(typeof(Ship))] public struct Cargo;", DisplayName = "direct and part of")]
        public void Build_ComponentReachingAnArchetypeTwice_ReportsEveryPath(string source)
        {
            string failure = SchemaAssemblies.BuildFailure("[Component] public struct Position;\n" + source);

            Assert.Contains("reaches archetype Ship more than once", failure);
        }

        [TestMethod]
        public void Build_ComponentReachingAnArchetypeThroughEveryKindOfPath_DescribesEachPath()
        {
            string failure = SchemaAssemblies.BuildFailure("""
                [Component, PartOf(typeof(Ship))] public struct Position;
                [ComponentGroup, WithComponent(typeof(Position))] public struct Core;
                [ComponentGroup, WithGroup(typeof(Core))] public struct Body;
                [ComponentGroup, PartOf(typeof(Ship)), WithComponent(typeof(Position))] public struct Extras;
                [WithComponent(typeof(Position)), WithGroup(typeof(Core), typeof(Body))] public struct Ship : IArchetype;
                """);

            Assert.Contains("Component Position reaches archetype Ship more than once: its own declaration; group Core; group Body via group Core; ", failure);
            Assert.Contains("; its [PartOf]", failure);
            Assert.Contains("; group Extras's [PartOf]", failure);
            Assert.DoesNotContain("via its own declaration", failure, failure);
        }

        [TestMethod]
        [DataRow("public struct Plain; [WithComponent(typeof(Plain))] public struct Ship : IArchetype;", "which is not marked [Component].", DisplayName = "unmarked component")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Body; [WithComponent(typeof(Body))] public struct Ship : IArchetype;", "which is not marked [Component].",
            DisplayName = "group named as a component")]
        [DataRow("[WithGroup(typeof(Position))] public struct Ship : IArchetype;", "not marked [ComponentGroup]", DisplayName = "component named as a group")]
        [DataRow("[ComponentGroup, Component, WithComponent(typeof(Position))] public struct Body;", "exactly one role marker", DisplayName = "group and component")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Body : IArchetype;", "exactly one role marker", DisplayName = "group and archetype")]
        [DataRow("[WithComponent(typeof(Position))] public struct Loose;", "only archetypes and groups", DisplayName = "contents without a role")]
        [DataRow("[ComponentGroup] public struct Empty; [WithGroup(typeof(Empty))] public struct Ship : IArchetype;", "names no components, tags or groups", DisplayName = "empty group")]
        [DataRow("[ComponentGroup] public struct Unused;", "names no components, tags or groups", DisplayName = "unused empty group")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Generic<T>;", "non-generic", DisplayName = "generic group")]
        [DataRow("[WithComponent] public struct Ship : IArchetype;", "names no components", DisplayName = "empty component list")]
        [DataRow("[WithGroup(null)] public struct Ship : IArchetype;", "null group", DisplayName = "null group list")]
        [DataRow("[WithComponent(typeof(Position), null)] public struct Ship : IArchetype;", "null component", DisplayName = "null component entry")]
        public void Build_InvalidDeclaration_ReportsIt(string source, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure("[Component] public struct Position;\n" + source);

            Assert.Contains(rule, failure);
        }

        [TestMethod]
        public void Build_ComponentWithPartOf_AddsItToEachNamedArchetype()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load(
                "namespace Game; public struct Ship : IArchetype; public struct Station : IArchetype;",
                "namespace Mod; [Component, PartOf(typeof(Game.Ship), typeof(Game.Station))] public struct Heat;"));

            Assert.AreSequenceEqual(["Mod.Heat", "Mod.Heat"], schema.Archetypes.SelectMany(archetype => archetype.Components).Select(component => component.FullName).ToArray());
        }

        [TestMethod]
        [DataRow("[PartOf(typeof(Ship))] public struct Cargo;", DisplayName = "part of an archetype")]
        [DataRow("[PartOf(typeof(Ship))] public struct Cargo; [WithComponent(typeof(Cargo))] public struct Station : IArchetype;", DisplayName = "also named by an archetype")]
        public void Build_PartOfWithoutARoleMarker_ReportsTheTypeAndAsksForComponent(string source)
        {
            string failure = SchemaAssemblies.BuildFailure("public struct Ship : IArchetype;\n" + source);

            Assert.Contains("Cargo", failure);
            Assert.Contains("[PartOf] needs a role marker: mark a component [Component]", failure);
            Assert.DoesNotContain("reaches archetype", failure, failure);
        }

        [TestMethod]
        public void Build_ModGroupNamingAnotherAssemblysArchetype_AddsItsExpandedComponents()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load(
                "namespace Game; public struct Ship : IArchetype;",
                """
                namespace Mod;
                [Component] public struct Fuel;
                [Component] public struct Shield;
                [ComponentGroup, WithComponent(typeof(Shield))] public struct Defences;
                [ComponentGroup, PartOf(typeof(Game.Ship)), WithGroup(typeof(Defences)), WithComponent(typeof(Fuel))] public struct ShipExtras;
                """));

            Assert.AreSequenceEqual(["Mod.Fuel", "Mod.Shield"], schema.Archetypes.Single().Components.Select(component => component.FullName).ToArray());
        }

        [TestMethod]
        [DataRow("[ComponentGroup, PartOf(typeof(Plain)), WithComponent(typeof(Position))] public struct Extras; public struct Plain;", "neither an archetype in the schema nor a component",
            DisplayName = "group naming a non-archetype")]
        [DataRow("[WithComponent(typeof(Position))] public struct Ship : IArchetype; [ComponentGroup, PartOf(typeof(Ship)), WithComponent(typeof(Position))] public struct Extras;",
            "reaches archetype Ship more than once", DisplayName = "mod group repeating a component")]
        [DataRow("public struct Ship : IArchetype; [ComponentGroup, PartOf] public struct Extras;", "names no archetypes", DisplayName = "group with an empty [PartOf]")]
        public void Build_InvalidGroupPartOf_ReportsIt(string source, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure("[Component] public struct Position;\n" + source);

            Assert.Contains(rule, failure);
        }

        [TestMethod]
        public void Build_GroupCycle_ReportsTheCycle()
        {
            string failure = SchemaAssemblies.BuildFailure("""
                [Component] public struct Position;
                [ComponentGroup, WithGroup(typeof(B)), WithComponent(typeof(Position))] public struct A;
                [ComponentGroup, WithGroup(typeof(A))] public struct B;
                [WithGroup(typeof(A))] public struct Ship : IArchetype;
                """);

            Assert.Contains("Component groups form a cycle: A -> B -> A", failure);
        }

        [TestMethod]
        public void Build_SeveralProblems_ReportsThemAllTogether()
        {
            string failure = SchemaAssemblies.BuildFailure("public struct Generic<T> : IArchetype; [Component, PartOf] public struct Position;");

            Assert.Contains("Generic`1", failure);
            Assert.Contains("names no archetypes", failure);
        }

        [TestMethod]
        [DataRow("public class ReferenceWorld : IWorld;", "ReferenceWorld", "must be a struct", DisplayName = "class")]
        [DataRow("public struct Generic<T> : IWorld;", "Generic`1", "non-generic", DisplayName = "generic")]
        [DataRow("public ref struct StackOnly : IWorld;", "StackOnly", "ref struct", DisplayName = "ref struct")]
        public void Build_InvalidWorld_ReportsIt(string source, string type, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure(source);

            Assert.Contains(type, failure);
            Assert.Contains(rule, failure);
        }

        [TestMethod]
        public void Build_WorldsSharingAFullName_ReportsTheClash()
        {
            string failure = SchemaAssemblies.BuildFailure("namespace Game; public struct Main : IWorld;", "namespace Game; public struct Main : IWorld;");

            Assert.Contains("share the full name Game.Main", failure);
        }

        [TestMethod]
        [DataRow("public struct Zebra : IWorld; public struct Alpha : IWorld;", DisplayName = "zebra first")]
        [DataRow("public struct Alpha : IWorld; public struct Zebra : IWorld;", DisplayName = "alpha first")]
        public void Build_WorldDeclarationOrder_GivesWorldIdsInOrdinalNameOrder(string source)
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load(source));

            Assert.AreSequenceEqual(["Alpha", "Zebra"], schema.Worlds.Select(world => world.Type.Name).ToArray());
            Assert.AreSequenceEqual([0, 1], schema.Worlds.Select(world => world.Id).ToArray());
        }

        [TestMethod]
        public void Build_PrivateNestedWorld_AcceptsIt()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("public class Outer { private readonly struct Hidden : IWorld; }"));

            Assert.AreEqual("Outer+Hidden", schema.Worlds.Single().Type.FullName);
        }
    }
}
