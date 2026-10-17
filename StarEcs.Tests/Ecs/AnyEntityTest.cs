using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

[TestClass]
public class AnyEntityTest
{
    [TestClass]
    public class Get
    {
        [TestMethod]
        public void Get_ComponentOfTheArchetype_ReturnsTheSameSlotAsTypedAccess()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GetWorld>();
            var ship = global::StarEcs.Ecs.Spawn<GetWorld, GameShip>();
            AnyEntity<GetWorld> entity = ship;

            entity.Get<ModShield>().Strength = 9;

            Assert.AreEqual(9, ship.Get<ModShield>().Strength);
        }

        [TestMethod]
        public void Get_AfterTheArchetypeGrows_ReadsTheGrownArray()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GrowthWorld>();
            AnyEntity<GrowthWorld> first = global::StarEcs.Ecs.Spawn<GrowthWorld, GameWall>();
            first.Get<LibraryPosition>().X = 3;
            Entity<GrowthWorld, GameWall> last = default;
            for (var index = 0; index < 40; index++)
            {
                last = global::StarEcs.Ecs.Spawn<GrowthWorld, GameWall>();
            }

            last.Get<LibraryPosition>().X = 4;
            AnyEntity<GrowthWorld> lastAny = last;

            Assert.AreEqual(3, first.Get<LibraryPosition>().X);
            Assert.AreEqual(4, lastAny.Get<LibraryPosition>().X);
        }

        [TestMethod]
        public void Get_ComponentTheArchetypeLacks_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LackingWorld>();
            AnyEntity<LackingWorld> wall = global::StarEcs.Ecs.Spawn<LackingWorld, GameWall>();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => wall.Get<GameHealth>());
            StringAssert.Contains(failure.Message, nameof(GameHealth));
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
            AnyEntity<HasWorld> entity = global::StarEcs.Ecs.Spawn<HasWorld, GameShip>();

            Assert.IsTrue(entity.Has<GameHealth>());
        }

        [TestMethod]
        public void Has_ComponentTheArchetypeLacks_ReturnsFalse()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            AnyEntity<LacksWorld> entity = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>();

            Assert.IsFalse(entity.Has<GameHealth>());
        }

        [TestMethod]
        public void Has_TypeThatIsNoComponentAnywhere_ReturnsFalse()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NoComponentWorld>();
            AnyEntity<NoComponentWorld> entity = global::StarEcs.Ecs.Spawn<NoComponentWorld, GameShip>();

            Assert.IsFalse(entity.Has<Vector2>());
        }

        private readonly struct HasWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct NoComponentWorld : IWorld;
    }

    [TestClass]
    public class TryAs
    {
        [TestMethod]
        public void TryAs_TheEntitysArchetype_ReturnsTheTypedEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TryAsWorld>();
            var ship = global::StarEcs.Ecs.Spawn<TryAsWorld, GameShip>();
            AnyEntity<TryAsWorld> entity = ship;

            Assert.IsTrue(entity.TryAs<GameShip>(out var typed));
            Assert.AreEqual(ship.Slot, typed.Slot);
            Assert.AreEqual(ship.Generation, typed.Generation);
            Assert.IsFalse(entity.TryAs<GameWall>(out _));
        }

        [TestMethod]
        public void TryAs_ArchetypeOutsideTheSchema_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<StrayWorld>();
            AnyEntity<StrayWorld> entity = global::StarEcs.Ecs.Spawn<StrayWorld, GameShip>();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => entity.TryAs<LibraryStray>(out _));
            StringAssert.Contains(failure.Message, nameof(LibraryStray));
        }

        private readonly struct TryAsWorld : IWorld;

        private readonly struct StrayWorld : IWorld;
    }

    [TestClass]
    public class DefaultHandle
    {
        [TestMethod]
        public void IsAlive_DefaultHandle_ReturnsFalse() => Assert.IsFalse(default(AnyEntity<DefaultWorld>).IsAlive);

        [TestMethod]
        public void HasGetAndTryAs_DefaultHandle_Throw()
        {
            AnyEntity<DefaultWorld> entity = default;

            Assert.ThrowsExactly<InvalidOperationException>(() => entity.Has<GameHealth>());
            Assert.ThrowsExactly<InvalidOperationException>(() => entity.Get<GameHealth>());
            Assert.ThrowsExactly<InvalidOperationException>(() => entity.TryAs<GameShip>(out _));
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
            var ship = global::StarEcs.Ecs.Spawn<AliveWorld, GameShip>();
            AnyEntity<AliveWorld> entity = ship;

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
            var ship = global::StarEcs.Ecs.Spawn<EqualityWorld, GameShip>();
            var wall = global::StarEcs.Ecs.Spawn<EqualityWorld, GameWall>();
            AnyEntity<EqualityWorld> first = ship;
            AnyEntity<EqualityWorld> second = ship;
            AnyEntity<EqualityWorld> other = wall;

            Assert.IsTrue(first == second);
            Assert.AreEqual(first.GetHashCode(), second.GetHashCode());
            Assert.IsTrue(first != other);
        }

        private readonly struct EqualityWorld : IWorld;
    }

    // MainWorld is shared with other test classes, so this one runs alone.
    [TestClass]
    [DoNotParallelize]
    public class MainWorldShorthand
    {
        [TestMethod]
        public void AnyEntity_MainWorldEntity_ForwardsToTheWorldHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld();
            var ship = global::StarEcs.Ecs.Spawn<GameShip>();
            AnyEntity entity = ship;

            entity.Get<GameHealth>().Value = 2;

            Assert.AreEqual(2, ship.Get<GameHealth>().Value);
            Assert.IsTrue(entity.Has<GameHealth>());
            Assert.IsTrue(entity.TryAs<GameShip>(out var typed) && typed.IsAlive);
            Assert.IsTrue(entity.IsAlive);
        }
    }
}
