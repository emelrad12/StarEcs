using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

public partial class RuntimeSchemaTest
{
    /// <summary>Tags reach archetypes by the same paths as components and follow the same one-path and one-role rules (entity tags spec P1, P2).</summary>
    [TestClass]
    public class Tags
    {
        private const string Ship = "public struct Ship : IArchetype; [Tag] public struct Dead;";

        [TestMethod]
        [DataRow("[WithTag(typeof(Dead))] public struct Ship : IArchetype;", DisplayName = "own [WithTag]")]
        [DataRow("[ComponentGroup, WithTag(typeof(Dead))] public struct Body; [WithGroup(typeof(Body))] public struct Ship : IArchetype;", DisplayName = "group")]
        [DataRow("[ComponentGroup, WithTag(typeof(Dead))] public struct Inner; [ComponentGroup, WithGroup(typeof(Inner))] public struct Outer; " +
            "[WithGroup(typeof(Outer))] public struct Ship : IArchetype;", DisplayName = "nested group")]
        [DataRow("public struct Ship : IArchetype; [Tag, PartOf(typeof(Ship))] public struct Marked;", DisplayName = "tag's [PartOf]")]
        [DataRow("public struct Ship : IArchetype; [ComponentGroup, PartOf(typeof(Ship)), WithTag(typeof(Dead))] public struct Extras;", DisplayName = "group's [PartOf]")]
        public void Build_TagsThroughEveryPath_ReachTheArchetype(string source)
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("[Tag] public struct Dead; " + source));

