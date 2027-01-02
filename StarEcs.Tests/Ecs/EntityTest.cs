using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// The plain <see cref="Entity"/>: narrowing to the faster handles, and what it does without a compile-time world. The behaviors it shares with the other
/// handles are in <see cref="EntityFamilyTest"/>. A world outside the schema satisfies the <see cref="IWorld"/> constraint but has no runtime id, so it is
/// reached by reflection, as <see cref="ArchetypeIdTest"/> reaches a stray archetype.
/// </summary>
public class EntityTest
{
    private static readonly Type Stray = SchemaAssemblies.Load("public struct Stray : IWorld;")[0].GetType("Stray", throwOnError: true)!;

    [TestClass]
    public class As
    {
        [TestMethod]
        public void As_TheEntitysWorld_ReturnsTheWorldHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WorldMatchWorld>();
            var ship = global::StarEcs.Ecs.Spawn<WorldMatchWorld, GameShip>().Commit();
            Entity plain = ship;

            Assert.AreEqual<Entity<WorldMatchWorld>>(ship, plain.As<WorldMatchWorld>());
        }

        [TestMethod]
        public void As_TheEntitysWorldAndArchetype_ReturnsTheTypedHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TypedMatchWorld>();
            var ship = global::StarEcs.Ecs.Spawn<TypedMatchWorld, GameShip>().Commit();
            Entity plain = ship;

