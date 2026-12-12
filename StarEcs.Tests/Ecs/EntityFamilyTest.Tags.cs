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
            var ship = global::StarEcs.Ecs.Spawn<MemberWorld, GameShip>();

            Assert.IsTrue(TagFamily.ArchetypeHasTag<Entity<MemberWorld, GameShip>, ModTargeted>(ship));
            Assert.IsTrue(TagFamily.ArchetypeHasTag<Entity<MemberWorld>, ModTargeted>(ship));
            Assert.IsTrue(TagFamily.ArchetypeHasTag<Entity, ModTargeted>(ship));
        }

        [TestMethod]
        public void ArchetypeHasTag_TagTheArchetypeLacks_ReturnsFalseForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>();

            Assert.IsFalse(TagFamily.ArchetypeHasTag<Entity<LacksWorld, GameWall>, GameDocked>(wall));
            Assert.IsFalse(TagFamily.ArchetypeHasTag<Entity<LacksWorld>, GameDocked>(wall));
            Assert.IsFalse(TagFamily.ArchetypeHasTag<Entity, GameDocked>(wall));
        }

        [TestMethod]
        public void ArchetypeHasTag_TypeThatIsNoTag_ReturnsFalseForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NoTagWorld>();
            var ship = global::StarEcs.Ecs.Spawn<NoTagWorld, GameShip>();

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
            var ship = global::StarEcs.Ecs.Spawn<SharedWorld, GameShip>();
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
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>();

            AssertNamesTagAndArchetype(Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity<LacksWorld, GameWall>, GameDocked>(wall)));
            AssertNamesTagAndArchetype(Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity<LacksWorld>, GameDocked>(wall)));
            AssertNamesTagAndArchetype(Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity, GameDocked>(wall)));
        }

        [TestMethod]
        public void HasTag_DefaultHandle_ThrowsForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();
            global::StarEcs.Ecs.Spawn<DefaultWorld, GameShip>();

            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity<DefaultWorld, GameShip>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity<DefaultWorld>, GameDocked>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => TagFamily.HasTag<Entity, GameDocked>(default));
        }

        [TestMethod]
        public void HasTag_SlotOutsideTheTagArray_ThrowsIndexOutOfRangeForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<RangeWorld>();
            global::StarEcs.Ecs.Spawn<RangeWorld, GameShip>();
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
            var typed = global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>();
            var worldEntity = global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>();
            var plainEntity = global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>();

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
            var ship = global::StarEcs.Ecs.Spawn<TwiceWorld, GameShip>();

            TagFamily.SetTag<Entity<TwiceWorld, GameShip>, GameDocked>(ship);
            TagFamily.SetTag<Entity<TwiceWorld, GameShip>, GameDocked>(ship);

            Assert.IsTrue(TagFamily.HasTag<Entity<TwiceWorld, GameShip>, GameDocked>(ship));
        }

        [TestMethod]
        public void SetTag_DefaultHandle_ThrowsAndLeavesSlotZeroUntagged()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();
            var ship = global::StarEcs.Ecs.Spawn<DefaultWorld, GameShip>();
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
            global::StarEcs.Ecs.Spawn<RangeWorld, GameShip>();
            var outside = new Entity<RangeWorld, GameShip>(OutsideSlot, 1);

            Assert.ThrowsExactly<IndexOutOfRangeException>(() => TagFamily.SetTag<Entity<RangeWorld, GameShip>, GameDocked>(outside));
            Assert.ThrowsExactly<IndexOutOfRangeException>(() => TagFamily.SetTag<Entity<RangeWorld>, GameDocked>(outside));
            Assert.ThrowsExactly<IndexOutOfRangeException>(() => TagFamily.SetTag<Entity, GameDocked>(outside));

            CollectionAssert.AreEqual(new ulong[ArchetypeState<RangeWorld, GameShip>.TagWords.Length], ArchetypeState<RangeWorld, GameShip>.TagWords);
        }

        [TestMethod]
        public void SetTag_TagTheArchetypeLacks_ThrowsForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>();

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
            var ships = new[] { global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>(), global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>(), global::StarEcs.Ecs.Spawn<OnlyWorld, GameShip>() };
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
            var ship = global::StarEcs.Ecs.Spawn<TwiceWorld, GameShip>();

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
    /// Set and clear are interlocked, so jobs changing different tags of one entity at once never lose each other's bits (C5). Two tags change once while the
    /// other two flip thousands of times on other workers; a non-atomic write of the shared word would drop the single change.
    /// </summary>
    [TestClass]
    public class TagThreading
    {
        private const int Iterations = 20_000;

        [TestMethod]
        public void SetTag_DisjointTagsOfOneEntityFromParallelJobs_SetsExactlyThoseBits()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SetWorld>();
            var ship = global::StarEcs.Ecs.Spawn<SetWorld, GameShip>();

            Scheduler.ParallelFor(0, Iterations, index =>
            {
                switch (index)
                {
                    case 0: TagFamily.SetTag<Entity<SetWorld, GameShip>, GameDocked>(ship); break;
                    case Iterations / 2: TagFamily.SetTag<Entity<SetWorld, GameShip>, ModShieldsUp>(ship); break;
                    default:
                        TagFamily.SetTag<Entity<SetWorld, GameShip>, LibraryResting>(ship);
                        TagFamily.ClearTag<Entity<SetWorld, GameShip>, LibraryResting>(ship);
                        TagFamily.SetTag<Entity<SetWorld, GameShip>, ModTargeted>(ship);
                        TagFamily.ClearTag<Entity<SetWorld, GameShip>, ModTargeted>(ship);
                        break;
                }
            });

            Assert.AreEqual(Bit<GameDocked>() | Bit<ModShieldsUp>(), ArchetypeState<SetWorld, GameShip>.TagWords[ship.Slot]);
        }

        [TestMethod]
        public void ClearTag_DisjointTagsOfOneEntityFromParallelJobs_ClearsExactlyThoseBits()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ClearWorld>();
            var ship = global::StarEcs.Ecs.Spawn<ClearWorld, GameShip>();
            TagFamily.SetTag<Entity<ClearWorld, GameShip>, GameDocked>(ship);
            TagFamily.SetTag<Entity<ClearWorld, GameShip>, ModShieldsUp>(ship);

            Scheduler.ParallelFor(0, Iterations, index =>
            {
                switch (index)
                {
                    case 0: TagFamily.ClearTag<Entity<ClearWorld, GameShip>, GameDocked>(ship); break;
                    case Iterations / 2: TagFamily.ClearTag<Entity<ClearWorld, GameShip>, ModShieldsUp>(ship); break;
                    default:
                        TagFamily.ClearTag<Entity<ClearWorld, GameShip>, LibraryResting>(ship);
                        TagFamily.SetTag<Entity<ClearWorld, GameShip>, LibraryResting>(ship);
                        TagFamily.ClearTag<Entity<ClearWorld, GameShip>, ModTargeted>(ship);
                        TagFamily.SetTag<Entity<ClearWorld, GameShip>, ModTargeted>(ship);
                        break;
                }
            });

            Assert.AreEqual(Bit<LibraryResting>() | Bit<ModTargeted>(), ArchetypeState<ClearWorld, GameShip>.TagWords[ship.Slot]);
        }

        private static ulong Bit<TTag>() where TTag : struct => 1UL << Tag<GameShip, TTag>.Id;

        private readonly struct SetWorld : IWorld;

        private readonly struct ClearWorld : IWorld;
    }

    /// <summary>A slot far beyond the 16-slot first allocation, so its tag word lies outside the array.</summary>
    private const int OutsideSlot = 1_000;
}
