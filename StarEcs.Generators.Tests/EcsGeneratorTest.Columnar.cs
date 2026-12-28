using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsGeneratorTest
{
    /// <summary>
    /// A columnar component gets its <c>Ref</c>, <c>ReadOnlyRef</c>, <c>Columns</c> and <c>ReadOnlyColumns</c> views, its <c>Of</c> methods and its
    /// <c>IColumnarComponent</c> implementation; the analyzer reports one that cannot get them and one used the struct way (SECS017, SECS018).
    /// </summary>
    [TestClass]
    public class Columnar
    {
        [TestMethod]
        public void Generate_ColumnarComponentWithReservedMethodName_EmitsNoConflictingViews()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                [Component(Layout = ComponentLayout.Columns)]
                public partial struct Body
                {
                    public double X;
                    public void Ref() { }
                }
                """);

            GeneratorAssert.NoCompilationErrors(result);
        }

        private const string Schema = """
            using System;
            using StarEcs;
            namespace Game;
            [Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double Y; public float X; public string? Name; public int @event; public Pair Pair; }
            public struct Pair { public int A; public int B; }
            [Component] public struct Plain;
            [WithComponent(typeof(Body), typeof(Plain))] public struct Ship : IArchetype;
            [WithComponent(typeof(Plain))] public struct Wall : IArchetype;
            """;

        private static GeneratorTestResult RunQuery(string attribute, string parameters) => GeneratorTestHost.Run(Schema + $$"""

            public static partial class QuerySystem
            {
                {{attribute}} private static void Move<TWorld>({{parameters}}) where TWorld : struct, IWorld { }
            }
            """);

        [TestMethod]
        public void Generate_ColumnarComponent_EmitsViewsThatCompileAndAreUsable()
        {
            var result = GeneratorTestHost.Run(Schema + """

                public static class Use
                {
                    public static double Move<TWorld>(Entity<TWorld, Ship> ship, Entity<TWorld> any, Entity plain) where TWorld : struct, IWorld
                    {
                        Body.Ref body = Body.Of(ship);
                        body.Y += body.X;
                        body.Name = "moved";
                        body.@event = 1;
                        body.Pair.B = 2;
                        Body.ReadOnlyRef seen = Body.Of(any);
                        Body whole = Body.Of(plain).Load();
                        body.Store(in whole);
                        return seen.Y;
                    }

                    public static void Vectorized(Body.Columns columns, Body.ReadOnlyColumns readOnly)
                    {
                        columns.Y.Store(0, readOnly.Y.Load(0));
                        Span<float> xs = columns.X.Span;
                        Span<string?> names = columns.Name.Span;
                        ReadOnlySpan<Pair> pairs = readOnly.Pair.Span;
                    }
                }
                """);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            Assert.Contains("Game.Body.Columns.g.cs", result.HintNames.ToArray());
            Assert.Contains("public partial struct Body : global::StarEcs.IColumnarComponent<global::Game.Body>", result.GeneratedSource);
            Assert.Contains("public readonly ref struct Ref : global::StarEcs.IColumnarView<Ref>", result.GeneratedSource);
            Assert.Contains("public readonly ref struct ReadOnlyRef : global::StarEcs.IColumnarView<ReadOnlyRef>", result.GeneratedSource);
        }

        [TestMethod]
        public void IColumnarDestructor_OfATypeThatIsNotAColumnarView_DoesNotCompile()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                public struct Other;
                [Component(Layout = ComponentLayout.Columns)] public partial struct Body : IColumnarDestructor<Other>
                {
                    public double X;
                    public static void OnDestroy<TWorld>(Other component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld { }
                }
                """);

            Assert.Contains("CS0315", result.Compilation.GetDiagnostics(TestContext.CancellationToken).Select(static diagnostic => diagnostic.Id).ToArray());
        }

        [TestMethod]
        public void Generate_ColumnarComponent_IndexesEachColumnByTheOrdinalOrderOfTheFieldNames()
        {
            var result = GeneratorTestHost.Run(Schema);

            // Name, Pair, X, Y, event: ordinal order puts upper case before lower case.
            string source = result.GeneratedSource;
            Assert.Contains("Name = ref __starEcsSlot.Get<string?>(0);", source);
            Assert.Contains("Pair = ref __starEcsSlot.Get<global::Game.Pair>(1);", source);
            Assert.Contains("X = ref __starEcsSlot.Get<float>(2);", source);
            Assert.Contains("Y = ref __starEcsSlot.Get<double>(3);", source);
            Assert.Contains("@event = ref __starEcsSlot.Get<int>(4);", source);
            Assert.Contains("__starEcsColumn3 = ref __starEcsPiece.Start<double>(3);", source);
            Assert.Contains("public global::StarEcs.Column<double> Y => __starEcsLanes.Over(ref __starEcsColumn3);", source);
            Assert.Contains("public global::StarEcs.ReadOnlyColumn<double> Y => __starEcsLanes.OverReadOnly(in __starEcsColumn3);", source);
        }

        [TestMethod]
        public void Generate_ColumnarComponent_GivesTheRefViewsAReferenceFieldPerColumn()
        {
            var result = GeneratorTestHost.Run(Schema);

            string source = result.GeneratedSource;
            Assert.Contains("public readonly ref double Y;", source);
            Assert.Contains("public readonly ref readonly double Y;", source);
            Assert.Contains("public readonly ref int @event;", source);
        }

        [TestMethod]
        [DataRow("[Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; }", "Body.Columns.g.cs", DisplayName = "global namespace")]
        [DataRow("namespace Game; public static partial class Outer { [Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; } }",
            "Game.Outer+Body.Columns.g.cs", DisplayName = "nested")]
        public void Generate_ColumnarComponentDeclaredElsewhere_EmitsViewsThatCompile(string declaration, string hintName)
        {
            var result = GeneratorTestHost.Run("using StarEcs;\n" + declaration);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            Assert.Contains(hintName, result.HintNames.ToArray());
        }

        [TestMethod]
        public void Generate_ColumnarComponentWithoutFields_EmitsViewsThatCompile()
        {
            var result = GeneratorTestHost.Run("using StarEcs;\n[Component(Layout = ComponentLayout.Columns)] public partial struct Body;");

            GeneratorAssert.NoCompilationErrors(result);
            Assert.Contains("Body.Columns.g.cs", result.HintNames.ToArray());
        }

        [TestMethod]
        [DataRow("[Component] public partial struct Body { public double X; }", DisplayName = "struct layout")]
        [DataRow("[Component(Layout = ComponentLayout.Structs)] public partial struct Body { public double X; }", DisplayName = "explicit struct layout")]
        [DataRow("[Component(Layout = ComponentLayout.Columns)] public struct Body { public double X; }", DisplayName = "not partial")]
        [DataRow("[Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; public double Load; }", DisplayName = "reserved field name")]
        [DataRow("[Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; public static double Ref; }", DisplayName = "reserved static field name")]
        [DataRow("[Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; public struct Ref; }", DisplayName = "reserved nested type name")]
        public void Generate_ComponentWithoutColumnarViews_EmitsNoViewFile(string declaration)
        {
            var result = GeneratorTestHost.Run("using StarEcs;\nnamespace Game;\n" + declaration);

            Assert.DoesNotContain(static name => name.EndsWith(".Columns.g.cs", StringComparison.Ordinal), result.HintNames);
        }

        [TestMethod]
        [DataRow("[Component(Layout = ComponentLayout.Columns)] public struct Body { public double X; }", "Game.Body", "Game.Body", DisplayName = "the component")]
        [DataRow("public class Outer { [Component(Layout = ComponentLayout.Columns)] public partial struct Body { public double X; } }", "Game.Outer.Body", "Game.Outer",
            DisplayName = "a containing type")]
        public void Analyze_ColumnarComponentNotPartial_ReportsSecs017(string declaration, string component, string nonPartial)
        {
            var result = GeneratorTestHost.Run("using StarEcs;\nnamespace Game;\n" + declaration);

            var diagnostic = result.Diagnostics.Single(static diagnostic => diagnostic.Id == "SECS017");
            Assert.Contains($"'{component}'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Contains($"'{nonPartial}' must be declared partial", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", "ref Body body", DisplayName = "ref")]
        [DataRow("[Query(typeof(Ship))]", "in Body body", DisplayName = "in")]
        [DataRow("[Query]", "ref Body body", DisplayName = "argument-free ref")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch batch, Span<Body> bodies", DisplayName = "span")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch batch, ReadOnlySpan<Body> bodies", DisplayName = "read-only span")]
        public void Analyze_ColumnarComponentAsAStructQueryParameter_ReportsSecs018(string attribute, string parameters)
        {
            var result = RunQuery(attribute, parameters);

            var diagnostic = result.Diagnostics.Single(static diagnostic => diagnostic.Id.StartsWith("SECS", StringComparison.Ordinal));
            Assert.AreEqual("SECS018", diagnostic.Id);
            Assert.Contains("Body.Ref", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Contains("Body.Columns", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("Entity<TWorld, Ship>", DisplayName = "typed handle")]
        [DataRow("Entity<TWorld>", DisplayName = "world handle")]
        [DataRow("Entity", DisplayName = "plain handle")]
        [DataRow("IEntity", DisplayName = "interface")]
        public void Analyze_GetOfAColumnarComponent_ReportsSecs018OnEveryHandle(string handle)
        {
            var result = GeneratorTestHost.Run(Schema + $$"""

                public static class Use
                {
                    public static double Read<TWorld>({{handle}} entity) where TWorld : struct, IWorld => entity.Get<Body>().Y;
                }
                """);

            var diagnostic = result.Diagnostics.Single(static diagnostic => diagnostic.Id.StartsWith("SECS", StringComparison.Ordinal));
            Assert.AreEqual("SECS018", diagnostic.Id);
            Assert.Contains("Body.Of(entity)", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", "Entity<TWorld, Ship> ship, Body.Ref body, ref Plain plain, float delta", "Body.Ref", "__starEcsView0.__StarEcsOffset(__starEcsGroup + 1)",
            DisplayName = "per-entity Ref")]
        [DataRow("[Query]", "Body.ReadOnlyRef body", "Body.ReadOnlyRef", "__starEcsView0.__StarEcsOffset(__starEcsIndex)", DisplayName = "argument-free ReadOnlyRef")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch batch, Body.Columns bodies, Span<Plain> plains", "Body.Columns", "CreatePiece(_component0, batch)",
            DisplayName = "vectorized Columns")]
        [DataRow("[VectorizedQuery(VectorSize = 8)]", "QueryBatch batch, Body.ReadOnlyColumns bodies", "Body.ReadOnlyColumns", "CreatePiece(_component0, batch)",
            DisplayName = "argument-free ReadOnlyColumns")]
        public void Generate_QueryTakingAColumnarView_PassesTheViewOverTheColumns(string attribute, string parameters, string view, string reach)
        {
            var result = RunQuery(attribute, parameters);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            Assert.Contains("global::StarEcs.GeneratedColumns.GetColumns<TWorld, ", source);
            Assert.Contains("private readonly global::StarEcs.ColumnSet _component0;", source);
            Assert.Contains("new global::Game." + view + "(global::StarEcs.GeneratedColumns.", source);
            Assert.Contains(reach, source);
            Assert.IsFalse(source.Contains("__starEcsRef0", StringComparison.Ordinal));
        }

        [TestMethod]
        [DataRow("Body.Ref body", "Body.Ref", DisplayName = "Ref")]
        [DataRow("Body.ReadOnlyRef body", "Body.ReadOnlyRef", DisplayName = "ReadOnlyRef")]
        public void Generate_PerEntityQueryTakingARefView_CreatesTheViewOncePerWordAndOffsetsItToEachSlot(string parameters, string view)
        {
            var result = RunQuery("[Query(typeof(Ship))]", parameters);

            GeneratorAssert.NoCompilationErrors(result);
            string source = result.GeneratedSource;
            var creation = "var __starEcsView0 = new global::Game." + view + "(global::StarEcs.GeneratedColumns.CreateSlot(_component0, first, 64));";
            Assert.AreEqual(1, Occurrences(source, creation));

            // Eight unrolled slots of a full word, and one for each set bit of any other.
            Assert.AreEqual(9, Occurrences(source, "__starEcsView0.__StarEcsOffset("));
        }

        private static int Occurrences(string source, string text) => (source.Length - source.Replace(text, string.Empty, StringComparison.Ordinal).Length) / text.Length;

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", "Body.Columns bodies", "Body.Columns", "[Query]", "Body.Ref or Body.ReadOnlyRef", DisplayName = "Columns per entity")]
        [DataRow("[Query(typeof(Ship))]", "Body.ReadOnlyColumns bodies", "Body.ReadOnlyColumns", "[Query]", "Body.Ref or Body.ReadOnlyRef", DisplayName = "ReadOnlyColumns per entity")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch batch, Body.Ref body", "Body.Ref", "[VectorizedQuery]", "Body.Columns or Body.ReadOnlyColumns",
            DisplayName = "Ref vectorized")]
        [DataRow("[VectorizedQuery(typeof(Ship), VectorSize = 8)]", "QueryBatch batch, Body.ReadOnlyRef body", "Body.ReadOnlyRef", "[VectorizedQuery]",
            "Body.Columns or Body.ReadOnlyColumns", DisplayName = "ReadOnlyRef vectorized")]
        public void Analyze_ColumnarViewInTheWrongQueryForm_ReportsSecs019(string attribute, string parameters, string view, string form, string expected)
        {
            var result = RunQuery(attribute, parameters);

            var diagnostic = result.Diagnostics.Single(static diagnostic => diagnostic.Id.StartsWith("SECS", StringComparison.Ordinal));
            Assert.AreEqual("SECS019", diagnostic.Id);
            Assert.Contains($"takes {view}, which a {form} cannot pass; take {expected}", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship))]", "Body.Ref first, Body.ReadOnlyRef second", "SECS009", DisplayName = "bound twice")]
        [DataRow("[Query(typeof(Ship))]", "ref Body.Ref body", "SECS008", DisplayName = "by reference")]
        [DataRow("[Query(typeof(Wall))]", "Body.Ref body", "SECS008", DisplayName = "archetype lacks it")]
        [DataRow("[Query(typeof(Ship)), Without(typeof(Body))]", "Body.Ref body", "SECS014", DisplayName = "also excluded")]
        public void Analyze_InvalidColumnarView_ReportsTheComponentRule(string attribute, string parameters, string id)
        {
            var result = RunQuery(attribute, parameters);

            Assert.AreEqual(id, result.Diagnostics.First(static diagnostic => diagnostic.Id.StartsWith("SECS", StringComparison.Ordinal)).Id);
        }

        [TestMethod]
        public void Analyze_SetAndReadOfAColumnarComponent_ReportsNothing()
        {
            var result = GeneratorTestHost.Run(Schema + """

                public static class Use
                {
                    public static Body Copy<TWorld>(Entity<TWorld, Ship> ship, Entity<TWorld> any, Entity plain) where TWorld : struct, IWorld
                    {
                        ship.Set(new Body { Y = 1 });
                        any.Set<Body>(default);
                        plain.Set(ship.Read<Body>());
                        return any.Read<Body>();
                    }
                }
                """);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
        }

        [TestMethod]
        [DataRow("ship.Set(default);", DisplayName = "uninferred default literal")]
        [DataRow("Action<Body> action = ship.Set;", DisplayName = "incompatible method group")]
        public void Analyze_UninferredSetCall_ReportsNoFalseSecs005(string statement)
        {
            var result = GeneratorTestHost.Run(Schema + $$"""

                public static class Use
                {
                    public static void Call<TWorld>(Entity<TWorld, Ship> ship) where TWorld : struct, IWorld
                    {
                        {{statement}}
                    }
                }
                """);

            Assert.DoesNotContain(static diagnostic => diagnostic.Id == "SECS005", result.Diagnostics, string.Join(Environment.NewLine, result.Diagnostics));
        }

        public TestContext TestContext { get; set; }
    }
}