            Assert.AreEqual(ship, plain.As<TypedMatchWorld, GameShip>());
        }

        [TestMethod]
        public void As_AnotherWorld_ThrowsNamingBothWorlds()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OwnWorld>();
            Entity plain = global::StarEcs.Ecs.Spawn<OwnWorld, GameShip>().Commit();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => plain.As<OtherWorld>());
            Assert.Contains(nameof(OwnWorld), failure.Message);
            Assert.Contains(nameof(OtherWorld), failure.Message);
        }

        [TestMethod]
        public void As_AnotherArchetype_ThrowsNamingBothArchetypes()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ArchetypeWorld>();
            Entity plain = global::StarEcs.Ecs.Spawn<ArchetypeWorld, GameShip>().Commit();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => plain.As<ArchetypeWorld, GameWall>());
            Assert.Contains(nameof(GameShip), failure.Message);
            Assert.Contains(nameof(GameWall), failure.Message);
        }

        [TestMethod]
        public void As_AnotherWorldAndArchetype_ThrowsNamingBothWorlds()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TypedOwnWorld>();
            Entity plain = global::StarEcs.Ecs.Spawn<TypedOwnWorld, GameShip>().Commit();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => plain.As<TypedOtherWorld, GameWall>());
            Assert.Contains(nameof(TypedOwnWorld), failure.Message);
            Assert.Contains(nameof(TypedOtherWorld), failure.Message);
        }

        [TestMethod]
        public void As_DefaultHandle_ReturnsTheDefaultTarget()
        {
            Entity none = default;

            Assert.IsTrue(none.As<NoneWorld>().IsNone);
            Assert.IsTrue(none.As<NoneWorld, GameShip>().IsNone);
        }

        [TestMethod]
        public void As_WorldOutsideTheSchema_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<StrayWorld>();
            Entity plain = global::StarEcs.Ecs.Spawn<StrayWorld, GameShip>().Commit();
            MethodInfo narrow = typeof(Entity).GetMethods().Single(method => method.Name == nameof(Entity.As) && method.GetGenericArguments().Length == 1).MakeGenericMethod(Stray);

            var failure = Assert.ThrowsExactly<TargetInvocationException>(() => narrow.Invoke(plain, null));
            Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
            Assert.Contains("Stray", failure.InnerException!.Message);
            Assert.Contains("EcsSettings.Assemblies", failure.InnerException.Message);
        }

        private readonly struct WorldMatchWorld : IWorld;

        private readonly struct TypedMatchWorld : IWorld;

        private readonly struct OwnWorld : IWorld;

        private readonly struct OtherWorld : IWorld;

        private readonly struct TypedOwnWorld : IWorld;

        private readonly struct TypedOtherWorld : IWorld;

        private readonly struct ArchetypeWorld : IWorld;

        private readonly struct NoneWorld : IWorld;

        private readonly struct StrayWorld : IWorld;
    }

    [TestClass]
    public class TryAs
    {
        [TestMethod]
        public void TryAs_TheEntitysWorld_ReturnsTrueWithTheWorldHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WorldMatchWorld>();
            var ship = global::StarEcs.Ecs.Spawn<WorldMatchWorld, GameShip>().Commit();
            Entity plain = ship;

            Assert.IsTrue(plain.TryAs<WorldMatchWorld>(out var worldHandle));
            Assert.AreEqual<Entity<WorldMatchWorld>>(ship, worldHandle);
        }

        [TestMethod]
        public void TryAs_TheEntitysWorldAndArchetype_ReturnsTrueWithTheTypedHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TypedMatchWorld>();
            var ship = global::StarEcs.Ecs.Spawn<TypedMatchWorld, GameShip>().Commit();
            Entity plain = ship;

            Assert.IsTrue(plain.TryAs<TypedMatchWorld, GameShip>(out var typed));
            Assert.AreEqual(ship, typed);
        }

        [TestMethod]
        public void TryAs_AnotherWorldOrArchetype_ReturnsFalse()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OwnWorld>();
            Entity plain = global::StarEcs.Ecs.Spawn<OwnWorld, GameShip>().Commit();

            Assert.IsFalse(plain.TryAs<OtherWorld>(out _));
            Assert.IsFalse(plain.TryAs<OtherWorld, GameShip>(out _));
            Assert.IsFalse(plain.TryAs<OwnWorld, GameWall>(out _));
        }

        [TestMethod]
        public void TryAs_DefaultHandle_ReturnsTrueWithTheDefaultTarget()
        {
            Entity none = default;

            Assert.IsTrue(none.TryAs<NoneWorld>(out var worldHandle));
            Assert.IsTrue(worldHandle.IsNone);
            Assert.IsTrue(none.TryAs<NoneWorld, GameShip>(out var typed));
            Assert.IsTrue(typed.IsNone);
        }

        private readonly struct WorldMatchWorld : IWorld;

        private readonly struct TypedMatchWorld : IWorld;

        private readonly struct OwnWorld : IWorld;

        private readonly struct OtherWorld : IWorld;

        private readonly struct NoneWorld : IWorld;
    }

    [TestClass]
    public class Get
    {
        [TestMethod]
        public void Get_AfterTheArchetypeGrows_ReadsTheGrownArray()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GrowthWorld>();
            var typed = global::StarEcs.Ecs.Spawn<GrowthWorld, GameWall>().Commit();
            Entity first = typed;
            first.Get<LibraryPosition>().X = 3;
            var capacity = ArchetypeState<GrowthWorld, GameWall>.Generations.Length;
            Entity<GrowthWorld, GameWall> last;
            do
            {
                last = global::StarEcs.Ecs.Spawn<GrowthWorld, GameWall>().Commit();
            }
            while (ArchetypeState<GrowthWorld, GameWall>.Generations.Length == capacity);

            Assert.AreEqual(3, first.Get<LibraryPosition>().X);
            // Written through the typed handle, which reads the archetype's current array, so that a handle still reading the old one misses it.
            typed.Get<LibraryPosition>().X = 5;
            last.Get<LibraryPosition>().X = 4;
            Entity lastPlain = last;

            Assert.AreEqual(5, first.Get<LibraryPosition>().X);
            Assert.AreEqual(4, lastPlain.Get<LibraryPosition>().X);
        }

        private readonly struct GrowthWorld : IWorld;
    }

    /// <summary>After its world is disposed a plain handle fails as a world handle does: the world is not active. Each test disposes its world before it acts, so a failing arrange step leaks nothing.</summary>
    [TestClass]
    public class Lifetime
    {
        [TestMethod]
        public void IsAlive_AfterItsWorldIsDisposed_Throws()
        {
            Entity plain;
            using (var world = global::StarEcs.Ecs.CreateWorld<AliveWorld>())
            {
                plain = global::StarEcs.Ecs.Spawn<AliveWorld, GameShip>().Commit();
            }

            Assert.ThrowsExactly<InvalidOperationException>(() => plain.IsAlive);
        }

        [TestMethod]
        public void Get_AfterItsWorldIsDisposed_Throws()
        {
            Entity plain;
            using (var world = global::StarEcs.Ecs.CreateWorld<GetWorld>())
            {
                plain = global::StarEcs.Ecs.Spawn<GetWorld, GameShip>().Commit();
            }

            Assert.ThrowsExactly<InvalidOperationException>(() => plain.Get<GameHealth>());
        }

        [TestMethod]
        public void Destroy_AfterItsWorldIsDisposed_Throws()
        {
            Entity plain;
            using (var world = global::StarEcs.Ecs.CreateWorld<DestroyWorld>())
            {
                plain = global::StarEcs.Ecs.Spawn<DestroyWorld, GameShip>().Commit();
            }

            Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Destroy(plain));
        }

        private readonly struct AliveWorld : IWorld;

        private readonly struct GetWorld : IWorld;

        private readonly struct DestroyWorld : IWorld;
    }
}
