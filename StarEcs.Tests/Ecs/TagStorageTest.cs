using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Tag words live beside the generation array: they grow with it, are zeroed with a destroyed slot, and are released with the world (entity tags spec P4).
/// Each test uses its own world, so the tests run in parallel.
/// </summary>
[TestClass]
public class TagStorageTest
{
    [TestClass]
    public class Spawn
    {
        [TestMethod]
        public void Spawn_ArchetypeWithoutTags_AllocatesNoTagWords()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<UntaggedWorld>();

            global::StarEcs.Ecs.Spawn<UntaggedWorld, StorageArchetype>();

            Assert.IsEmpty(ArchetypeState<UntaggedWorld, StorageArchetype>.TagWords);
            Assert.AreEqual(0, ArchetypeState<UntaggedWorld, StorageArchetype>.TagStride);
        }

        [TestMethod]
        public void Spawn_ArchetypeWithTags_AllocatesStrideWordsPerSlot()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WideWorld>();

            global::StarEcs.Ecs.Spawn<WideWorld, WideTagged>();

            Assert.AreEqual(2, ArchetypeState<WideWorld, WideTagged>.TagStride);
            Assert.HasCount(ArchetypeState<WideWorld, WideTagged>.Generations.Length * 2, ArchetypeState<WideWorld, WideTagged>.TagWords);
        }

        [TestMethod]
        public void Spawn_NewEntity_StartsWithEveryTagClear()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FreshWorld>();

            var ship = global::StarEcs.Ecs.Spawn<FreshWorld, GameShip>();

            Assert.IsFalse(TagFamily.HasTag<Entity<FreshWorld, GameShip>, GameDocked>(ship));
            Assert.IsFalse(TagFamily.HasTag<Entity<FreshWorld, GameShip>, SchemaFixtures.Mod.ModTargeted>(ship));
        }

        [TestMethod]
        [DataRow(false, DisplayName = "direct spawn")]
        [DataRow(true, DisplayName = "replay")]
        public void Spawn_GrowingTheArchetype_KeepsSetTags(bool buffered)
        {
            // Data rows run in parallel, so each gets its own world.
            if (buffered) Grow<BufferedGrowWorld>(buffered);
            else Grow<DirectGrowWorld>(buffered);
        }

        private static void Grow<TGrowWorld>(bool buffered) where TGrowWorld : struct, IWorld
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TGrowWorld>();
            var first = global::StarEcs.Ecs.Spawn<TGrowWorld, WideTagged>();
            TagFamily.SetTag<Entity<TGrowWorld, WideTagged>, Wide64>(first);
            TagFamily.SetTag<Entity<TGrowWorld, WideTagged>, Wide00>(first);
            int capacity = ArchetypeState<TGrowWorld, WideTagged>.Generations.Length;

            for (var index = 0; index < capacity; index++)
            {
                if (buffered) global::StarEcs.Ecs.SpawnBuffered<TGrowWorld, WideTagged>();
                else global::StarEcs.Ecs.Spawn<TGrowWorld, WideTagged>();
            }

            if (buffered) global::StarEcs.Ecs.Replay<TGrowWorld>();
            Assert.IsGreaterThan(capacity, ArchetypeState<TGrowWorld, WideTagged>.Generations.Length);
            Assert.IsTrue(TagFamily.HasTag<Entity<TGrowWorld, WideTagged>, Wide64>(first));
            Assert.IsTrue(TagFamily.HasTag<Entity<TGrowWorld, WideTagged>, Wide00>(first));
            Assert.IsFalse(TagFamily.HasTag<Entity<TGrowWorld, WideTagged>, Wide01>(first));
        }

        private readonly struct UntaggedWorld : IWorld;

        private readonly struct WideWorld : IWorld;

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
        public void Destroy_TaggedEntity_ReusesTheSlotUntagged(bool buffered)
        {
            // Data rows run in parallel, so each gets its own world.
            if (buffered) Reuse<BufferedReuseWorld>(buffered);
            else Reuse<DirectReuseWorld>(buffered);
        }

        private static void Reuse<TReuseWorld>(bool buffered) where TReuseWorld : struct, IWorld
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TReuseWorld>();
            var ship = global::StarEcs.Ecs.Spawn<TReuseWorld, GameShip>();
            TagFamily.SetTag<Entity<TReuseWorld, GameShip>, GameDocked>(ship);

            if (buffered)
            {
                global::StarEcs.Ecs.DestroyBuffered(ship);
                global::StarEcs.Ecs.Replay<TReuseWorld>();
            }
            else
            {
                global::StarEcs.Ecs.Destroy(ship);
            }

            var replacement = global::StarEcs.Ecs.Spawn<TReuseWorld, GameShip>();
            Assert.AreEqual(ship.Slot, replacement.Slot);
            Assert.IsFalse(TagFamily.HasTag<Entity<TReuseWorld, GameShip>, GameDocked>(replacement));
        }

        [TestMethod]
        public void Replay_DestroyThenSpawnReusingTheSlot_StartsUntagged()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ReplayWorld>();
            var ship = global::StarEcs.Ecs.Spawn<ReplayWorld, WideTagged>();
            TagFamily.SetTag<Entity<ReplayWorld, WideTagged>, Wide64>(ship);

            global::StarEcs.Ecs.DestroyBuffered(ship);
            global::StarEcs.Ecs.SpawnBuffered<ReplayWorld, WideTagged>(out var pending);
            global::StarEcs.Ecs.Replay<ReplayWorld>();

            var replacement = pending.Resolve();
            Assert.AreEqual(ship.Slot, replacement.Slot);
            Assert.IsFalse(TagFamily.HasTag<Entity<ReplayWorld, WideTagged>, Wide64>(replacement));
        }

        private readonly struct DirectReuseWorld : IWorld;

        private readonly struct BufferedReuseWorld : IWorld;

        private readonly struct ReplayWorld : IWorld;
    }

    [TestClass]
    public class Lifetime
    {
        [TestMethod]
        public void Dispose_World_ReleasesTheTagWords()
        {
            var world = global::StarEcs.Ecs.CreateWorld<ReleaseWorld>();
            global::StarEcs.Ecs.Spawn<ReleaseWorld, GameShip>();

            world.Dispose();

            Assert.IsEmpty(ArchetypeState<ReleaseWorld, GameShip>.TagWords);
        }

        [TestMethod]
        public void CreateWorld_AfterDisposingATaggedWorld_StartsUntagged()
        {
            using (global::StarEcs.Ecs.CreateWorld<RecreateWorld>())
            {
                TagFamily.SetTag<Entity<RecreateWorld, GameShip>, GameDocked>(global::StarEcs.Ecs.Spawn<RecreateWorld, GameShip>());
            }

            using var world = global::StarEcs.Ecs.CreateWorld<RecreateWorld>();
            var ship = global::StarEcs.Ecs.Spawn<RecreateWorld, GameShip>();

            Assert.IsFalse(TagFamily.HasTag<Entity<RecreateWorld, GameShip>, GameDocked>(ship));
            Assert.IsFalse(TagFamily.HasTag<Entity<RecreateWorld>, GameDocked>(ship));
            Assert.IsFalse(TagFamily.HasTag<Entity, GameDocked>(ship));
        }

        private readonly struct ReleaseWorld : IWorld;

        private readonly struct RecreateWorld : IWorld;
    }

    [TestClass]
    public class Words
    {
        [TestMethod]
        public void SetTag_TagsAtIndices0And64_SetBitsInTheSlotsTwoWords()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LayoutWorld>();
            global::StarEcs.Ecs.Spawn<LayoutWorld, WideTagged>();
            var second = global::StarEcs.Ecs.Spawn<LayoutWorld, WideTagged>();

            TagFamily.SetTag<Entity<LayoutWorld, WideTagged>, Wide64>(second);
            TagFamily.SetTag<Entity<LayoutWorld, WideTagged>, Wide03>(second);

            ulong[] words = ArchetypeState<LayoutWorld, WideTagged>.TagWords;
            CollectionAssert.AreEqual(new ulong[] { 0, 0, 1UL << 3, 1 }, words[..4]);
        }

        private readonly struct LayoutWorld : IWorld;
    }

    [TestClass]
    public class DestructorTags
    {
        [TestMethod]
        public void OnDestroy_DestructorReadingAndSettingTags_SeesItsOwnTagAndSetsAnotherEntitysTag()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DestructorWorld>();
            var target = global::StarEcs.Ecs.Spawn<DestructorWorld, DestructibleArchetype>();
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
}

/// <summary>Tag access generic over the handle, as in <see cref="EntityFamilyTest"/>, so every form takes the same constrained call.</summary>
internal static class TagFamily
{
    internal static bool ArchetypeHasTag<TEntity, TTag>(in TEntity entity) where TEntity : struct, IEntity where TTag : struct => entity.ArchetypeHasTag<TTag>();

    internal static bool HasTag<TEntity, TTag>(in TEntity entity) where TEntity : struct, IEntity where TTag : struct => entity.HasTag<TTag>();

    internal static void SetTag<TEntity, TTag>(in TEntity entity) where TEntity : struct, IEntity where TTag : struct => entity.SetTag<TTag>();

    internal static void ClearTag<TEntity, TTag>(in TEntity entity) where TEntity : struct, IEntity where TTag : struct => entity.ClearTag<TTag>();
}
