using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// The tag members every handle shares (entity tags spec P6, C7, C8, C12). Each test reaches the typed, the world and the plain form of one entity through
/// <see cref="TagFamily"/>, generic over <see cref="IEntity"/>. That helper also bypasses the analyzer's proof, so the typed handle's runtime behavior for
/// a tag its archetype lacks is visible here.
/// </summary>
public partial class EntityFamilyTest
{
    [TestClass]
    public class ArchetypeHasTag
    {
        [TestMethod]
        public void ArchetypeHasTag_TagOfTheArchetype_ReturnsTrueForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<MemberWorld>();
            var ship = global::StarEcs.Ecs.Spawn<MemberWorld, GameShip>().Commit();

            Assert.IsTrue(TagFamily.ArchetypeHasTag<Entity<MemberWorld, GameShip>, ModTargeted>(ship));
            Assert.IsTrue(TagFamily.ArchetypeHasTag<Entity<MemberWorld>, ModTargeted>(ship));
            Assert.IsTrue(TagFamily.ArchetypeHasTag<Entity, ModTargeted>(ship));
        }

        [TestMethod]
        public void ArchetypeHasTag_TagTheArchetypeLacks_ReturnsFalseForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>().Commit();

            Assert.IsFalse(TagFamily.ArchetypeHasTag<Entity<LacksWorld, GameWall>, GameDocked>(wall));
            Assert.IsFalse(TagFamily.ArchetypeHasTag<Entity<LacksWorld>, GameDocked>(wall));
            Assert.IsFalse(TagFamily.ArchetypeHasTag<Entity, GameDocked>(wall));
        }

        [TestMethod]
        public void ArchetypeHasTag_TypeThatIsNoTag_ReturnsFalseForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NoTagWorld>();
            var ship = global::StarEcs.Ecs.Spawn<NoTagWorld, GameShip>().Commit();

            Assert.IsFalse(TagFamily.ArchetypeHasTag<Entity<NoTagWorld, GameShip>, GameHealth>(ship));
            Assert.IsFalse(TagFamily.ArchetypeHasTag<Entity<NoTagWorld>, GameHealth>(ship));
            Assert.IsFalse(TagFamily.ArchetypeHasTag<Entity, GameHealth>(ship));
        }

        [TestMethod]
        public void ArchetypeHasTag_DefaultHandle_ThrowsForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.ArchetypeHasTag<Entity<DefaultWorld, GameShip>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.ArchetypeHasTag<Entity<DefaultWorld>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.ArchetypeHasTag<Entity, GameDocked>(default));
        }

        private readonly struct MemberWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct NoTagWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;
    }

    [TestClass]
    public class HasTag
    {
        [TestMethod]
        public void HasTag_SetAndClearedThroughOneHandle_IsSeenThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SharedWorld>();
            var ship = global::StarEcs.Ecs.Spawn<SharedWorld, GameShip>().Commit();
            Entity<SharedWorld> worldHandle = ship;
            Entity plain = ship;

            TagFamily.SetTag<Entity<SharedWorld>, LibraryResting>(worldHandle);
            Assert.IsTrue(TagFamily.HasTag<Entity<SharedWorld, GameShip>, LibraryResting>(ship));
            Assert.IsTrue(TagFamily.HasTag<Entity<SharedWorld>, LibraryResting>(worldHandle));
            Assert.IsTrue(TagFamily.HasTag<Entity, LibraryResting>(plain));

            TagFamily.ClearTag<Entity, LibraryResting>(plain);
            Assert.IsFalse(TagFamily.HasTag<Entity<SharedWorld, GameShip>, LibraryResting>(ship));
            Assert.IsFalse(TagFamily.HasTag<Entity<SharedWorld>, LibraryResting>(worldHandle));
            Assert.IsFalse(TagFamily.HasTag<Entity, LibraryResting>(plain));
        }

        [TestMethod]
        public void HasTag_TagTheArchetypeLacks_ThrowsNamingItForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>().Commit();

            AssertNamesTagAndArchetype(Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity<LacksWorld, GameWall>, GameDocked>(wall)));
            AssertNamesTagAndArchetype(Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity<LacksWorld>, GameDocked>(wall)));
            AssertNamesTagAndArchetype(Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity, GameDocked>(wall)));
        }

        [TestMethod]
        public void HasTag_DefaultHandle_ThrowsForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();
            global::StarEcs.Ecs.Spawn<DefaultWorld, GameShip>().Commit();

            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity<DefaultWorld, GameShip>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity<DefaultWorld>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity, GameDocked>(default));
        }

        [TestMethod]
        public void HasTag_SlotOutsideTheTagArray_ThrowsIndexOutOfRangeForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<RangeWorld>();
            global::StarEcs.Ecs.Spawn<RangeWorld, GameShip>().Commit();
            var outside = new Entity<RangeWorld, GameShip>(OutsideSlot, 1);

            Assert.ThrowsExactly<IndexOutOfRangeException>(() => TagFamily.HasTag<Entity<RangeWorld, GameShip>, GameDocked>(outside));
            Assert.ThrowsExactly<IndexOutOfRangeException>(() => TagFamily.HasTag<Entity<RangeWorld>, GameDocked>(outside));
            Assert.ThrowsExactly<IndexOutOfRangeException>(() => TagFamily.HasTag<Entity, GameDocked>(outside));
        }

        private static void AssertNamesTagAndArchetype(InvalidOperationException exception)
        {
            StringAssert.Contains(exception.Message, nameof(GameDocked));
            StringAssert.Contains(exception.Message, nameof(GameWall));
        }

        private readonly struct SharedWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;

        private readonly struct RangeWorld : IWorld;
    }

    [TestClass]
    public class SetTag
    {
        [TestMethod]
        public void SetTag_OneTag_SetsOnlyThatTagThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OnlyWorld>();
            var typed = global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>().Commit();
            var worldEntity = global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>().Commit();
            var plainEntity = global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>().Commit();

            TagFamily.SetTag<Entity<OnlyWorld, GameShip>, ModShieldsUp>(typed);
            TagFamily.SetTag<Entity<OnlyWorld>, ModShieldsUp>(worldEntity);
            TagFamily.SetTag<Entity, ModShieldsUp>(plainEntity);

            foreach (var ship in new[] { typed, worldEntity, plainEntity })
            {
                Assert.IsTrue(TagFamily.HasTag<Entity<OnlyWorld, GameShip>, ModShieldsUp>(ship));
                Assert.IsFalse(TagFamily.HasTag<Entity<OnlyWorld, GameShip>, GameDocked>(ship));
                Assert.IsFalse(TagFamily.HasTag<Entity<OnlyWorld, GameShip>, LibraryResting>(ship));
                Assert.IsFalse(TagFamily.HasTag<Entity<OnlyWorld, GameShip>, ModTargeted>(ship));
            }
        }

        [TestMethod]
        public void SetTag_AlreadySetTag_LeavesItSet()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TwiceWorld>();
            var ship = global::StarEcs.Ecs.Spawn<TwiceWorld, GameShip>().Commit();

            TagFamily.SetTag<Entity<TwiceWorld, GameShip>, GameDocked>(ship);
            TagFamily.SetTag<Entity<TwiceWorld, GameShip>, GameDocked>(ship);

            Assert.IsTrue(TagFamily.HasTag<Entity<TwiceWorld, GameShip>, GameDocked>(ship));
        }

        [TestMethod]
        public void SetTag_DefaultHandle_ThrowsAndLeavesSlotZeroUntagged()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();
            var ship = global::StarEcs.Ecs.Spawn<DefaultWorld, GameShip>().Commit();
            Assert.AreEqual(0, ship.Slot);

            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.SetTag<Entity<DefaultWorld, GameShip>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.SetTag<Entity<DefaultWorld>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.SetTag<Entity, GameDocked>(default));

            Assert.IsFalse(TagFamily.HasTag<Entity<DefaultWorld, GameShip>, GameDocked>(ship));
        }

        [TestMethod]
        public void SetTag_SlotOutsideTheTagArray_ThrowsAndWritesNothing()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<RangeWorld>();
            global::StarEcs.Ecs.Spawn<RangeWorld, GameShip>().Commit();
            var outside = new Entity<RangeWorld, GameShip>(OutsideSlot, 1);

            Assert.ThrowsExactly<IndexOutOfRangeException>(() => TagFamily.SetTag<Entity<RangeWorld, GameShip>, GameDocked>(outside));
            Assert.ThrowsExactly<IndexOutOfRangeException>(() => TagFamily.SetTag<Entity<RangeWorld>, GameDocked>(outside));
            Assert.ThrowsExactly<IndexOutOfRangeException>(() => TagFamily.SetTag<Entity, GameDocked>(outside));

            CollectionAssert.AreEqual(new ulong[4], TagArray<RangeWorld, GameShip, GameDocked>.Words);
        }

        [TestMethod]
        public void SetTag_TagTheArchetypeLacks_ThrowsForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>().Commit();

            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.SetTag<Entity<LacksWorld, GameWall>, GameDocked>(wall));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.SetTag<Entity<LacksWorld>, GameDocked>(wall));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.SetTag<Entity, GameDocked>(wall));
        }

        private readonly struct OnlyWorld : IWorld;

        private readonly struct TwiceWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;

        private readonly struct RangeWorld : IWorld;

        private readonly struct LacksWorld : IWorld;
    }

    [TestClass]
    public class ClearTag
    {
        [TestMethod]
        public void ClearTag_SetTags_ClearsOnlyThatTagThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OnlyWorld>();
            var ships = new[] { global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>().Commit(), global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>().Commit(), global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>().Commit() };
            foreach (var ship in ships)
            {
                TagFamily.SetTag<Entity<OnlyWorld, GameShip>, GameDocked>(ship);
                TagFamily.SetTag<Entity<OnlyWorld, GameShip>, ModTargeted>(ship);
            }

            TagFamily.ClearTag<Entity<OnlyWorld, GameShip>, GameDocked>(ships[0]);
            TagFamily.ClearTag<Entity<OnlyWorld>, GameDocked>(ships[1]);
            TagFamily.ClearTag<Entity, GameDocked>(ships[2]);

            foreach (var ship in ships)
            {
                Assert.IsFalse(TagFamily.HasTag<Entity<OnlyWorld, GameShip>, GameDocked>(ship));
                Assert.IsTrue(TagFamily.HasTag<Entity<OnlyWorld, GameShip>, ModTargeted>(ship));
            }
        }

        [TestMethod]
        public void ClearTag_AlreadyClearTag_LeavesItClear()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TwiceWorld>();
            var ship = global::StarEcs.Ecs.Spawn<TwiceWorld, GameShip>().Commit();

            TagFamily.ClearTag<Entity<TwiceWorld, GameShip>, GameDocked>(ship);

            Assert.IsFalse(TagFamily.HasTag<Entity<TwiceWorld, GameShip>, GameDocked>(ship));
        }

        [TestMethod]
        public void ClearTag_DefaultHandle_ThrowsForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.ClearTag<Entity<DefaultWorld, GameShip>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.ClearTag<Entity<DefaultWorld>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.ClearTag<Entity, GameDocked>(default));
        }

        private readonly struct OnlyWorld : IWorld;

        private readonly struct TwiceWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;
    }

    /// <summary>
    /// Set and clear are interlocked, so jobs changing the tags of different entities that share a tag word never lose each other's bits (C16). One entity's
    /// tag changes once while its 63 neighbours in the same word flip thousands of times on other workers; a non-atomic write of the shared word would drop
    /// the single change.
    /// </summary>
    [TestClass]
    public class TagThreading
    {
        private const int Neighbours = 64;
        private const int Iterations = 20_000;

        [TestMethod]
        public void SetTag_NeighbouringEntitiesFromParallelJobs_SetsOnlyTheOnceSetEntitysBit()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SetWorld>();
            var ships = SpawnWord<SetWorld>();

            Scheduler.ParallelFor(0, Iterations, index =>
            {
                if (index == Iterations / 2)
                {
                    TagFamily.SetTag<Entity<SetWorld, GameShip>, GameDocked>(ships[0]);
                    return;
                }

                var neighbour = ships[1 + index % (Neighbours - 1)];
                TagFamily.SetTag<Entity<SetWorld, GameShip>, GameDocked>(neighbour);
                TagFamily.ClearTag<Entity<SetWorld, GameShip>, GameDocked>(neighbour);
            });

            CollectionAssert.AreEqual(new[] { true }.Concat(Enumerable.Repeat(false, Neighbours - 1)).ToArray(),
                ships.Select(ship => TagFamily.HasTag<Entity<SetWorld, GameShip>, GameDocked>(ship)).ToArray());
        }

        [TestMethod]
        public void ClearTag_NeighbouringEntitiesFromParallelJobs_ClearsOnlyTheOnceClearedEntitysBit()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ClearWorld>();
            var ships = SpawnWord<ClearWorld>();
            foreach (var ship in ships)
            {
                TagFamily.SetTag<Entity<ClearWorld, GameShip>, GameDocked>(ship);
            }

            Scheduler.ParallelFor(0, Iterations, index =>
            {
                if (index == Iterations / 2)
                {
                    TagFamily.ClearTag<Entity<ClearWorld, GameShip>, GameDocked>(ships[0]);
                    return;
                }

                var neighbour = ships[1 + index % (Neighbours - 1)];
                TagFamily.ClearTag<Entity<ClearWorld, GameShip>, GameDocked>(neighbour);
                TagFamily.SetTag<Entity<ClearWorld, GameShip>, GameDocked>(neighbour);
            });

            CollectionAssert.AreEqual(new[] { false }.Concat(Enumerable.Repeat(true, Neighbours - 1)).ToArray(),
                ships.Select(ship => TagFamily.HasTag<Entity<ClearWorld, GameShip>, GameDocked>(ship)).ToArray());
        }

        /// <summary>64 ships in slots 0 to 63, which share the first word of every tag array.</summary>
        private static Entity<TWorld, GameShip>[] SpawnWord<TWorld>() where TWorld : struct, IWorld =>
            [.. Enumerable.Range(0, Neighbours).Select(_ => global::StarEcs.Ecs.Spawn<TWorld, GameShip>().Commit())];

        private readonly struct SetWorld : IWorld;

        private readonly struct ClearWorld : IWorld;
    }

    /// <summary>A slot far beyond the first allocation, whose 4 tag words cover slots 0 to 255, so its word lies outside every tag array.</summary>
    private const int OutsideSlot = 1_000;
}
