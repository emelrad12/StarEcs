using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    private const string SchemaDeclarationDiagnostic = "SECS020";
    private const string RepeatedMemberDiagnostic = "SECS021";

    /// <summary>The analyzer reports the schema mistakes it can see in one compilation, which the runtime would otherwise report at startup.</summary>
    [TestClass]
    public class Schema
    {
        [TestMethod]
        public void Analyze_ValidSchema_ReportsNothing()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                [Component] public struct Position { private int _x; public readonly int Y; }
                [Component(Layout = ComponentLayout.Columns)]
                public partial struct Body : IColumnarDestructor<Body.Ref>, IColumnarValidator<Body.ReadOnlyRef>, IColumnarSpawned<Body.ReadOnlyRef>
                {
                    public double X;
                    public static void OnDestroy<TWorld>(Ref component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { }
                    public static void Validate<TWorld>(ReadOnlyRef c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { }
                    public static void OnSpawned<TWorld>(ReadOnlyRef c, Entity<TWorld> e) where TWorld : struct, IWorld { }
                }
                [Tag] public struct Dead { public static int Count; }
                [ComponentGroup, WithComponent(typeof(Position), typeof(Body)), WithTag(typeof(Dead))] public struct Moving;
                [WithGroup(typeof(Moving))]
                public struct Ship : IArchetype, IArchetypeValidator<Ship>, IArchetypeSpawned<Ship>
                {
                    public static void Validate<TWorld>(ReadOnlyEntity<TWorld, Ship> e, ValidationContext x) where TWorld : struct, IWorld { }
                    public static void OnSpawned<TWorld>(Entity<TWorld, Ship> e) where TWorld : struct, IWorld { }
                }
                public struct Wall : IArchetype;
                [Component, PartOf(typeof(Ship), typeof(Wall))]
                public struct Hull : IComponentValidator<Hull>, IComponentSpawned<Hull>, IComponentDestructor
                {
                    public static void Validate<TWorld>(in Hull c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { }
                    public static void OnSpawned<TWorld>(in Hull c, Entity<TWorld> e) where TWorld : struct, IWorld { }
                    public readonly void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { }
                }
                [Component] public struct Fuel;
                [ComponentGroup, PartOf(typeof(Ship)), WithComponent(typeof(Fuel))] public struct Extras;
                [Component] public struct Heat;
                [Tag] public struct Burning;
                [ComponentGroup, WithComponent(typeof(Heat)), WithTag(typeof(Burning))] public struct Burns;
                [Component, PartOf(typeof(Ship)), Needs(typeof(Fuel), typeof(Burns), typeof(Dead))] public struct Engine;
                public class Outer { private readonly struct Hidden : IWorld; }
                file struct Local : IWorld;
                """);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("[Component] public struct Both : IArchetype;", "Archetype 'Both' is invalid: a type carries exactly one role marker", DisplayName = "archetype and component")]
        [DataRow("[Tag, Component] public struct Both;", "exactly one role marker", DisplayName = "tag and component")]
        [DataRow("[ComponentGroup, Component, WithComponent(typeof(Position))] public struct Both;", "exactly one role marker", DisplayName = "group and component")]
        [DataRow("[PartOf(typeof(Ship))] public struct Both : IArchetype;", "an archetype cannot carry [PartOf]", DisplayName = "archetype that is part of another")]
        [DataRow("[PartOf(typeof(Ship))] public struct Cargo;", "[PartOf] needs a role marker", DisplayName = "[PartOf] without a role")]
        [DataRow("[WithComponent(typeof(Position))] public struct Loose;", "only archetypes and groups", DisplayName = "components without a role")]
        [DataRow("[Component, WithTag(typeof(Dead))] public struct Loose;", "only archetypes and groups", DisplayName = "tags on a component")]
        [DataRow("[Needs(typeof(Position))] public struct Station : IArchetype;", "Archetype 'Station' is invalid: only components may use [Needs]", DisplayName = "archetype with needs")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position)), Needs(typeof(Dead))] public struct Body;", "only components may use [Needs]", DisplayName = "group with needs")]
        [DataRow("[Tag, Needs(typeof(Position))] public struct Flag;", "only components may use [Needs]", DisplayName = "tag with needs")]
        [DataRow("[Needs(typeof(Position))] public struct Loose;", "only components may use [Needs]", DisplayName = "needs without a role")]
        public void Analyze_InvalidRole_ReportsTheRule(string declaration, string rule) => AssertInvalid(declaration, rule);

        [TestMethod]
        [DataRow("public struct Generic<T> : IArchetype;", "Archetype 'Generic<T>' is invalid: it and its containing types must be non-generic", DisplayName = "generic archetype")]
        [DataRow("[Component] public struct Generic<T>;", "Component 'Generic<T>' is invalid: it and its containing types must be non-generic", DisplayName = "generic component")]
        [DataRow("public class Outer<T> { [Tag] public struct Inner; }", "must be non-generic", DisplayName = "tag in a generic type")]
        [DataRow("public ref struct StackOnly : IArchetype;", "must not be a ref struct", DisplayName = "ref struct archetype")]
        [DataRow("[Component] public ref struct StackOnly;", "must not be a ref struct", DisplayName = "ref struct component")]
        [DataRow("public class ReferenceType : IArchetype;", "must be a struct", DisplayName = "class archetype")]
        [DataRow("public interface IShip : IArchetype;", "must be a struct", DisplayName = "interface archetype")]
        [DataRow("public class Outer { private struct Hidden : IArchetype; }", "must not be private, protected or private protected", DisplayName = "private archetype")]
        [DataRow("public class Outer { [Component] protected struct Hidden; }", "must not be private, protected or private protected", DisplayName = "protected component")]
        [DataRow("public class Outer { [Tag] private protected struct Hidden; }", "must not be private, protected or private protected", DisplayName = "private protected tag")]
        [DataRow("public class Outer { private class Inner { [Component] public struct Hidden; } }", "must not be private, protected or private protected",
            DisplayName = "component in a private type")]
        [DataRow("[Component] file struct Local;", "must not be file-local", DisplayName = "file-local component")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Generic<T>;", "Group 'Generic<T>' is invalid", DisplayName = "generic group")]
        [DataRow("public class ReferenceWorld : IWorld;", "World 'ReferenceWorld' is invalid: it must be a struct", DisplayName = "class world")]
        [DataRow("public struct Generic<T> : IWorld;", "World 'Generic<T>' is invalid", DisplayName = "generic world")]
        [DataRow("public ref struct StackOnly : IWorld;", "World 'StackOnly' is invalid", DisplayName = "ref struct world")]
        public void Analyze_InvalidShape_ReportsTheRule(string declaration, string rule) => AssertInvalid(declaration, rule);

        [TestMethod]
        [DataRow("[Tag] public struct Flag { public int Value; }", DisplayName = "field")]
        [DataRow("[Tag] public struct Flag { public int Value { get; set; } }", DisplayName = "auto-property")]
        public void Analyze_TagWithData_ReportsTheRule(string declaration) => AssertInvalid(declaration, "Tag 'Flag' is invalid: a tag must have no instance fields");

        [TestMethod]
        [DataRow("public struct Unmarked; [WithComponent(typeof(Unmarked))] public struct Station : IArchetype;",
            "Archetype 'Station' is invalid: its [WithComponent] names 'Unmarked', which is not marked [Component]", DisplayName = "unmarked component")]
        [DataRow("[WithComponent(typeof(Dead))] public struct Station : IArchetype;", "its [WithComponent] names 'Dead', which is a tag; name it in [WithTag]", DisplayName = "tag as a component")]
        [DataRow("[WithComponent(typeof(Dead)), WithTag(typeof(Dead))] public struct Station : IArchetype;", "its [WithComponent] names 'Dead', which is a tag; name it in [WithTag]",
            DisplayName = "tag in both lists")]
        [DataRow("[WithTag(typeof(Position))] public struct Station : IArchetype;", "its [WithTag] names 'Position', which is not marked [Tag]", DisplayName = "component as a tag")]
        [DataRow("[WithGroup(typeof(Position))] public struct Station : IArchetype;", "its [WithGroup] names 'Position', which is not marked [ComponentGroup]",
            DisplayName = "component as a group")]
        [DataRow("[ComponentGroup, WithComponent(typeof(int))] public struct Station;", "Group 'Station' is invalid: its [WithComponent] names 'int'", DisplayName = "group naming an int")]
        [DataRow("[Component, PartOf(typeof(Dead))] public struct Cargo;", "Component 'Cargo' is invalid: its [PartOf] names 'Dead', which is neither an archetype nor a component",
            DisplayName = "[PartOf] naming a tag")]
        [DataRow("[WithComponent] public struct Station : IArchetype;", "its [WithComponent] names no components", DisplayName = "empty component list")]
        [DataRow("[WithTag] public struct Station : IArchetype;", "its [WithTag] names no tags", DisplayName = "empty tag list")]
        [DataRow("[Component, PartOf] public struct Cargo;", "its [PartOf] names no archetypes", DisplayName = "empty archetype list")]
        [DataRow("[WithGroup(null)] public struct Station : IArchetype;", "its [WithGroup] names a null group", DisplayName = "null group list")]
        [DataRow("[WithComponent(typeof(Position), null)] public struct Station : IArchetype;", "its [WithComponent] names a null component", DisplayName = "null component entry")]
        [DataRow("[Component, Needs(typeof(int))] public struct Gun;", "Component 'Gun' is invalid: its [Needs] names 'int', which is not marked [Component], [ComponentGroup] or [Tag]",
            DisplayName = "need that is no member")]
        [DataRow("[Component, Needs] public struct Gun;", "its [Needs] names no members", DisplayName = "empty list of needs")]
        [DataRow("[Component, Needs(typeof(Position), null)] public struct Gun;", "its [Needs] names a null member", DisplayName = "null need")]
        [DataRow("[ComponentGroup] public struct Empty;", "Group 'Empty' is invalid: it names no components, tags or groups", DisplayName = "empty group")]
        public void Analyze_InvalidMemberList_ReportsTheRule(string declaration, string rule) => AssertInvalid(declaration, rule);

        [TestMethod]
        public void Analyze_GroupCycle_ReportsEachGroupInIt()
        {
            var result = Run("""
                [ComponentGroup, WithGroup(typeof(B)), WithComponent(typeof(Position))] public struct A;
                [ComponentGroup, WithGroup(typeof(A))] public struct B;
                [ComponentGroup, WithGroup(typeof(A))] public struct Outside;
                [WithGroup(typeof(A))] public struct Station : IArchetype;
                """);

            Assert.AreSequenceEqual(["Group 'A' is invalid: component groups form a cycle: A -> B -> A", "Group 'B' is invalid: component groups form a cycle: B -> A -> B"],
                Messages(result, SchemaDeclarationDiagnostic), SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        [DataRow("public partial struct Body;", "a columnar component needs at least one field", DisplayName = "no fields")]
        [DataRow("public partial struct Body { public double X; private double _y; }", "field _y is not public", DisplayName = "private field")]
        [DataRow("public partial struct Body { public double X; internal double Y; }", "field Y is not public", DisplayName = "internal field")]
        [DataRow("public partial struct Body { public double X; public readonly double Y; }", "field Y is readonly", DisplayName = "readonly field")]
        [DataRow("public partial struct Body { public double X { get; set; } }", "auto-property X is not a column", DisplayName = "auto-property")]
        [DataRow("public partial struct Body { public double X; public double Load; }", "field Load uses a name the generated views take", DisplayName = "reserved field")]
        [DataRow("public partial struct Body { public double X; public static double Ref; }", "field Ref uses a name the generated views take", DisplayName = "reserved static field")]
        [DataRow("public partial struct Body { public double X; public struct Ref; }", "nested type Ref uses a name the generated views take", DisplayName = "reserved nested type")]
        [DataRow("public partial struct Body { public double X; public void Store() { } }", "method Store uses a name the generated views take", DisplayName = "reserved method")]
        [DataRow("public partial struct Body { public double X; public int Of => 1; }", "property Of uses a name the generated views take", DisplayName = "reserved property")]
        [DataRow("public unsafe partial struct Body { public double X; public int* Data; }", "field Data is a pointer, which cannot be a column", DisplayName = "pointer")]
        [DataRow("public partial struct Body { public double X; public unsafe fixed byte Data[16]; }", "field Data is a fixed-size buffer, which cannot be a column",
            DisplayName = "fixed-size buffer")]
        public void Analyze_InvalidColumnarComponent_ReportsTheRule(string declaration, string rule) =>
            AssertInvalid("[Component(Layout = ComponentLayout.Columns)] " + declaration, "Component 'Body' is invalid: " + rule);

        [TestMethod]
        [DataRow("""
            [Component(Layout = ComponentLayout.Columns)] public partial struct Bad : IComponentDestructor
            { public double X; public readonly void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { } }
            """, "a columnar component's destructor implements IColumnarDestructor<Bad.Ref>, not IComponentDestructor", DisplayName = "struct destructor on a columnar component")]
        [DataRow("""
            [Component(Layout = ComponentLayout.Columns)] public partial struct Bad : IColumnarDestructor<Other.Ref>
            { public double X; public static void OnDestroy<TWorld>(Other.Ref component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { } }
            """, "its destructor implements IColumnarDestructor<Other.Ref>; a columnar component's destructor takes its own Ref", DisplayName = "destructor naming another view")]
        [DataRow("""
            [Component] public struct Bad : IColumnarDestructor<Other.Ref>
            { public static void OnDestroy<TWorld>(Other.Ref component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { } }
            """, "only a columnar component implements IColumnarDestructor", DisplayName = "columnar destructor on a struct component")]
        public void Analyze_InvalidDestructor_ReportsTheRule(string declaration, string rule) => AssertInvalid(declaration, "Component 'Bad' is invalid: " + rule);

        [TestMethod]
        [DataRow("[Component] public struct Bad : IComponentValidator<Plain> { " +
            "public static void Validate<TWorld>(in Plain c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { } }",
            "its IComponentValidator<Plain> names another type; a hook interface names the implementing type itself", DisplayName = "another component")]
        [DataRow("[Component(Layout = ComponentLayout.Columns)] public partial struct Bad : IComponentValidator<Bad> { public double X; " +
            "static void IComponentValidator<Bad>.Validate<TWorld>(in Bad c, ReadOnlyEntity<TWorld> e, ValidationContext x) { } }",
            "it implements IComponentValidator<Bad>; a columnar component implements IColumnarValidator<Bad.ReadOnlyRef>", DisplayName = "struct form on a columnar component")]
        [DataRow("[Component] public struct Bad : IColumnarSpawned<Other.ReadOnlyRef> { " +
            "public static void OnSpawned<TWorld>(Other.ReadOnlyRef c, Entity<TWorld> e) where TWorld : struct, IWorld { } }",
            "only a columnar component implements IColumnarSpawned<Other.ReadOnlyRef>; a struct-layout component implements IComponentSpawned<Bad>",
            DisplayName = "columnar form on a struct component")]
        [DataRow("[Component(Layout = ComponentLayout.Columns)] public partial struct Bad : IColumnarValidator<Bad.Ref> { public double X; " +
            "public static void Validate<TWorld>(Ref c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { } }",
            "its IColumnarValidator<Bad.Ref> names another type; a columnar component's hooks take its own ReadOnlyRef", DisplayName = "its own writable view")]
        [DataRow("[Component] public struct Bad : IArchetypeSpawned<Hooked> { public static void OnSpawned<TWorld>(Entity<TWorld, Hooked> e) where TWorld : struct, IWorld { } }",
            "it implements IArchetypeSpawned<Hooked>, which only an archetype implements", DisplayName = "archetype form on a component")]
        [DataRow("[Tag] public struct Bad : IComponentSpawned<Bad> { public static void OnSpawned<TWorld>(in Bad c, Entity<TWorld> e) where TWorld : struct, IWorld { } }",
            "it implements IComponentSpawned<Bad>; only components and archetypes have spawn hooks", DisplayName = "tag with a hook")]
        [DataRow("[ComponentGroup, WithTag(typeof(Dead))] public struct Bad : IComponentSpawned<Bad> { " +
            "public static void OnSpawned<TWorld>(in Bad c, Entity<TWorld> e) where TWorld : struct, IWorld { } }",
            "it implements IComponentSpawned<Bad>; only components and archetypes have spawn hooks", DisplayName = "group with a hook")]
        [DataRow("public struct Bad : IArchetype, IArchetypeSpawned<Hooked> { public static void OnSpawned<TWorld>(Entity<TWorld, Hooked> e) where TWorld : struct, IWorld { } }",
            "its IArchetypeSpawned<Hooked> names another type; a hook interface names the implementing type itself", DisplayName = "another archetype")]
        [DataRow("public struct Bad : IArchetype, IComponentSpawned<Bad> { public static void OnSpawned<TWorld>(in Bad c, Entity<TWorld> e) where TWorld : struct, IWorld { } }",
            "it implements IComponentSpawned<Bad>, which only a component implements; an archetype implements the archetype forms", DisplayName = "component form on an archetype")]
        public void Analyze_InvalidSpawnHook_ReportsTheRule(string declaration, string rule) => AssertInvalid(declaration, "'Bad' is invalid: " + rule);

        [TestMethod]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct Body; [WithComponent(typeof(Position)), WithGroup(typeof(Body))] public struct Station : IArchetype;",
            "Component 'Position' reaches archetype 'Station' more than once: its own declaration; group Body", DisplayName = "group and direct")]
        [DataRow("[ComponentGroup, WithComponent(typeof(Position))] public struct A; [ComponentGroup, WithComponent(typeof(Position))] public struct B; " +
            "[WithGroup(typeof(A), typeof(B))] public struct Station : IArchetype;", "group A; group B", DisplayName = "two groups sharing")]
        [DataRow("[ComponentGroup, WithTag(typeof(Dead))] public struct Core; [ComponentGroup, WithGroup(typeof(Core))] public struct A; " +
            "[ComponentGroup, WithGroup(typeof(Core))] public struct B; [WithGroup(typeof(A), typeof(B))] public struct Station : IArchetype;",
            "Tag 'Dead' reaches archetype 'Station' more than once: group A via group Core; group B via group Core", DisplayName = "diamond")]
        [DataRow("[WithComponent(typeof(Position), typeof(Position))] public struct Station : IArchetype;", "its own declaration; its own declaration", DisplayName = "repeated in one attribute")]
        [DataRow("[WithTag(typeof(Dead)), WithTag(typeof(Dead))] public struct Station : IArchetype;", "its own declaration; its own declaration", DisplayName = "repeated across attributes")]
        [DataRow("[WithComponent(typeof(Cargo))] public struct Station : IArchetype; [Component, PartOf(typeof(Station))] public struct Cargo;", "its own declaration; its [PartOf]",
            DisplayName = "direct and part of")]
        [DataRow("[Component, PartOf(typeof(Ship), typeof(Ship))] public struct Cargo;", "Component 'Cargo' reaches archetype 'Ship' more than once: its [PartOf]; its [PartOf]",
            DisplayName = "[PartOf] repeating an archetype")]
        [DataRow("[ComponentGroup, PartOf(typeof(Station)), WithComponent(typeof(Position))] public struct Extras; [WithComponent(typeof(Position))] public struct Station : IArchetype;",
            "its own declaration; group Extras's [PartOf]", DisplayName = "group's [PartOf]")]
        public void Analyze_MemberReachingAnArchetypeTwice_ReportsEveryPathOnce(string declaration, string paths)
        {
            var result = Run(declaration);

            Assert.Contains(paths, Assert.ContainsSingle(Messages(result, RepeatedMemberDiagnostic)));
            Assert.IsEmpty(Messages(result, SchemaDeclarationDiagnostic));
        }

        [TestMethod]
        [DataRow("[ComponentGroup, PartOf(typeof(Host.Ship)), WithComponent(typeof(Host.Position))] public struct Extras;",
            "Component 'Host.Position' reaches archetype 'Host.Ship' more than once: its own declaration; group Extras's [PartOf]", DisplayName = "group repeating the archetype's component")]
        [DataRow("[ComponentGroup, PartOf(typeof(Host.Ship)), WithTag(typeof(Host.Docked))] public struct Extras;", "group Extras's [PartOf]; its [PartOf]", DisplayName = "group repeating a tag")]
        public void Analyze_ExtensionRepeatingAMemberOfAReferencedArchetype_ReportsItAtTheExtension(string declaration, string paths)
        {
            var host = GeneratorTestHost.CompileReference("Host", """
                using StarEcs;
                namespace Host;
                [Component] public struct Position;
                [WithComponent(typeof(Position))] public struct Ship : IArchetype;
                [Tag, PartOf(typeof(Ship))] public struct Docked;
                """);
            var result = GeneratorTestHost.Run("using StarEcs;\n" + declaration, host);

            GeneratorAssert.NoCompilationErrors(result);
            var diagnostic = Assert.ContainsSingle(result.AnalyzerDiagnostics);
            Assert.AreEqual(RepeatedMemberDiagnostic, diagnostic.Id);
            Assert.Contains(paths, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        private static void AssertInvalid(string declaration, string rule)
        {
            var result = Run(declaration);

            Assert.Contains(rule, Assert.ContainsSingle(Messages(result, SchemaDeclarationDiagnostic)));
            Assert.IsEmpty(Messages(result, RepeatedMemberDiagnostic));
        }

        private static string[] Messages(GeneratorTestResult result, string id) =>
            [.. result.AnalyzerDiagnostics.Where(diagnostic => diagnostic.Id == id).Select(static diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))];

        private static GeneratorTestResult Run(string declaration) => GeneratorTestHost.Run("""
            using StarEcs;
            [Component] public struct Position;
            [Component] public struct Plain;
            [Component(Layout = ComponentLayout.Columns)] public partial struct Other { public double X; }
            [Tag] public struct Dead;
            public struct Ship : IArchetype;
            public struct Hooked : IArchetype, IArchetypeSpawned<Hooked> { public static void OnSpawned<TWorld>(Entity<TWorld, Hooked> e) where TWorld : struct, IWorld { } }

            """ + declaration);
    }
}
