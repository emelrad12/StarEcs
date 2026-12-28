using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Mod;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Each archetype keeps an alive bit array, one bit array per tag and an all-zero array, all with one bit per slot and a word count padded to a multiple
/// of 4. They grow with the generation array, a destroyed slot's bits are cleared, and they are released with the world. Each test uses its own world, so the
/// tests run in parallel.
/// </summary>
public class TagStorageTest
{
    [TestClass]
    public class Word
    {
        [TestMethod]
        public void Word_SlotInTheLastWord_ReturnsThatWord()
        {
            var words = new ulong[4];

            TagBits.Word(words, 255) = 1;

            Assert.AreSequenceEqual(new ulong[] { 0, 0, 0, 1 }, words);
        }

        [TestMethod]
        public void Word_SlotOutsideTheArray_ThrowsIndexOutOfRange() => Assert.ThrowsExactly<IndexOutOfRangeException>(static () => TagBits.Word(new ulong[4], 256));
    }

    [TestClass]
    public class Spawn
    {
        [TestMethod]
        public void Spawn_FirstEntity_AllocatesEveryBitArrayPaddedToFourWords()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FirstWorld>();

            global::StarEcs.Ecs.Spawn<FirstWorld, GameShip>().Commit();

            Assert.HasCount(256, ArchetypeState<FirstWorld, GameShip>.Generations);
            Assert.HasCount(4, ArchetypeState<FirstWorld, GameShip>.AliveWords);
            Assert.HasCount(4, ArchetypeState<FirstWorld, GameShip>.ZeroWords);
            Assert.HasCount(4, TagArray<FirstWorld, GameShip, GameDocked>.Words!);
            Assert.HasCount(4, TagArray<FirstWorld, GameShip, ModTargeted>.Words!);
        }

        [TestMethod]
        public void Spawn_ArchetypeWithoutTags_AllocatesOnlyAliveAndZeroWords()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<UntaggedWorld>();

            global::StarEcs.Ecs.Spawn<UntaggedWorld, StorageArchetype>().Commit();

