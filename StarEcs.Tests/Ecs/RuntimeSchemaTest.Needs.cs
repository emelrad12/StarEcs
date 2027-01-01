using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

public partial class RuntimeSchemaTest
{
    /// <summary>What a component needs fills the gaps of every archetype that has the component.</summary>
    [TestClass]
    public class Needs
    {
        private const string Parts = "[Component] public struct Aim; [Component] public struct Ammo; [Tag] public struct Loaded; ";

        [TestMethod]
        [DataRow("typeof(Aim)", "", "Aim", DisplayName = "component")]
        [DataRow("typeof(Loaded)", "", "Loaded", DisplayName = "tag")]
        [DataRow("typeof(Shooting)", "[ComponentGroup, WithComponent(typeof(Aim), typeof(Ammo)), WithTag(typeof(Loaded))] public struct Shooting;", "Aim Ammo Loaded", DisplayName = "group")]
        [DataRow("typeof(Outer)", "[ComponentGroup, WithGroup(typeof(Inner))] public struct Outer; [ComponentGroup, WithComponent(typeof(Aim))] public struct Inner;", "Aim",
            DisplayName = "nested group")]
        [DataRow("typeof(Aim), typeof(Loaded)", "", "Aim Loaded", DisplayName = "several")]
        [DataRow("typeof(Turret)", "[Component, Needs(typeof(Aim))] public struct Turret;", "Aim Turret", DisplayName = "need of a need")]
        [DataRow("typeof(Turret)", "[Component, Needs(typeof(Gun), typeof(Aim))] public struct Turret;", "Aim Turret", DisplayName = "components that need each other")]
        [DataRow("typeof(Armed)", "[ComponentGroup, WithComponent(typeof(Turret))] public struct Armed; [Component, Needs(typeof(Aim))] public struct Turret;", "Aim Turret",
            DisplayName = "need of a group's component")]
        [DataRow("typeof(Aim), typeof(Gun)", "", "Aim", DisplayName = "itself")]
        public void Build_ArchetypeWithoutWhatItsComponentNeeds_GetsIt(string needs, string others, string added)
        {
            string[] expected = [.. added.Split(' ').Append("Gun").Order(StringComparer.Ordinal)];
            string gun = $"[Component, Needs({needs})] public struct Gun; {others} ";

            Assert.AreSequenceEqual(expected, MembersOfShip(gun + "[WithComponent(typeof(Gun))] public struct Ship : IArchetype;"), "named by the archetype");
            Assert.AreSequenceEqual(expected, MembersOfShip(gun + "[ComponentGroup, WithComponent(typeof(Gun))] public struct Guns; [WithGroup(typeof(Guns))] public struct Ship : IArchetype;"),
                "brought by a group");
            Assert.AreSequenceEqual(expected, MembersOfShip($"public struct Ship : IArchetype; [Component, PartOf(typeof(Ship)), Needs({needs})] public struct Gun; {others}"), "adding itself");
        }

