using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

public partial class RuntimeSchemaTest
{
    /// <summary>The columnar component rules.</summary>
    [TestClass]
    public class BuildColumnar
    {
        [TestMethod]
        public void Build_ValidColumnarComponent_AcceptsIt()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("""
                namespace Game;
                public struct Ship : IArchetype;
                [Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Body { public double X; public string? Name; public int[]? Values; }
                """));

            CollectionAssert.AreEqual(new[] { "Game.Body" }, schema.Archetypes[0].Components.Select(component => component.FullName).ToArray());
        }

        [TestMethod]
        [DataRow("public partial struct Body;", "a columnar component needs at least one field", DisplayName = "no fields")]
        [DataRow("public partial struct Body { public double X; private double _y; }", "field _y is not public", DisplayName = "private field")]
        [DataRow("public partial struct Body { public double X; internal double Y; }", "field Y is not public", DisplayName = "internal field")]
        [DataRow("public partial struct Body { public readonly double X; }", "field X is readonly", DisplayName = "readonly field")]
        [DataRow("public partial struct Body { public double X { get; set; } }", "auto-property X is not a column", DisplayName = "auto-property")]
        [DataRow("public partial struct Body { public double X; public double Load; }", "field Load uses a name the generated views take", DisplayName = "reserved name")]
        [DataRow("public partial struct Body { public double Of; }", "field Of uses a name the generated views take", DisplayName = "reserved Of")]
        [DataRow("public partial struct Body { public double X; public static double Ref; }", "field Ref uses a name the generated views take", DisplayName = "reserved static field")]
        [DataRow("public partial struct Body { public double X; public struct Ref; }", "nested type Ref uses a name the generated views take", DisplayName = "reserved nested type")]
        [DataRow("public partial struct Body { public double X; public unsafe fixed byte Data[16]; }", "field Data is a fixed-size buffer", DisplayName = "fixed-size buffer")]
        [DataRow("public struct Body { public double X; }", "lacks its generated views", DisplayName = "not partial")]
        public void Build_InvalidColumnarComponent_ReportsTheRule(string declaration, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure("public struct Ship : IArchetype;\n[Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] " + declaration);

            StringAssert.Contains(failure, "Body is invalid");
            StringAssert.Contains(failure, rule);
        }

        [TestMethod]
        public void Build_ColumnarComponentInANonPartialType_ReportsTheMissingViews()
        {
            string failure = SchemaAssemblies.BuildFailure(
                "public struct Ship : IArchetype;\npublic class Outer { [Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Body { public double X; } }");

            StringAssert.Contains(failure, "Outer+Body is invalid");
            StringAssert.Contains(failure, "lacks its generated views");
        }

        [TestMethod]
        public void Build_ColumnarComponentBreakingSeveralRules_ReportsThemAll()
        {
            string failure = SchemaAssemblies.BuildFailure(
                "public struct Ship : IArchetype;\n[Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Body { private double _x; public readonly int Y; }");

            StringAssert.Contains(failure, "field _x is not public");
            StringAssert.Contains(failure, "field Y is readonly");
        }

        [TestMethod]
        [DataRow("""
            [Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Body : IComponentDestructor
            {
                public double X;
                public readonly void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { }
            }
            """, "Body is invalid", "implements IColumnarDestructor<Body.Ref>, not IComponentDestructor", DisplayName = "IComponentDestructor on a columnar component")]
        [DataRow("""
            [Component(Layout = ComponentLayout.Columns)] public partial struct Other { public double X; }
            [Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Body : IColumnarDestructor<Other.Ref>
            {
                public double X;
                public static void OnDestroy<TWorld>(Other.Ref component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { }
            }
            """, "Body is invalid", "implements IColumnarDestructor<Other.Ref>; a columnar component's destructor takes its own Ref", DisplayName = "another type's view")]
        [DataRow("""
            [Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Body : IColumnarDestructor<Body.ReadOnlyRef>
            {
                public double X;
                public static void OnDestroy<TWorld>(ReadOnlyRef component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { }
            }
            """, "Body is invalid", "implements IColumnarDestructor<Body.ReadOnlyRef>; a columnar component's destructor takes its own Ref", DisplayName = "its own read-only view")]
        [DataRow("""
            [Component(Layout = ComponentLayout.Columns)] public partial struct Other { public double X; }
            [Component, PartOf(typeof(Ship))] public struct Body : IColumnarDestructor<Other.Ref>
            {
                public double X;
                public static void OnDestroy<TWorld>(Other.Ref component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { }
            }
            """, "Body is invalid", "only a columnar component implements IColumnarDestructor", DisplayName = "IColumnarDestructor on a struct-layout component")]
        public void Build_InvalidDestructorShape_ReportsTheRule(string declaration, string subject, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure("public struct Ship : IArchetype;\n" + declaration);

            StringAssert.Contains(failure, subject);
            StringAssert.Contains(failure, rule);
        }

        [TestMethod]
        public void Build_ColumnarComponentWithItsOwnDestructor_AcceptsIt()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("""
                public struct Ship : IArchetype;
                [Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Body : IColumnarDestructor<Body.Ref>
                {
                    public double X;
                    public static void OnDestroy<TWorld>(Ref component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { }
                }
                """));

            Assert.HasCount(1, schema.Archetypes[0].Destructors);
        }

        [TestMethod]
        public void Build_StructLayoutComponentWithAPrivateField_AcceptsIt()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("""
                public struct Ship : IArchetype;
                [Component(Layout = ComponentLayout.Structs), PartOf(typeof(Ship))] public struct Body { private double _x; public readonly int Y; }
                """));

            Assert.HasCount(1, schema.Archetypes[0].Components);
        }
    }
}
