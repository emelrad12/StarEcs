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
        public void Destroy_WorldEntity_DestroysItOnReplay()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<UntypedWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<UntypedWorld>();
            Entity<UntypedWorld> entity = global::StarEcs.Ecs.Spawn<UntypedWorld, PlainArchetype>();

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
            Entity entity = global::StarEcs.Ecs.Spawn<NarrowedWorld, PlainArchetype>();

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
            var plain = global::StarEcs.Ecs.Spawn<DiedWorld, PlainArchetype>();
            Entity<DiedWorld> entity = plain;
            global::StarEcs.Ecs.Destroy(plain);

            Assert.ThrowsExactly<InvalidEntityException>(() => ReplayCommands.Execute<DiedWorld>([ReplayCommands.Destroy(entity)]));
        }

        [TestMethod]
        public void Replay_SameEntityDestroyedTypedAndUntyped_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DuplicateWorld>();
            var plain = global::StarEcs.Ecs.Spawn<DuplicateWorld, PlainArchetype>();
            Entity<DuplicateWorld> entity = plain;

            Assert.ThrowsExactly<InvalidEntityException>(() => ReplayCommands.Execute<DuplicateWorld>([ReplayCommands.Destroy(plain)], [ReplayCommands.Destroy(entity)]));
            Assert.IsTrue(plain.IsAlive);
        }

        [TestMethod]
        public void Replay_DestroyOfANarrowedDefaultPlainEntity_ThrowsInvalidEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NoneWorld>();

            Assert.ThrowsExactly<InvalidEntityException>(() => ReplayCommands.Execute<NoneWorld>([ReplayCommands.Destroy(default(Entity).As<NoneWorld>())]));
        }

        private readonly struct DiedWorld : IWorld;

        private readonly struct DuplicateWorld : IWorld;

        private readonly struct NoneWorld : IWorld;
    }
}

/// <summary>Builds the destroy command a buffer records for a handle, so a replay can run without a buffer that would keep a failed command.</summary>
file static class ReplayCommands
{
    internal static MutationCommand Destroy<TEntity>(in TEntity entity) where TEntity : struct, IEntity => MutationCommand.ForDestroy(entity.ArchetypeId, entity.Slot, entity.Generation);

    /// <summary>Validates and applies the commands as one run per array, as a buffer replays one run per chunk.</summary>
    internal static void Execute<TWorld>(params MutationCommand[][] runs) where TWorld : struct, IWorld
    {
        ReadOnlySpan<ReadOnlyMemory<MutationCommand>> memories = [.. runs.Select(run => new ReadOnlyMemory<MutationCommand>(run))];
        MutationReplay.Apply<TWorld>(memories, MutationReplay.Validate<TWorld>(memories));
    }
}