            ArchetypeDescriptor ship = schema.Archetypes.Single();
            Assert.HasCount(1, ship.Tags);
            Assert.IsTrue(ship.Tags[0].Name is "Dead" or "Marked", ship.Tags[0].Name);
            Assert.IsEmpty(ship.Components);
        }

        [TestMethod]
        [DataRow("[ComponentGroup, WithTag(typeof(Dead))] public struct Body; [WithGroup(typeof(Body)), WithTag(typeof(Dead))] public struct Ship : IArchetype;",
            DisplayName = "archetype and group")]
        [DataRow("[ComponentGroup, WithTag(typeof(Dead))] public struct A; [ComponentGroup, WithTag(typeof(Dead))] public struct B; " +
            "[WithGroup(typeof(A), typeof(B))] public struct Ship : IArchetype;", DisplayName = "two groups")]
        [DataRow("[ComponentGroup, WithTag(typeof(Dead))] public struct Core; [ComponentGroup, WithGroup(typeof(Core))] public struct A; " +
            "[ComponentGroup, WithGroup(typeof(Core))] public struct B; [WithGroup(typeof(A), typeof(B))] public struct Ship : IArchetype;", DisplayName = "diamond")]
        [DataRow("[WithTag(typeof(Marked))] public struct Ship : IArchetype; [Tag, PartOf(typeof(Ship))] public struct Marked;", DisplayName = "[WithTag] and [PartOf]")]
        [DataRow("[WithTag(typeof(Dead), typeof(Dead))] public struct Ship : IArchetype;", DisplayName = "repeated in one attribute")]
        [DataRow("[WithTag(typeof(Dead)), WithTag(typeof(Dead))] public struct Ship : IArchetype;", DisplayName = "repeated across attributes")]
        public void Build_TagReachingAnArchetypeTwice_ReportsEveryPath(string source)
        {
            string failure = SchemaAssemblies.BuildFailure("[Tag] public struct Dead; " + source);

            StringAssert.Matches(failure, new System.Text.RegularExpressions.Regex("Tag (Dead|Marked) reaches archetype Ship more than once"));
        }

        [TestMethod]
        [DataRow("[Tag] public struct Generic<T>;", "Generic`1", "non-generic", DisplayName = "generic")]
        [DataRow("[Tag] public ref struct StackOnly;", "StackOnly", "ref struct", DisplayName = "ref struct")]
        [DataRow("[Tag] public struct Flag { public int Value; }", "Flag", "no instance fields", DisplayName = "instance field")]
        [DataRow("public class Outer { [Tag] private struct Hidden; }", "Outer+Hidden", "private", DisplayName = "private")]
        [DataRow("public class Outer { [Tag] protected struct Hidden; }", "Outer+Hidden", "private", DisplayName = "protected")]
        [DataRow("[Tag] file struct Local;", "Local", "file-local", DisplayName = "file-local")]
        public void Build_InvalidTag_ReportsIt(string source, string type, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure(source);

            StringAssert.Contains(failure, type);
            StringAssert.Contains(failure, rule);
        }

        [TestMethod]
        public void Build_TagWithOnlyStaticFields_IsValid()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("[Tag] public struct Dead { public static int Count; } [WithTag(typeof(Dead))] public struct Ship : IArchetype;"));

            Assert.AreEqual("Dead", schema.Archetypes.Single().Tags.Single().Name);
        }

        [TestMethod]
        [DataRow("[Tag, Component] public struct Both;", "Both", DisplayName = "tag and component")]
        [DataRow("[Tag, ComponentGroup, WithComponent(typeof(Position))] public struct Both; [Component] public struct Position;", "Both", DisplayName = "tag and group")]
        [DataRow("[Tag] public struct Both : IArchetype;", "Both", DisplayName = "tag and archetype")]
        public void Build_TagInAnotherRole_ReportsIt(string source, string type)
        {
            string failure = SchemaAssemblies.BuildFailure(source);

            StringAssert.Contains(failure, type);
            StringAssert.Contains(failure, "one schema role");
        }

        [TestMethod]
        [DataRow("public struct Plain; [WithTag(typeof(Plain))] public struct Ship : IArchetype;", "not marked [Tag]", DisplayName = "unmarked struct")]
        [DataRow("[Component] public struct Position; [WithTag(typeof(Position))] public struct Ship : IArchetype;", "not marked [Tag]", DisplayName = "component")]
        [DataRow("[Tag] public struct Dead; [WithComponent(typeof(Dead))] public struct Ship : IArchetype;", "is a tag", DisplayName = "tag named as a component")]
        [DataRow("[Tag, PartOf(typeof(Ship))] public struct Dead; [WithComponent(typeof(Dead))] public struct Ship : IArchetype;", "is a tag",
            DisplayName = "part-of tag named as a component")]
        [DataRow("[WithTag(null)] public struct Ship : IArchetype;", "null tag", DisplayName = "null list")]
        [DataRow("[Tag] public struct Dead; [WithTag(typeof(Dead), null)] public struct Ship : IArchetype;", "null tag", DisplayName = "null entry")]
        [DataRow("[WithTag] public struct Ship : IArchetype;", "names no tags", DisplayName = "empty list")]
        [DataRow("[Tag] public struct Dead; [WithTag(typeof(Dead))] public struct Loose;", "only archetypes and groups", DisplayName = "no role")]
        public void Build_InvalidWithTag_ReportsIt(string source, string rule)
        {
            StringAssert.Contains(SchemaAssemblies.BuildFailure(source), rule);
        }

        [TestMethod]
        [DataRow("[Tag, PartOf(typeof(Plain))] public struct Dead; public struct Plain;", DisplayName = "plain struct")]
        [DataRow("[Tag, PartOf(typeof(Dead))] public struct Dead;", DisplayName = "itself")]
        public void Build_TagPartOfNamingANonArchetype_ReportsIt(string source)
        {
            string failure = SchemaAssemblies.BuildFailure(source);

            StringAssert.Contains(failure, "Tag Dead is part of");
            StringAssert.Contains(failure, "not an archetype in the schema");
        }

        [TestMethod]
        public void Build_TagsSharingAFullName_ReportsTheClash()
        {
            string failure = SchemaAssemblies.BuildFailure("namespace Game; [Tag] public struct Dead;", "namespace Game; [Tag] public struct Dead;");

            StringAssert.Contains(failure, "Several tags share the full name Game.Dead");
        }

        [TestMethod]
        public void Build_GroupWithOnlyTags_IsValid()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load(Ship.Replace("public struct Ship", "[WithGroup(typeof(Flags))] public struct Ship") +
                " [ComponentGroup, WithTag(typeof(Dead))] public struct Flags;"));

            Assert.AreEqual("Dead", schema.Archetypes.Single().Tags.Single().Name);
        }

        [TestMethod]
        [DataRow("[Tag] public struct Zebra; [Tag] public struct Alpha;", DisplayName = "zebra first")]
        [DataRow("[Tag] public struct Alpha; [Tag] public struct Zebra;", DisplayName = "alpha first")]
        public void Build_DeclarationOrder_GivesTagIdsInOrdinalNameOrder(string tags)
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load(tags + " [WithTag(typeof(Zebra)), WithTag(typeof(Alpha))] public struct Ship : IArchetype;"));

            ArchetypeDescriptor ship = schema.Archetypes.Single();
            CollectionAssert.AreEqual(new[] { "Alpha", "Zebra" }, ship.Tags.Select(tag => tag.Name).ToArray());
            Assert.AreEqual(0, ship.GetTagIndex(ship.Tags[0]));
            Assert.AreEqual(1, ship.GetTagIndex(ship.Tags[1]));
        }

        [TestMethod]
        public void Build_SameTagOnTwoArchetypes_GetsIndependentIds()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load(
                "[Tag] public struct Alpha; [Tag] public struct Zebra; [WithTag(typeof(Alpha), typeof(Zebra))] public struct Ship : IArchetype; " +
                "[WithTag(typeof(Zebra))] public struct Wall : IArchetype;"));

            Type zebra = schema.Archetypes[0].Tags.Single(tag => tag.Name == "Zebra");
            Assert.AreEqual(1, schema.Archetypes.Single(archetype => archetype.Type.Name == "Ship").GetTagIndex(zebra));
            Assert.AreEqual(0, schema.Archetypes.Single(archetype => archetype.Type.Name == "Wall").GetTagIndex(zebra));
        }

        [TestMethod]
        public void Build_TagTheArchetypeLacks_HasNoIndex()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("[Tag] public struct Dead; public struct Ship : IArchetype;"));

            Assert.AreEqual(-1, schema.Archetypes.Single().GetTagIndex(typeof(int)));
        }

        [TestMethod]
        [DataRow(0, 0, DisplayName = "no tags")]
        [DataRow(1, 1, DisplayName = "one tag")]
        [DataRow(64, 1, DisplayName = "64 tags")]
        [DataRow(65, 2, DisplayName = "65 tags")]
        public void Build_TagCount_GivesTheStride(int count, int stride)
        {
            string tags = string.Concat(Enumerable.Range(0, count).Select(index => $"[Tag, PartOf(typeof(Ship))] public struct Tag{index:D2}; "));

            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load(tags + "public struct Ship : IArchetype;"));

            Assert.HasCount(count, schema.Archetypes.Single().Tags);
            Assert.AreEqual(stride, schema.Archetypes.Single().TagStride);
        }

        [TestMethod]
        public void Build_TagAndComponentProblems_ReportsThemAllTogether()
        {
            string failure = SchemaAssemblies.BuildFailure("[Tag] public struct Flag { public int Value; } [PartOf] public struct Position;");

            StringAssert.Contains(failure, "no instance fields");
            StringAssert.Contains(failure, "names no archetypes");
        }
    }
}