            Assert.HasCount(4, ArchetypeState<UntaggedWorld, StorageArchetype>.AliveWords);
            Assert.HasCount(4, ArchetypeState<UntaggedWorld, StorageArchetype>.ZeroWords);
            Assert.IsNull(TagArray<UntaggedWorld, StorageArchetype, GameDocked>.Words);
        }

        [TestMethod]
        public void Spawn_GrowingPast256Slots_KeepsEveryBitArrayAMultipleOfFourWords()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GrowWordsWorld>();

            for (var index = 0; index < 300; index++)
            {
                global::StarEcs.Ecs.Spawn<GrowWordsWorld, GameShip>().Commit();
            }

            Assert.HasCount(512, ArchetypeState<GrowWordsWorld, GameShip>.Generations);
            Assert.HasCount(8, ArchetypeState<GrowWordsWorld, GameShip>.AliveWords);
            Assert.HasCount(8, ArchetypeState<GrowWordsWorld, GameShip>.ZeroWords);
            Assert.HasCount(8, TagArray<GrowWordsWorld, GameShip, GameDocked>.Words!);
        }

        [TestMethod]
        [DataRow(false, DisplayName = "direct spawn")]
        [DataRow(true, DisplayName = "replay")]
        public void Spawn_Entity_SetsItsAliveBit(bool buffered)
        {
            // Data rows run in parallel, so each gets its own world.
            if (buffered) SetsAliveBit<BufferedAliveWorld>(buffered);
            else SetsAliveBit<DirectAliveWorld>(buffered);
        }

        [TestMethod]
        public void Spawn_NewEntity_StartsWithEveryTagClear()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FreshWorld>();

            var ship = global::StarEcs.Ecs.Spawn<FreshWorld, GameShip>().Commit();

            Assert.IsFalse(TagFamily.HasTag<Entity<FreshWorld, GameShip>, GameDocked>(ship));
            Assert.IsFalse(TagFamily.HasTag<Entity<FreshWorld, GameShip>, ModTargeted>(ship));
        }

        [TestMethod]
        [DataRow(false, DisplayName = "direct spawn")]
        [DataRow(true, DisplayName = "replay")]
        public void Spawn_GrowingTheArchetype_KeepsSetTagsAndAliveBits(bool buffered)
        {
            // Data rows run in parallel, so each gets its own world.
            if (buffered) Grow<BufferedGrowWorld>(buffered);
            else Grow<DirectGrowWorld>(buffered);
        }

        private static void SetsAliveBit<TAliveWorld>(bool buffered) where TAliveWorld : struct, IWorld
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TAliveWorld>();
            global::StarEcs.Ecs.Spawn<TAliveWorld, GameShip>().Commit();

            Entity<TAliveWorld, GameShip> second;
            if (buffered)
            {
                global::StarEcs.Ecs.SpawnBuffered<TAliveWorld, GameShip>().Commit(out var pending);
                global::StarEcs.Ecs.Replay<TAliveWorld>();
                second = pending.Resolve();
            }
            else
            {
                second = global::StarEcs.Ecs.Spawn<TAliveWorld, GameShip>().Commit();
            }

            Assert.AreEqual(1, second.Slot);
            Assert.AreEqual(0b11UL, ArchetypeState<TAliveWorld, GameShip>.AliveWords[0]);
        }

        private static void Grow<TGrowWorld>(bool buffered) where TGrowWorld : struct, IWorld
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TGrowWorld>();
            var first = global::StarEcs.Ecs.Spawn<TGrowWorld, WideTagged>().Commit();
            TagFamily.SetTag<Entity<TGrowWorld, WideTagged>, Wide64>(first);
            TagFamily.SetTag<Entity<TGrowWorld, WideTagged>, Wide00>(first);
            int capacity = ArchetypeState<TGrowWorld, WideTagged>.Generations.Length;

            for (var index = 0; index < 300; index++)
            {
                if (buffered) global::StarEcs.Ecs.SpawnBuffered<TGrowWorld, WideTagged>().Commit();
                else global::StarEcs.Ecs.Spawn<TGrowWorld, WideTagged>().Commit();
            }

            if (buffered) global::StarEcs.Ecs.Replay<TGrowWorld>();
            Assert.IsGreaterThan(capacity, ArchetypeState<TGrowWorld, WideTagged>.Generations.Length);
            Assert.IsTrue(TagFamily.HasTag<Entity<TGrowWorld, WideTagged>, Wide64>(first));
            Assert.IsTrue(TagFamily.HasTag<Entity<TGrowWorld, WideTagged>, Wide00>(first));
            Assert.IsFalse(TagFamily.HasTag<Entity<TGrowWorld, WideTagged>, Wide01>(first));
            Assert.AreEqual(301, CountAlive(ArchetypeState<TGrowWorld, WideTagged>.AliveWords));
        }

        private readonly struct FirstWorld : IWorld;

        private readonly struct UntaggedWorld : IWorld;

        private readonly struct GrowWordsWorld : IWorld;

        private readonly struct DirectAliveWorld : IWorld;

        private readonly struct BufferedAliveWorld : IWorld;

        private readonly struct FreshWorld : IWorld;

        private readonly struct DirectGrowWorld : IWorld;

        private readonly struct BufferedGrowWorld : IWorld;
    }

    [TestClass]
    public class Destroy
    {
        [TestMethod]
        [DataRow(false, DisplayName = "direct destroy")]
        [DataRow(true, DisplayName = "buffered destroy")]
        public void Destroy_TaggedEntity_ClearsItsAliveBitAndEveryTagBit(bool buffered)
        {
            // Data rows run in parallel, so each gets its own world.
            if (buffered) Clears<BufferedClearWorld>(buffered);
            else Clears<DirectClearWorld>(buffered);
        }

        [TestMethod]
        [DataRow(false, DisplayName = "direct destroy")]
        [DataRow(true, DisplayName = "buffered destroy")]
        public void Destroy_TaggedEntity_ReusesTheSlotUntagged(bool buffered)
        {
            // Data rows run in parallel, so each gets its own world.
            if (buffered) Reuse<BufferedReuseWorld>(buffered);
            else Reuse<DirectReuseWorld>(buffered);
        }

        [TestMethod]
        public void Replay_DestroyThenSpawnReusingTheSlot_StartsUntagged()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ReplayWorld>();
            var ship = global::StarEcs.Ecs.Spawn<ReplayWorld, WideTagged>().Commit();
            TagFamily.SetTag<Entity<ReplayWorld, WideTagged>, Wide64>(ship);

            global::StarEcs.Ecs.DestroyBuffered(ship);
            global::StarEcs.Ecs.SpawnBuffered<ReplayWorld, WideTagged>().Commit(out var pending);
            global::StarEcs.Ecs.Replay<ReplayWorld>();

            var replacement = pending.Resolve();
            Assert.AreEqual(ship.Slot, replacement.Slot);
            Assert.IsFalse(TagFamily.HasTag<Entity<ReplayWorld, WideTagged>, Wide64>(replacement));
            Assert.AreEqual(1UL, ArchetypeState<ReplayWorld, WideTagged>.AliveWords[0]);
        }

        private static void Clears<TClearWorld>(bool buffered) where TClearWorld : struct, IWorld
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TClearWorld>();
            var kept = global::StarEcs.Ecs.Spawn<TClearWorld, GameShip>().Commit();
            var destroyed = global::StarEcs.Ecs.Spawn<TClearWorld, GameShip>().Commit();
            foreach (var ship in new[] { kept, destroyed })
            {
                TagFamily.SetTag<Entity<TClearWorld, GameShip>, GameDocked>(ship);
                TagFamily.SetTag<Entity<TClearWorld, GameShip>, ModTargeted>(ship);
            }

            DestroyShip(destroyed, buffered);

            Assert.AreEqual(0b01UL, ArchetypeState<TClearWorld, GameShip>.AliveWords[0]);
            Assert.AreEqual(0b01UL, TagArray<TClearWorld, GameShip, GameDocked>.Words![0]);
            Assert.AreEqual(0b01UL, TagArray<TClearWorld, GameShip, ModTargeted>.Words![0]);
        }

        private static void Reuse<TReuseWorld>(bool buffered) where TReuseWorld : struct, IWorld
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TReuseWorld>();
            var ship = global::StarEcs.Ecs.Spawn<TReuseWorld, GameShip>().Commit();
            TagFamily.SetTag<Entity<TReuseWorld, GameShip>, GameDocked>(ship);

            DestroyShip(ship, buffered);

            var replacement = global::StarEcs.Ecs.Spawn<TReuseWorld, GameShip>().Commit();
            Assert.AreEqual(ship.Slot, replacement.Slot);
            Assert.IsFalse(TagFamily.HasTag<Entity<TReuseWorld, GameShip>, GameDocked>(replacement));
        }

        private static void DestroyShip<TWorld>(Entity<TWorld, GameShip> ship, bool buffered) where TWorld : struct, IWorld
        {
            if (buffered)
            {
                global::StarEcs.Ecs.DestroyBuffered(ship);
                global::StarEcs.Ecs.Replay<TWorld>();
            }
            else
            {
                global::StarEcs.Ecs.Destroy(ship);
            }
        }

        private readonly struct DirectClearWorld : IWorld;

        private readonly struct BufferedClearWorld : IWorld;

        private readonly struct DirectReuseWorld : IWorld;

        private readonly struct BufferedReuseWorld : IWorld;

        private readonly struct ReplayWorld : IWorld;
    }

    [TestClass]
    public class Lifetime
    {
        [TestMethod]
        public void Dispose_World_ReleasesTheBitArrays()
        {
            var world = global::StarEcs.Ecs.CreateWorld<ReleaseWorld>();
            global::StarEcs.Ecs.Spawn<ReleaseWorld, GameShip>().Commit();

            world.Dispose();

            Assert.IsEmpty(ArchetypeState<ReleaseWorld, GameShip>.AliveWords);
            Assert.IsEmpty(ArchetypeState<ReleaseWorld, GameShip>.ZeroWords);
            Assert.IsNull(TagArray<ReleaseWorld, GameShip, GameDocked>.Words);
        }

        [TestMethod]
        public void CreateWorld_AfterDisposingATaggedWorld_StartsUntagged()
        {
            using (global::StarEcs.Ecs.CreateWorld<RecreateWorld>())
            {
                TagFamily.SetTag<Entity<RecreateWorld, GameShip>, GameDocked>(global::StarEcs.Ecs.Spawn<RecreateWorld, GameShip>().Commit());
            }

            using var world = global::StarEcs.Ecs.CreateWorld<RecreateWorld>();
            var ship = global::StarEcs.Ecs.Spawn<RecreateWorld, GameShip>().Commit();

            Assert.IsFalse(TagFamily.HasTag<Entity<RecreateWorld, GameShip>, GameDocked>(ship));
            Assert.IsFalse(TagFamily.HasTag<Entity<RecreateWorld>, GameDocked>(ship));
            Assert.IsFalse(TagFamily.HasTag<Entity, GameDocked>(ship));
        }

        private readonly struct ReleaseWorld : IWorld;

        private readonly struct RecreateWorld : IWorld;
    }

    [TestClass]
    public class Bits
    {
        [TestMethod]
        public void SetTag_Slot64_SetsBitZeroOfTheTagsSecondWord()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LayoutWorld>();
            Entity<LayoutWorld, GameShip> slot64 = default;
            for (var index = 0; index <= 64; index++)
            {
                slot64 = global::StarEcs.Ecs.Spawn<LayoutWorld, GameShip>().Commit();
            }

            TagFamily.SetTag<Entity<LayoutWorld, GameShip>, GameDocked>(slot64);

            Assert.AreEqual(64, slot64.Slot);
            Assert.AreSequenceEqual(new ulong[] { 0, 1, 0, 0 }, TagArray<LayoutWorld, GameShip, GameDocked>.Words![..4]);
            Assert.AreSequenceEqual(new ulong[4], TagArray<LayoutWorld, GameShip, ModTargeted>.Words![..4]);
        }

        [TestMethod]
        public void SetTag_AnyTag_LeavesTheZeroWordsZero()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ZeroWorld>();
            var ship = global::StarEcs.Ecs.Spawn<ZeroWorld, GameShip>().Commit();

            TagFamily.SetTag<Entity<ZeroWorld, GameShip>, GameDocked>(ship);
            TagFamily.SetTag<Entity<ZeroWorld, GameShip>, ModTargeted>(ship);

            Assert.AreSequenceEqual(new ulong[4], ArchetypeState<ZeroWorld, GameShip>.ZeroWords);
        }

        private readonly struct LayoutWorld : IWorld;

        private readonly struct ZeroWorld : IWorld;
    }

    [TestClass]
    public class DestructorTags
    {
        [TestMethod]
        public void OnDestroy_DestructorReadingAndSettingTags_SeesItsOwnTagAndSetsAnotherEntitysTag()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DestructorWorld>();
            var target = global::StarEcs.Ecs.Spawn<DestructorWorld, DestructibleArchetype>().Commit();
            var sawOwnTag = new StrongBox<bool>();
            Entity<DestructorWorld> targetHandle = target;
            var destroyed = global::StarEcs.Tests.Ecs.Destructors.Spawn<DestructorWorld>((entity, _) =>
            {
                sawOwnTag.Value = entity.HasTag<DestructibleMarked>();
                targetHandle.SetTag<DestructibleMarked>();
            });
            TagFamily.SetTag<Entity<DestructorWorld, DestructibleArchetype>, DestructibleMarked>(destroyed);

            global::StarEcs.Ecs.Destroy(destroyed);

            Assert.IsTrue(sawOwnTag.Value);
            Assert.IsTrue(TagFamily.HasTag<Entity<DestructorWorld, DestructibleArchetype>, DestructibleMarked>(target));
        }

        private readonly struct DestructorWorld : IWorld;
    }

    private static int CountAlive(ulong[] words) => words.Sum(word => System.Numerics.BitOperations.PopCount(word));
}

/// <summary>Tag access generic over the handle, as in <see cref="EntityFamilyTest"/>, so every form takes the same constrained call.</summary>
internal static class TagFamily
{
    internal static bool ArchetypeHasTag<TEntity, TTag>(in TEntity entity) where TEntity : struct, IEntity where TTag : struct => entity.ArchetypeHasTag<TTag>();

    internal static bool HasTag<TEntity, TTag>(in TEntity entity) where TEntity : struct, IEntity where TTag : struct => entity.HasTag<TTag>();

    internal static void SetTag<TEntity, TTag>(in TEntity entity) where TEntity : struct, IEntity where TTag : struct => entity.SetTag<TTag>();

    internal static void ClearTag<TEntity, TTag>(in TEntity entity) where TEntity : struct, IEntity where TTag : struct => entity.ClearTag<TTag>();
}
