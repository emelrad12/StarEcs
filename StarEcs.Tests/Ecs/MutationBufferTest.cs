using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>Untyped buffered destroys. The replay validation cases run the replay directly, as a failed public replay would keep its commands queued.</summary>
[TestClass]
public sealed class MutationBufferTest
{
    [TestClass]
    public sealed class Destroy
    {
        [TestMethod]
        public void Destroy_AnyEntity_DestroysItOnReplay()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<UntypedWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<UntypedWorld>();
            AnyEntity<UntypedWorld> entity = global::StarEcs.Ecs.Spawn<UntypedWorld, PlainArchetype>();

            buffer.Destroy(entity);
            var aliveBeforeReplay = entity.IsAlive;
            buffer.Replay();

            Assert.IsTrue(aliveBeforeReplay);
            Assert.IsFalse(entity.IsAlive);
        }

        private readonly struct UntypedWorld : IWorld;
    }

    [TestClass]
    public sealed class Replay
    {
        [TestMethod]
        public void Replay_UntypedDestroyOfAnEntityThatDied_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DiedWorld>();
            var plain = global::StarEcs.Ecs.Spawn<DiedWorld, PlainArchetype>();
            AnyEntity<DiedWorld> entity = plain;
            global::StarEcs.Ecs.Destroy(plain);

            Assert.ThrowsExactly<InvalidEntityException>(() => MutationReplay.Execute<DiedWorld>([MutationCommand.ForDestroy(entity)]));
        }

        [TestMethod]
        public void Replay_SameEntityDestroyedTypedAndUntyped_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DuplicateWorld>();
            var plain = global::StarEcs.Ecs.Spawn<DuplicateWorld, PlainArchetype>();
            AnyEntity<DuplicateWorld> entity = plain;

            Assert.ThrowsExactly<InvalidEntityException>(() => MutationReplay.Execute<DuplicateWorld>([MutationCommand.ForDestroy(plain), MutationCommand.ForDestroy(entity)]));
            Assert.IsTrue(plain.IsAlive);
        }

        private readonly struct DiedWorld : IWorld;

        private readonly struct DuplicateWorld : IWorld;
    }
}
