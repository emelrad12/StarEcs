using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

/// <summary>The world handle <see cref="Entity{TWorld}"/>. The behaviors it shares with the other handles are in <see cref="EntityFamilyTest"/>.</summary>
public class WorldEntityTest
{
    [TestClass]
    public class Get
    {
        [TestMethod]
        public void Get_ComponentOfTheArchetype_ReturnsTheSameSlotAsTypedAccess()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GetWorld>();
            var ship = global::StarEcs.Ecs.Spawn<GetWorld, GameShip>().Commit();
            Entity<GetWorld> entity = ship;

            entity.Get<ModShield>().Strength = 9;

            Assert.AreEqual(9, ship.Get<ModShield>().Strength);
        }

        [TestMethod]
        public void Get_AfterTheArchetypeGrows_ReadsTheGrownArray()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GrowthWorld>();
            Entity<GrowthWorld> first = global::StarEcs.Ecs.Spawn<GrowthWorld, GameWall>().Commit();
            first.Get<LibraryPosition>().X = 3;
            Entity<GrowthWorld, GameWall> last = default;
            for (var index = 0; index < 40; index++)
            {
                last = global::StarEcs.Ecs.Spawn<GrowthWorld, GameWall>().Commit();
            }

            last.Get<LibraryPosition>().X = 4;
            Entity<GrowthWorld> lastAny = last;

            Assert.AreEqual(3, first.Get<LibraryPosition>().X);
            Assert.AreEqual(4, lastAny.Get<LibraryPosition>().X);
        }

        [TestMethod]
        public void Get_ComponentTheArchetypeLacks_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LackingWorld>();
            Entity<LackingWorld> wall = global::StarEcs.Ecs.Spawn<LackingWorld, GameWall>().Commit();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => wall.Get<GameHealth>());
            Assert.Contains(nameof(GameHealth), failure.Message);
        }

        private readonly struct GetWorld : IWorld;

        private readonly struct GrowthWorld : IWorld;

        private readonly struct LackingWorld : IWorld;
    }

    [TestClass]
    public class Has
    {
        [TestMethod]
        public void Has_ComponentOfTheArchetype_ReturnsTrue()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<HasWorld>();
            Entity<HasWorld> entity = global::StarEcs.Ecs.Spawn<HasWorld, GameShip>().Commit();

            Assert.IsTrue(entity.Has<GameHealth>());
        }

        [TestMethod]
        public void Has_ComponentTheArchetypeLacks_ReturnsFalse()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            Entity<LacksWorld> entity = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>().Commit();

            Assert.IsFalse(entity.Has<GameHealth>());
        }

        [TestMethod]
        public void Has_TypeThatIsNoComponentAnywhere_ReturnsFalse()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NoComponentWorld>();
            Entity<NoComponentWorld> entity = global::StarEcs.Ecs.Spawn<NoComponentWorld, GameShip>().Commit();

#pragma warning disable SECS022 // A generic helper can ask about any type, which only the runtime sees.
            Assert.IsFalse(entity.Has<Vector2>());
