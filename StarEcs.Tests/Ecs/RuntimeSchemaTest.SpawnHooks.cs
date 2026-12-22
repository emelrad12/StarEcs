using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

public partial class RuntimeSchemaTest
{
    /// <summary>The spawn hook rules checked at Initialize: which form each kind of type implements, and what it names.</summary>
    [TestClass]
    public class BuildSpawnHooks
    {
        private const string Shared = """
            [Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Other { public double Y; }
            [Component, PartOf(typeof(Ship))] public struct Plain : IComponentValidator<Plain> { public int V; public static void Validate<TWorld>(in Plain c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { } }
            """;

        [TestMethod]
        public void Build_EveryValidHookForm_AcceptsTheSchema()
        {
            RuntimeSchema schema = RuntimeSchema.Build(SchemaAssemblies.Load("""
                public struct Ship : IArchetype, IArchetypeValidator<Ship>, IArchetypeSpawned<Ship>
                {
                    public static void Validate<TWorld>(ReadOnlyEntity<TWorld, Ship> e, ValidationContext x) where TWorld : struct, IWorld { }
                    public static void OnSpawned<TWorld>(Entity<TWorld, Ship> e) where TWorld : struct, IWorld { }
                }
                [Component, PartOf(typeof(Ship))]
                public struct Hull : IComponentValidator<Hull>, IComponentSpawned<Hull>
                {
                    public int V;
                    public static void Validate<TWorld>(in Hull c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { }
                    public static void OnSpawned<TWorld>(in Hull c, Entity<TWorld> e) where TWorld : struct, IWorld { }
                }
                [Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))]
                public partial struct Body : IColumnarValidator<Body.ReadOnlyRef>, IColumnarSpawned<Body.ReadOnlyRef>
                {
                    public double X;
                    public static void Validate<TWorld>(ReadOnlyRef c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { }
                    public static void OnSpawned<TWorld>(ReadOnlyRef c, Entity<TWorld> e) where TWorld : struct, IWorld { }
                }
                """));

            Assert.HasCount(2, schema.Archetypes[0].Components);
        }

        [TestMethod]
        [DataRow("[Component, PartOf(typeof(Ship))] public struct Bad : IComponentValidator<Plain> { public static void Validate<TWorld>(in Plain c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { } }",
            "Bad is invalid", "names another type", DisplayName = "struct form naming another component")]
        [DataRow("[Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Bad : IComponentValidator<Bad> { public double X; " +
            "static void IComponentValidator<Bad>.Validate<TWorld>(in Bad c, ReadOnlyEntity<TWorld> e, ValidationContext x) { } }",
            "Bad is invalid", "a columnar component implements IColumnarValidator<Bad.ReadOnlyRef>", DisplayName = "columnar component with the struct form")]
        [DataRow("[Component, PartOf(typeof(Ship))] public struct Bad : IColumnarValidator<Other.ReadOnlyRef> { public int V; " +
            "public static void Validate<TWorld>(Other.ReadOnlyRef c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { } }",
            "Bad is invalid", "only a columnar component implements IColumnarValidator<ReadOnlyRef>", DisplayName = "struct component with the columnar form")]
        [DataRow("[Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Bad : IColumnarValidator<Other.ReadOnlyRef> { public double X; " +
            "public static void Validate<TWorld>(Other.ReadOnlyRef c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { } }",
            "Bad is invalid", "a columnar component's hooks take its own ReadOnlyRef", DisplayName = "columnar form naming another view")]
        [DataRow("[Component(Layout = ComponentLayout.Columns), PartOf(typeof(Ship))] public partial struct Bad : IColumnarValidator<Bad.Ref> { public double X; " +
            "public static void Validate<TWorld>(Ref c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { } }",
            "Bad is invalid", "a columnar component's hooks take its own ReadOnlyRef", DisplayName = "columnar form naming its own writable view")]
        [DataRow("[Component, PartOf(typeof(Ship))] public struct Bad : IArchetypeSpawned<Ship> { public int V; " +
            "public static void OnSpawned<TWorld>(Entity<TWorld, Ship> e) where TWorld : struct, IWorld { } }",
            "Bad is invalid", "which only an archetype implements", DisplayName = "component with an archetype form")]
        [DataRow("[Tag, PartOf(typeof(Ship))] public struct Bad : IComponentSpawned<Bad> { public static void OnSpawned<TWorld>(in Bad c, Entity<TWorld> e) where TWorld : struct, IWorld { } }",
            "Bad is invalid", "only components and archetypes have spawn hooks", DisplayName = "tag with a hook")]
        [DataRow("[ComponentGroup, PartOf(typeof(Ship)), WithTag(typeof(Mark))] public struct Bad : IComponentSpawned<Bad> { " +
            "public static void OnSpawned<TWorld>(in Bad c, Entity<TWorld> e) where TWorld : struct, IWorld { } } [Tag] public struct Mark;",
            "Bad is invalid", "only components and archetypes have spawn hooks", DisplayName = "group with a hook")]
        public void Build_InvalidHookOnAComponentOrTag_ReportsTheRule(string declaration, string subject, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure("public struct Ship : IArchetype, IArchetypeSpawned<Ship> { " +
                "public static void OnSpawned<TWorld>(Entity<TWorld, Ship> e) where TWorld : struct, IWorld { } }\n" + Shared + "\n" + declaration);

            StringAssert.Contains(failure, subject);
            StringAssert.Contains(failure, rule);
        }

        [TestMethod]
        [DataRow("public struct Ship : IArchetype, IArchetypeValidator<Other> { public static void Validate<TWorld>(ReadOnlyEntity<TWorld, Other> e, ValidationContext x) where TWorld : struct, IWorld { } }",
            "names another type", DisplayName = "archetype form naming another archetype")]
        [DataRow("public struct Ship : IArchetype, IComponentValidator<Ship> { public static void Validate<TWorld>(in Ship c, ReadOnlyEntity<TWorld> e, ValidationContext x) where TWorld : struct, IWorld { } }",
            "which only a component implements", DisplayName = "archetype with a component form")]
        public void Build_InvalidHookOnAnArchetype_ReportsTheRule(string declaration, string rule)
        {
            string failure = SchemaAssemblies.BuildFailure(declaration + "\npublic struct Other : IArchetype, IArchetypeValidator<Other> { " +
                "public static void Validate<TWorld>(ReadOnlyEntity<TWorld, Other> e, ValidationContext x) where TWorld : struct, IWorld { } }");

            StringAssert.Contains(failure, "Archetype Ship is invalid");
            StringAssert.Contains(failure, rule);
        }
    }
}
