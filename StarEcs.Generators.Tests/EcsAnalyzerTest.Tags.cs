using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

/// <summary>
/// The analyzer proves typed tag access and named-query tag filters the way it proves component access. Every snippet declares
/// <c>Game.Ship</c> and the tags <c>Game.Dead</c> and <c>Game.Other</c>; only the declarations under test give the ship a tag.
/// </summary>
public partial class EcsAnalyzerTest
{
    private const string TagMembershipDiagnostic = "SECS015";
    private const string InvalidTagFilterDiagnostic = "SECS016";
    private const string RepeatedAttributeTypeDiagnostic = "SECS011";
    private const string GroupCycleDiagnostic = "SECS013";
    private const string ComponentMembershipDiagnostic = "SECS005";
    private const string InvalidAttributeTargetDiagnostic = "CS0592";

    [TestClass]
    public class TagMembership
    {
        [TestMethod]
        [DataRow("[WithTag(typeof(Dead))] public struct Ship : IArchetype;", DisplayName = "own [WithTag]")]
        [DataRow("[ComponentGroup, WithTag(typeof(Dead))] public struct Body; [WithGroup(typeof(Body))] public struct Ship : IArchetype;", DisplayName = "group")]
        [DataRow("[ComponentGroup, WithTag(typeof(Dead))] public struct Inner; [ComponentGroup, WithGroup(typeof(Inner))] public struct Outer; " +
            "[WithGroup(typeof(Outer))] public struct Ship : IArchetype;", DisplayName = "nested group")]
        [DataRow("public struct Ship : IArchetype; [Tag, PartOf(typeof(Ship))] public struct Marked;", DisplayName = "tag's [PartOf]")]
        [DataRow("public struct Ship : IArchetype; [ComponentGroup, PartOf(typeof(Ship)), WithTag(typeof(Dead))] public struct Extras;", DisplayName = "group's [PartOf]")]
        public void Analyze_TypedTagAccessProvenThroughEachPath_ReportsNothing(string declarations)
        {
            string tag = declarations.Contains("Marked", StringComparison.Ordinal) ? "Marked" : "Dead";

            var result = GeneratorTestHost.Run(TagSnippet(declarations, $"ship.SetTag<{tag}>(); ship.ClearTag<{tag}>(); return ship.HasTag<{tag}>();"));

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
        }

        [TestMethod]
        [DataRow("[Tag, PartOf(typeof(Game.Ship))] public struct Dead;", DisplayName = "tag naming the archetype")]
        [DataRow("[Tag] public struct Dead; [ComponentGroup, PartOf(typeof(Game.Ship)), WithTag(typeof(Dead))] public struct Flags;", DisplayName = "group naming the archetype")]
        public void Analyze_TypedTagAccessToATagAModAddsToAReferencedArchetype_ReportsNothing(string modDeclarations)
        {
            var game = GeneratorTestHost.CompileReference("Game", "namespace Game; public struct Ship : StarEcs.IArchetype;");
            var mod = GeneratorTestHost.CompileReference("Mod", "using StarEcs; namespace Mod; " + modDeclarations, game);

            var result = GeneratorTestHost.Run("""
                using StarEcs;
                public static class Access
                {
                    public static bool Read<TWorld>(Entity<TWorld, Game.Ship> ship) where TWorld : struct, IWorld => ship.HasTag<Mod.Dead>();
                }
                """, game, mod);

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
        }

        [TestMethod]
        [DataRow("return ship.HasTag<Other>();", DisplayName = "HasTag")]
        [DataRow("ship.SetTag<Other>(); return true;", DisplayName = "SetTag")]
        [DataRow("ship.ClearTag<Other>(); return true;", DisplayName = "ClearTag")]
        [DataRow("return ship.HasTag<Position>();", DisplayName = "a component")]
        public void Analyze_TypedTagAccessTheArchetypeLacks_ReportsSecs015(string body)
        {
            var result = GeneratorTestHost.Run(TagSnippet("[WithTag(typeof(Dead)), WithComponent(typeof(Position))] public struct Ship : IArchetype;", body));

            Assert.AreEqual(TagMembershipDiagnostic, result.AnalyzerDiagnostics.Single().Id);
        }

