using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

public partial class RuntimeSchemaTest
{
    /// <summary>What is part of a component comes to every archetype that has the component, as if the component needed it.</summary>
    [TestClass]
    public class PartOfComponent
    {
        private const string Parts = "[Component] public struct Hull; [Component] public struct Aim; [Component] public struct Ammo; [Tag] public struct Loaded; ";

        [TestMethod]
        [DataRow("[Component, PartOf(typeof(Hull))] public struct Radar;", "Radar", DisplayName = "component")]
        [DataRow("[Tag, PartOf(typeof(Hull))] public struct Marked;", "Marked", DisplayName = "tag")]
        [DataRow("[ComponentGroup, PartOf(typeof(Hull)), WithComponent(typeof(Aim), typeof(Ammo)), WithTag(typeof(Loaded))] public struct Shooting;", "Aim Ammo Loaded", DisplayName = "group")]
        [DataRow("[Component, PartOf(typeof(Hull)), Needs(typeof(Aim))] public struct Radar;", "Aim Radar", DisplayName = "with its own needs")]
        [DataRow("[Component, PartOf(typeof(Hull))] public struct Radar; [Component, PartOf(typeof(Radar))] public struct Dish;", "Dish Radar", DisplayName = "with what is part of it")]
        [DataRow("[Component, PartOf(typeof(Hull), typeof(Dish))] public struct Radar; [Component, PartOf(typeof(Radar))] public struct Dish;", "Dish Radar",
            DisplayName = "components that are part of each other")]
        [DataRow("[Component, PartOf(typeof(Hull))] public struct Radar; [Component, PartOf(typeof(Hull))] public struct Shield;", "Radar Shield", DisplayName = "several")]
        public void Build_ArchetypeWithAComponentThatIsExtended_GetsTheExtension(string extension, string added)
        {
            string[] expected = [.. added.Split(' ').Append("Hull").Order(StringComparer.Ordinal)];

            Assert.AreSequenceEqual(expected, MembersOfShip(extension + "[WithComponent(typeof(Hull))] public struct Ship : IArchetype;"), "named by the archetype");
            Assert.AreSequenceEqual(expected,
                MembersOfShip(extension + "[ComponentGroup, WithComponent(typeof(Hull))] public struct Body; [WithGroup(typeof(Body))] public struct Ship : IArchetype;"), "brought by a group");
            Assert.AreSequenceEqual(expected,
                MembersOfShip(extension + "[ComponentGroup, PartOf(typeof(Ship)), WithComponent(typeof(Hull))] public struct Body; public struct Ship : IArchetype;"), "brought by a [PartOf]");
            Assert.AreSequenceEqual(expected, MembersOfShip(extension + "[Component, Needs(typeof(Hull))] public struct Bridge; [WithComponent(typeof(Bridge))] public struct Ship : IArchetype;")
                .Except(["Bridge"]), "needed by another component");
        }

        /// <summary>It is no path by which a member reaches an archetype, so it repeats nothing.</summary>
        [TestMethod]
        [DataRow("[WithComponent(typeof(Hull), typeof(Radar))] public struct Ship : IArchetype;", "", DisplayName = "the archetype's own")]
        [DataRow("[WithComponent(typeof(Hull))] public struct Ship : IArchetype;", ", PartOf(typeof(Ship))", DisplayName = "its own [PartOf] naming the archetype")]
        [DataRow("[Component, Needs(typeof(Radar))] public struct Aimer; [WithComponent(typeof(Hull), typeof(Aimer))] public struct Ship : IArchetype;", "", DisplayName = "another component's need")]
        [DataRow("[WithComponent(typeof(Hull), typeof(Engine))] public struct Ship : IArchetype; [Component] public struct Engine;", ", PartOf(typeof(Engine))",
            DisplayName = "part of two of its components")]
        public void Build_ArchetypeThatHasTheExtension_KeepsItOnce(string ship, string otherPath)
        {
            string[] members = MembersOfShip($"[Component, PartOf(typeof(Hull)){otherPath}] public struct Radar; " + ship);

            Assert.AreSequenceEqual(["Hull", "Radar"], members.Except(["Aimer", "Engine"]));
        }

        [TestMethod]
        public void Build_ArchetypeWithoutTheComponent_GetsNothingThatIsPartOfIt() =>
            Assert.AreSequenceEqual(["Ammo"], MembersOfShip("[Component, PartOf(typeof(Hull))] public struct Radar; [WithComponent(typeof(Ammo))] public struct Ship : IArchetype;"));

        /// <summary>Neither mod references the other, so only the whole program can bring them together.</summary>
        [TestMethod]
        public void Build_ArchetypeOfOneModAndExtensionOfAnother_AreBroughtTogether()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load(
                "namespace Game; [Component] public struct Hull;",
                "namespace Shields; [Component] public struct Shield; [WithComponent(typeof(Game.Hull), typeof(Shield))] public struct ShieldedShip : IArchetype;",
                "namespace Radars; [Component, PartOf(typeof(Game.Hull))] public struct Radar;"));

            Assert.AreSequenceEqual(["Game.Hull", "Radars.Radar", "Shields.Shield"], schema.Archetypes.Single().Components.Select(component => component.FullName).ToArray());
        }

        [TestMethod]
        [DataRow("[Component, PartOf(typeof(Loaded))] public struct Radar;", "Component Radar is part of Loaded, which is neither an archetype in the schema nor a component.", DisplayName = "tag")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Aim))] public struct Body; [Component, PartOf(typeof(Body))] public struct Radar;",
            "Component Radar is part of Body, which is neither an archetype in the schema nor a component.", DisplayName = "group")]
        [DataRow("[Component, PartOf(typeof(Generic<int>))] public struct Radar; [Component] public struct Generic<T>;", "it and its containing types must be non-generic",
            DisplayName = "invalid component")]
        [DataRow("[Component, PartOf(typeof(Hull))] public ref struct Radar;", "Component Radar is invalid: it must not be a ref struct", DisplayName = "invalid extension")]
        public void Build_InvalidPartOfComponent_ReportsIt(string source, string problem) =>
            Assert.Contains(problem, SchemaAssemblies.BuildFailure(Parts + "[WithComponent(typeof(Hull))] public struct Ship : IArchetype; " + source));

        /// <summary>The names of the components and tags of the archetype <c>Ship</c>, in ordinal order.</summary>
        private static string[] MembersOfShip(string source)
        {
            ArchetypeDescriptor ship = RuntimeSchema.Build(SchemaAssemblies.Load(Parts + source)).Archetypes.Single();
            return [.. ship.Components.Concat(ship.Tags).Select(member => member.Name).Order(StringComparer.Ordinal)];
        }
    }
}
