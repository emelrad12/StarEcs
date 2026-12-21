using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>Untyped buffered destroys. An invalid destroy found by a replay faults the world, so each such case uses its own world.</summary>
[TestClass]
public sealed class MutationBufferTest
{
    [TestClass]
    public sealed class Destroy
    {
        [TestMethod]
        public void Destroy_WorldEntity_DestroysItOnReplay()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<UntypedWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<UntypedWorld>();
            Entity<UntypedWorld> entity = global::StarEcs.Ecs.Spawn<UntypedWorld, PlainArchetype>().Commit();

            buffer.Destroy(entity);
            var aliveBeforeReplay = entity.IsAlive;
            buffer.Replay();

            Assert.IsTrue(aliveBeforeReplay);
            Assert.IsFalse(entity.IsAlive);
        }

        [TestMethod]
        public void Destroy_NarrowedPlainEntity_DestroysItOnReplay()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NarrowedWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<NarrowedWorld>();
            Entity entity = global::StarEcs.Ecs.Spawn<NarrowedWorld, PlainArchetype>().Commit();

            buffer.Destroy(entity.As<NarrowedWorld>());
            var aliveBeforeReplay = entity.IsAlive;
            buffer.Replay();

            Assert.IsTrue(aliveBeforeReplay);
            Assert.IsFalse(entity.IsAlive);
        }

        private readonly struct UntypedWorld : IWorld;

        private readonly struct NarrowedWorld : IWorld;
    }

    [TestClass]
    public sealed class Replay
    {
        [TestMethod]
        public void Replay_UntypedDestroyOfAnEntityThatDied_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DiedWorld>();
            var plain = global::StarEcs.Ecs.Spawn<DiedWorld, PlainArchetype>().Commit();
            Entity<DiedWorld> entity = plain;
            global::StarEcs.Ecs.Destroy(plain);

            global::StarEcs.Ecs.DestroyBuffered(entity);

            Assert.ThrowsExactly<InvalidEntityException>(global::StarEcs.Ecs.Replay<DiedWorld>);
        }

        [TestMethod]
        public void Replay_SameEntityDestroyedTypedAndUntyped_ThrowsInvalidEntityAndFaultsWorld()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DuplicateWorld>();
            var plain = global::StarEcs.Ecs.Spawn<DuplicateWorld, PlainArchetype>().Commit();
            Entity<DuplicateWorld> entity = plain;
            global::StarEcs.Ecs.DestroyBuffered(plain);
            global::StarEcs.Ecs.DestroyBuffered(entity);

            var failure = Assert.ThrowsExactly<InvalidEntityException>(global::StarEcs.Ecs.Replay<DuplicateWorld>);

            var faulted = Assert.ThrowsExactly<InvalidOperationException>(() => _ = plain.IsAlive);
            Assert.AreSame(failure, faulted.InnerException);
        }

        [TestMethod]
        public void Replay_DestroyOfANarrowedDefaultPlainEntity_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NoneWorld>();

            global::StarEcs.Ecs.DestroyBuffered(default(Entity).As<NoneWorld>());

            Assert.ThrowsExactly<InvalidEntityException>(global::StarEcs.Ecs.Replay<NoneWorld>);
        }

        private readonly struct DiedWorld : IWorld;

        private readonly struct DuplicateWorld : IWorld;

        private readonly struct NoneWorld : IWorld;
    }
}
