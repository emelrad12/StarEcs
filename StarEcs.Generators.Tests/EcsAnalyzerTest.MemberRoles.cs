using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Generators.Tests;

public partial class EcsAnalyzerTest
{
    private const string MemberRoleDiagnostic = "SECS022";

    /// <summary>A type passed as a component is one and a type passed as a tag is one, also on the handles whose archetype is not known at compile time.</summary>
    [TestClass]
    public class MemberRoles
    {
        [TestMethod]
        [DataRow("plain.Get<Position>().X = 1; plain.Set(new Position()); _ = plain.Read<Position>(); _ = plain.Has<Position>();", DisplayName = "components, plain handle")]
        [DataRow("world.Get<Position>().X = 1; world.Set(new Position()); _ = world.Read<Position>(); _ = world.Has<Position>();", DisplayName = "components, world handle")]
        [DataRow("plain.SetTag<Dead>(); plain.ClearTag<Dead>(); _ = plain.HasTag<Dead>(); _ = plain.ArchetypeHasTag<Dead>();", DisplayName = "tags, plain handle")]
        [DataRow("world.SetTag<Dead>(); world.ClearTag<Dead>(); _ = world.HasTag<Dead>(); _ = world.ArchetypeHasTag<Dead>();", DisplayName = "tags, world handle")]
        [DataRow("_ = typed.Has<Position>(); _ = typed.ArchetypeHasTag<Dead>();", DisplayName = "questions, typed handle")]
        [DataRow("_ = Helper.Read<Position>(plain); _ = Helper.ReadAny<Entity<TWorld>, Position>(world);", DisplayName = "generic helpers")]
        public void Analyze_AccessInTheRightRole_ReportsNothing(string body)
        {
            var result = Run(body);

            GeneratorAssert.NoCompilationErrors(result);
            GeneratorAssert.NoStarEcsDiagnostics(result);
        }

        [TestMethod]
        [DataRow("plain.Get<int>() = 1;", "'int' cannot be used with 'Get' because it is not marked [Component]", DisplayName = "plain Get of an int")]
        [DataRow("world.Set(5f);", "'float' cannot be used with 'Set' because it is not marked [Component]", DisplayName = "inferred world Set of a float")]
        [DataRow("world.Set<Unmarked>(default);", "'Unmarked' cannot be used with 'Set' because it is not marked [Component]", DisplayName = "world Set of an unmarked struct")]
        [DataRow("_ = world.Read<Dead>();", "'Dead' cannot be used with 'Read' because it is a tag, not a component", DisplayName = "world Read of a tag")]
        [DataRow("_ = plain.Has<Dead>();", "'Dead' cannot be used with 'Has' because it is a tag, not a component", DisplayName = "plain Has of a tag")]
        [DataRow("_ = typed.Has<Dead>();", "'Dead' cannot be used with 'Has' because it is a tag, not a component", DisplayName = "typed Has of a tag")]
        [DataRow("_ = plain.HasTag<Position>();", "'Position' cannot be used with 'HasTag' because it is not marked [Tag]", DisplayName = "plain HasTag of a component")]
        [DataRow("world.SetTag<Position>();", "'Position' cannot be used with 'SetTag' because it is not marked [Tag]", DisplayName = "world SetTag of a component")]
        [DataRow("world.ClearTag<bool>();", "'bool' cannot be used with 'ClearTag' because it is not marked [Tag]", DisplayName = "world ClearTag of a bool")]
        [DataRow("_ = typed.ArchetypeHasTag<Position>();", "'Position' cannot be used with 'ArchetypeHasTag' because it is not marked [Tag]", DisplayName = "typed ArchetypeHasTag of a component")]
        [DataRow("System.Func<int> read = plain.Read<int>;", "'int' cannot be used with 'Read' because it is not marked [Component]", DisplayName = "method group")]
        [DataRow("Entity? maybe = plain; _ = maybe?.Has<int>();", "'int' cannot be used with 'Has' because it is not marked [Component]", DisplayName = "conditional access")]
        public void Analyze_AccessInTheWrongRole_ReportsIt(string body, string message)
        {
            var diagnostic = Assert.ContainsSingle(Run(body).AnalyzerDiagnostics);

            Assert.AreEqual(MemberRoleDiagnostic, diagnostic.Id);
            Assert.AreEqual(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.IsTrue(diagnostic.Location.IsInSource);
        }

        [TestMethod]
        public void Analyze_ReadOnlyWorldEntityReadingANonComponent_ReportsIt()
        {
            var result = GeneratorTestHost.Run("""
                using StarEcs;
                [Component] public struct Hull : IComponentValidator<Hull>
                {
                    public static void Validate<TWorld>(in Hull hull, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld => _ = entity.Read<int>();
                }
                """);

            Assert.AreEqual(MemberRoleDiagnostic, Assert.ContainsSingle(result.AnalyzerDiagnostics).Id);
        }

        [TestMethod]
        public void Analyze_TypedHandleGetOfANonComponent_ReportsOnlyTheMembership()
        {
            Assert.AreEqual("SECS005", Assert.ContainsSingle(Run("typed.Get<int>() = 1;").AnalyzerDiagnostics).Id);
        }

        private static GeneratorTestResult Run(string body) => GeneratorTestHost.Run($$"""
            using StarEcs;
            [Component] public struct Position { public float X; }
            [Tag] public struct Dead;
            public struct Unmarked;
            [WithComponent(typeof(Position)), WithTag(typeof(Dead))] public struct Ship : IArchetype;
            public static class Helper
            {
                public static TComponent Read<TComponent>(Entity entity) where TComponent : struct => entity.Read<TComponent>();
                public static TComponent ReadAny<TEntity, TComponent>(TEntity entity) where TEntity : struct, IEntity where TComponent : struct => entity.Read<TComponent>();
            }
            public static class Access
            {
                public static void Run<TWorld>(Entity plain, Entity<TWorld> world, Entity<TWorld, Ship> typed) where TWorld : struct, IWorld
                {
                    {{body}}
                }
            }
            """);
    }
}