        [TestMethod]
        public void Analyze_TypedArchetypeHasTag_IsNotProven()
        {
            var result = GeneratorTestHost.Run(TagSnippet("public struct Ship : IArchetype;", "return ship.ArchetypeHasTag<Other>();"));

            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        public void Analyze_TypedTagAccessWithAnUnresolvedTypeParameter_ReportsSecs015()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                namespace Game;
                [Tag] public struct Dead;
                [WithTag(typeof(Dead))] public struct Ship : IArchetype;
                public static class Access
                {
                    public static bool Read<TWorld, TTag>(Entity<TWorld, Ship> ship) where TWorld : struct, IWorld where TTag : struct => ship.HasTag<TTag>();
                }
                """);

            Assert.AreEqual(TagMembershipDiagnostic, result.AnalyzerDiagnostics.Single().Id);
        }

        [TestMethod]
        [DataRow("System.Action set = ship.SetTag<Other>; return true;", DisplayName = "method group")]
        [DataRow("Entity<TWorld, Ship>? maybe = ship; return maybe?.HasTag<Other>() ?? false;", DisplayName = "conditional access")]
        public void Analyze_TypedTagAccessThroughAMethodGroupOrConditionalAccess_ReportsSecs015(string body)
        {
            var result = GeneratorTestHost.Run(TagSnippet("public struct Ship : IArchetype;", body));

            Assert.AreEqual(TagMembershipDiagnostic, result.AnalyzerDiagnostics.Single().Id);
        }

        [TestMethod]
        public void Analyze_RuntimeCheckedHandleTagAccess_ReportsNothing()
        {
            var result = GeneratorTestHost.Run(TagSnippet("public struct Ship : IArchetype;",
                "Entity<TWorld> world = ship; Entity plain = ship; world.SetTag<Other>(); return plain.HasTag<Other>();"));

            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        public void Analyze_TagThroughAGroupCycle_ReportsGroupCycle()
        {
            var result = GeneratorTestHost.Run(TagSnippet(
                "[ComponentGroup, WithGroup(typeof(B)), WithTag(typeof(Dead))] public struct A; [ComponentGroup, WithGroup(typeof(A))] public struct B; " +
                "[WithGroup(typeof(A))] public struct Ship : IArchetype;", "return ship.HasTag<Dead>();"));

            Assert.AreEqual(GroupCycleDiagnostic, result.AnalyzerDiagnostics.Single(static diagnostic => diagnostic.Id != SchemaDeclarationDiagnostic).Id);
        }

        [TestMethod]
        public void Analyze_GetOfATagCarryingPartOf_ReportsSecs005()
        {
            var result = GeneratorTestHost.Run(TagSnippet("public struct Ship : IArchetype; [Tag, PartOf(typeof(Ship))] public struct Marked;",
                "ship.Get<Marked>(); return true;"));

            Assert.AreEqual(ComponentMembershipDiagnostic, result.AnalyzerDiagnostics.Single().Id);
        }

        [TestMethod]
        [DataRow("[PartOf(typeof(Ship))] public struct Cargo;", DisplayName = "[PartOf] alone")]
        [DataRow("[ComponentGroup, PartOf(typeof(Ship)), WithComponent(typeof(Position))] public struct Cargo;", DisplayName = "group")]
        public void Analyze_GetOfAPartOfTypeWithoutComponent_ReportsSecs005(string declaration)
        {
            var result = GeneratorTestHost.Run(TagSnippet("public struct Ship : IArchetype; " + declaration, "ship.Get<Cargo>(); return true;"));

            Assert.AreEqual(ComponentMembershipDiagnostic, result.AnalyzerDiagnostics.Single(static diagnostic => diagnostic.Id != SchemaDeclarationDiagnostic).Id);
        }

        [TestMethod]
        public void Analyze_GetOfAComponentCarryingPartOf_ReportsNothing()
        {
            var result = GeneratorTestHost.Run(TagSnippet("public struct Ship : IArchetype; [Component, PartOf(typeof(Ship))] public struct Cargo;", "ship.Get<Cargo>(); return true;"));

            GeneratorAssert.NoStarEcsDiagnostics(result);
        }
    }

    [TestClass]
    public class TagFilters
    {
        private const string Schema = "[Tag] public struct Dead; [Tag] public struct Other; [Component] public struct Position; " +
            "[WithComponent(typeof(Position)), WithTag(typeof(Dead))] public struct Ship : IArchetype; [WithComponent(typeof(Position))] public struct Wall : IArchetype;";

        [TestMethod]
        [DataRow("[Query(typeof(Ship)), IfTag(typeof(Dead))]", DisplayName = "named, [IfTag]")]
        [DataRow("[Query(typeof(Ship)), IfNotTag(typeof(Dead))]", DisplayName = "named, [IfNotTag]")]
        [DataRow("[Query, IfTag(typeof(Dead)), IfNotTag(typeof(Other))]", DisplayName = "argument-free, any tag")]
        public void Analyze_ValidTagFilter_ReportsNothing(string attributes)
        {
            var result = GeneratorTestHost.Run(QuerySnippet(attributes));

            GeneratorAssert.NoStarEcsDiagnostics(result);
            GeneratorAssert.NoCompilationErrors(result);
        }

        [TestMethod]
        [DataRow("[Query(typeof(Ship), typeof(Wall)), IfTag(typeof(Dead))]", DisplayName = "[IfTag] one named archetype lacks")]
        [DataRow("[Query(typeof(Ship)), IfNotTag(typeof(Other))]", DisplayName = "[IfNotTag] the archetype lacks")]
        public void Analyze_NamedQueryFilterAnArchetypeLacks_ReportsSecs015(string attributes)
        {
            var result = GeneratorTestHost.Run(QuerySnippet(attributes));

            Assert.AreEqual(TagMembershipDiagnostic, result.AnalyzerDiagnostics.Single().Id);
        }

        [TestMethod]
        [DataRow("[Query, IfTag(typeof(Position))]", "is not a tag", DisplayName = "[IfTag] naming a component")]
        [DataRow("[Query, IfNotTag(typeof(int))]", "is not a tag", DisplayName = "[IfNotTag] naming a plain struct")]
        [DataRow("[Query, IfTag(typeof(string))]", "is not a tag", DisplayName = "[IfTag] naming a class")]
        [DataRow("[Query, IfTag]", "must name a tag", DisplayName = "empty [IfTag]")]
        [DataRow("[Query, IfNotTag(null)]", "is not a tag", DisplayName = "null [IfNotTag]")]
        public void Analyze_InvalidFilter_ReportsSecs016(string attributes, string rule)
        {
            var result = GeneratorTestHost.Run(QuerySnippet(attributes));

            Diagnostic diagnostic = result.AnalyzerDiagnostics.Single();
            Assert.AreEqual(InvalidTagFilterDiagnostic, diagnostic.Id);
            Assert.Contains(rule, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("[Query, IfTag(typeof(Dead), typeof(Dead))]", DisplayName = "within [IfTag]")]
        [DataRow("[Query, IfNotTag(typeof(Dead)), IfNotTag(typeof(Dead))]", DisplayName = "within [IfNotTag]")]
        [DataRow("[Query, IfTag(typeof(Dead)), IfNotTag(typeof(Dead))]", DisplayName = "across the two")]
        public void Analyze_RepeatedFilterTag_ReportsSecs011(string attributes)
        {
            var result = GeneratorTestHost.Run(QuerySnippet(attributes));

            Diagnostic diagnostic = result.AnalyzerDiagnostics.Single();
            Assert.AreEqual(RepeatedAttributeTypeDiagnostic, diagnostic.Id);
            Assert.EndsWith("names type 'Game.Dead' more than once in [IfTag] and [IfNotTag]", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("[IfTag(typeof(Dead))]", DisplayName = "[IfTag]")]
        [DataRow("[IfNotTag(typeof(Dead))]", DisplayName = "[IfNotTag]")]
        public void Analyze_FilterOnAMethodWithoutQuery_ReportsSecs016(string attribute)
        {
            var result = GeneratorTestHost.Run(QuerySnippet(attribute));

            Diagnostic diagnostic = result.AnalyzerDiagnostics.Single();
            Assert.AreEqual(InvalidTagFilterDiagnostic, diagnostic.Id);
            Assert.Contains("only on a [Query]", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        }

        [TestMethod]
        [DataRow("[WithTag(typeof(Dead))] public static void Callback() { }", DisplayName = "[WithTag] on a method")]
        [DataRow("[IfTag(typeof(Dead))] public struct Filtered;", DisplayName = "[IfTag] on a struct")]
        [DataRow("[IfNotTag(typeof(Dead))] public struct Filtered;", DisplayName = "[IfNotTag] on a struct")]
        public void Attribute_OnTheWrongTarget_DoesNotCompile(string member)
        {
            var result = GeneratorTestHost.Run("using StarEcs; namespace Game; [Tag] public struct Dead; public static class Holder { " + member + " }");

            Assert.IsTrue(result.Compilation.GetDiagnostics(TestContext.CancellationToken).Any(static diagnostic => diagnostic.Id == InvalidAttributeTargetDiagnostic));
        }

        private static string QuerySnippet(string attributes) => $$"""
            using StarEcs;
            namespace Game;
            {{Schema}}
            public static partial class QuerySystem
            {
                {{attributes}} private static void Move<TWorld>(ref Position position) where TWorld : struct, IWorld { }
            }
            """;

        public TestContext TestContext { get; set; }
    }

    /// <summary>A snippet with the two tags, the declarations under test, a component, and a typed-handle method whose body is <paramref name="body"/>.</summary>
    private static string TagSnippet(string declarations, string body) => $$"""
        using StarEcs;
        namespace Game;
        [Tag] public struct Dead;
        [Tag] public struct Other;
        [Component] public struct Position;
        {{declarations}}
        public static class Access
        {
            public static bool Run<TWorld>(Entity<TWorld, Ship> ship) where TWorld : struct, IWorld
            {
                {{body}}
            }
        }
        """;
}