        /// <summary>A need is no path by which a member reaches an archetype, so it repeats nothing.</summary>
        [TestMethod]
        [DataRow("[WithComponent(typeof(Gun), typeof(Aim)), WithTag(typeof(Loaded))] public struct Ship : IArchetype;", DisplayName = "the archetype's own")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Aim)), WithTag(typeof(Loaded))] public struct Body; [WithComponent(typeof(Gun)), WithGroup(typeof(Body))] public struct Ship : IArchetype;",
            DisplayName = "a group's")]
        [DataRow("[WithComponent(typeof(Gun))] public struct Ship : IArchetype; [ComponentGroup, PartOf(typeof(Ship)), WithComponent(typeof(Aim))] public struct Extras;",
            DisplayName = "a group that adds itself")]
        [DataRow("[Component, Needs(typeof(Aim), typeof(Loaded))] public struct Laser; [WithComponent(typeof(Gun), typeof(Laser))] public struct Ship : IArchetype;",
            DisplayName = "another component's need")]
        public void Build_ArchetypeThatHasWhatIsNeeded_KeepsItOnce(string ship)
        {
            string[] members = MembersOfShip("[Component, Needs(typeof(Aim), typeof(Loaded))] public struct Gun; " + ship);

            Assert.AreSequenceEqual(["Aim", "Gun", "Loaded"], members.Except(["Laser"]));
        }

        [TestMethod]
        public void Build_ArchetypeWithoutTheComponent_GetsNothingOfWhatItNeeds() =>
            Assert.AreSequenceEqual(["Ammo"], MembersOfShip("[Component, Needs(typeof(Aim))] public struct Gun; [WithComponent(typeof(Ammo))] public struct Ship : IArchetype;"));

        [TestMethod]
        public void Build_ComponentOfAnUnlistedAssembly_BringsWhatItNeeds()
        {
            var assemblies = SchemaAssemblies.Load(
                "namespace Library; [Component] public struct Aim; [Component, Needs(typeof(Aim))] public struct Gun;",
                "namespace Game; [WithComponent(typeof(Library.Gun))] public struct Ship : IArchetype;");

            RuntimeSchema schema = RuntimeSchema.Build([assemblies[1]]);

            Assert.AreSequenceEqual(["Library.Aim", "Library.Gun"], schema.Archetypes.Single().Components.Select(component => component.FullName).ToArray());
        }

        [TestMethod]
        [DataRow("[Component, Needs(typeof(Plain))] public struct Gun;", "Component Gun's [Needs] names Plain, which is not marked [Component], [ComponentGroup] or [Tag].",
            DisplayName = "unmarked struct")]
        [DataRow("[Component, Needs(typeof(string))] public struct Gun;", "Component Gun's [Needs] names System.String, which is not marked", DisplayName = "class")]
        [DataRow("[Component, Needs(typeof(Boat))] public struct Gun;", "Component Gun's [Needs] names Boat, which is not marked", DisplayName = "archetype")]
        [DataRow("[Component, Needs] public struct Gun;", "Component Gun has a [Needs] that names no members.", DisplayName = "empty list")]
        [DataRow("[Component, Needs(null)] public struct Gun;", "Component Gun has a [Needs] that names a null member.", DisplayName = "null list")]
        [DataRow("[Component, Needs(typeof(Aim), null)] public struct Gun;", "Component Gun has a [Needs] that names a null member.", DisplayName = "null entry")]
        [DataRow("[Component, Needs(typeof(Generic<int>))] public struct Gun; [Component] public struct Generic<T>;", "it and its containing types must be non-generic",
            DisplayName = "invalid component")]
        [DataRow("[Component, Needs(typeof(Flag))] public struct Gun; [Tag] public struct Flag { public int Value; }", "Tag Flag is invalid: a tag must have no instance fields",
            DisplayName = "invalid tag")]
        [DataRow("[Component, Needs(typeof(A))] public struct Gun; [ComponentGroup, WithGroup(typeof(A))] public struct A;", "Component groups form a cycle: A -> A",
            DisplayName = "group in a cycle")]
        [DataRow("[Needs(typeof(Aim))] public struct Ship : IArchetype;", "Archetype Ship is invalid: only components may use [Needs]", DisplayName = "on an archetype")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Ammo)), Needs(typeof(Aim))] public struct Guns;", "only components may use [Needs]", DisplayName = "on a group")]
        [DataRow("[Tag, Needs(typeof(Aim))] public struct Armed;", "only components may use [Needs]", DisplayName = "on a tag")]
        [DataRow("[Needs(typeof(Aim))] public struct Loose;", "Type Loose is invalid: only components may use [Needs]", DisplayName = "without a role")]
        public void Build_InvalidNeeds_ReportsIt(string source, string problem) =>
            Assert.Contains(problem, SchemaAssemblies.BuildFailure(Parts + "public struct Plain; public struct Boat : IArchetype; " + source));

        [TestMethod]
        public void Build_InvalidNeedsOfAComponentOnSeveralArchetypes_ReportsItOnce()
        {
            string failure = SchemaAssemblies.BuildFailure("""
                [Component, Needs(typeof(int))] public struct Gun;
                [WithComponent(typeof(Gun))] public struct Ship : IArchetype;
                [WithComponent(typeof(Gun))] public struct Station : IArchetype;
                """);

            Assert.HasCount(2, failure.Split("[Needs]"), failure);
        }

        /// <summary>The names of the components and tags of the archetype <c>Ship</c>, in ordinal order.</summary>
        private static string[] MembersOfShip(string source)
        {
            ArchetypeDescriptor ship = RuntimeSchema.Build(SchemaAssemblies.Load(Parts + source)).Archetypes.Single();
            return [.. ship.Components.Concat(ship.Tags).Select(member => member.Name).Order(StringComparer.Ordinal)];
        }
    }
}