#pragma warning restore SECS022
        }

        private readonly struct HasWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct NoComponentWorld : IWorld;
    }

    [TestClass]
    public class As
    {
        [TestMethod]
        public void As_TheEntitysArchetype_ReturnsTheTypedEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<AsWorld>();
            var ship = global::StarEcs.Ecs.Spawn<AsWorld, GameShip>().Commit();
            Entity<AsWorld> entity = ship;

            Assert.AreEqual(ship, entity.As<GameShip>());
        }

        [TestMethod]
        public void As_AnotherArchetype_ThrowsNamingBothArchetypes()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<MismatchWorld>();
            Entity<MismatchWorld> entity = global::StarEcs.Ecs.Spawn<MismatchWorld, GameShip>().Commit();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => entity.As<GameWall>());
            Assert.Contains(nameof(GameShip), failure.Message);
            Assert.Contains(nameof(GameWall), failure.Message);
        }

        [TestMethod]
        public void As_ArchetypeOutsideTheSchema_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<StrayWorld>();
            Entity<StrayWorld> entity = global::StarEcs.Ecs.Spawn<StrayWorld, GameShip>().Commit();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => entity.As<LibraryStray>());
            Assert.Contains(nameof(LibraryStray), failure.Message);
        }

        [TestMethod]
        public void As_DefaultHandle_ReturnsTheDefaultTypedEntity()
        {
            Entity<NoneWorld> entity = default;

            Assert.IsTrue(entity.As<GameShip>().IsNone);
        }

        private readonly struct AsWorld : IWorld;

        private readonly struct MismatchWorld : IWorld;

        private readonly struct StrayWorld : IWorld;

        private readonly struct NoneWorld : IWorld;
    }

    [TestClass]
    public class TryAs
    {
        [TestMethod]
        public void TryAs_TheEntitysArchetype_ReturnsTheTypedEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TryAsWorld>();
            var ship = global::StarEcs.Ecs.Spawn<TryAsWorld, GameShip>().Commit();
            Entity<TryAsWorld> entity = ship;

            Assert.IsTrue(entity.TryAs<GameShip>(out var typed));
            Assert.AreEqual(ship.Slot, typed.Slot);
            Assert.AreEqual(ship.Generation, typed.Generation);
            Assert.IsFalse(entity.TryAs<GameWall>(out _));
        }

        [TestMethod]
        public void TryAs_ArchetypeOutsideTheSchema_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<StrayWorld>();
            Entity<StrayWorld> entity = global::StarEcs.Ecs.Spawn<StrayWorld, GameShip>().Commit();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => entity.TryAs<LibraryStray>(out _));
            Assert.Contains(nameof(LibraryStray), failure.Message);
        }

        [TestMethod]
        public void TryAs_DefaultHandle_ReturnsTrueWithTheDefaultTypedEntity()
        {
            Entity<NoneWorld> entity = default;

            Assert.IsTrue(entity.TryAs<GameShip>(out var typed));
            Assert.IsTrue(typed.IsNone);
        }

        private readonly struct TryAsWorld : IWorld;

        private readonly struct StrayWorld : IWorld;

        private readonly struct NoneWorld : IWorld;
    }

    [TestClass]
    public class DefaultHandle
    {
        [TestMethod]
        public void IsAlive_DefaultHandle_ReturnsFalse() => Assert.IsFalse(default(Entity<DefaultWorld>).IsAlive);

        [TestMethod]
        public void HasAndGet_DefaultHandle_Throw()
        {
            Entity<DefaultWorld> entity = default;

            Assert.ThrowsExactly<InvalidOperationException>(() => entity.Has<GameHealth>());
            Assert.ThrowsExactly<InvalidOperationException>(() => entity.Get<GameHealth>());
        }

        private readonly struct DefaultWorld : IWorld;
    }

    [TestClass]
    public class IsAlive
    {
        [TestMethod]
        public void IsAlive_DestroyedEntity_ReturnsFalse()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<AliveWorld>();
            var ship = global::StarEcs.Ecs.Spawn<AliveWorld, GameShip>().Commit();
            Entity<AliveWorld> entity = ship;

            Assert.IsTrue(entity.IsAlive);
            global::StarEcs.Ecs.Destroy(ship);
            Assert.IsFalse(entity.IsAlive);
        }

        private readonly struct AliveWorld : IWorld;
    }

    [TestClass]
    public class Equality
    {
        [TestMethod]
        public void Equals_SameEntityConvertedTwice_IsEqualAndOthersAreNot()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<EqualityWorld>();
            var ship = global::StarEcs.Ecs.Spawn<EqualityWorld, GameShip>().Commit();
            var wall = global::StarEcs.Ecs.Spawn<EqualityWorld, GameWall>().Commit();
            Entity<EqualityWorld> first = ship;
            Entity<EqualityWorld> second = ship;
            Entity<EqualityWorld> other = wall;

            Assert.IsTrue(first == second);
            Assert.AreEqual(first.GetHashCode(), second.GetHashCode());
            Assert.IsTrue(first != other);
        }

        private readonly struct EqualityWorld : IWorld;
    }
}
