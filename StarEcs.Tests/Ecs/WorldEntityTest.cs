using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;

namespace StarEcs.Tests.Ecs;

/// <summary>The world handle <see cref="Entity{TWorld}"/>. The behaviors it shares with the other handles are in <see cref="EntityFamilyTest"/>.</summary>
public class WorldEntityTest
{
    [TestClass]
    public class Get
    {
        [TestMethod]
        public void Get_AfterTheArchetypeGrows_ReadsTheGrownArray()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GrowthWorld>();
            var typed = global::StarEcs.Ecs.Spawn<GrowthWorld, GameWall>().Commit();
            Entity<GrowthWorld> first = typed;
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
            Entity<GrowthWorld> lastAny = last;

            Assert.AreEqual(5, first.Get<LibraryPosition>().X);
            Assert.AreEqual(4, lastAny.Get<LibraryPosition>().X);
        }

        private readonly struct GetWorld : IWorld;

        private readonly struct GrowthWorld : IWorld;
    }

    [TestClass]
    public class Has
    {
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
