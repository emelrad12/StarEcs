using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs;

public partial class MutationBufferTest
{
    [TestClass]
    public sealed class Lifecycle
    {
        private readonly struct EmptyDisposeWorld : IWorld;
        private readonly struct PreflightWorld : IWorld;
        private readonly struct ResultCleanupWorld : IWorld;
        private readonly struct FailedDisposeWorld : IWorld;
        private readonly struct RecreatedWorld : IWorld;
        private readonly struct InvalidationWorld : IWorld;

        [TestMethod]
        public void Empty_explicit_buffer_disposes_unregisters_and_is_one_shot()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<EmptyDisposeWorld>();
            var buffer = global::StarEcs.Ecs.CreateBuffer<EmptyDisposeWorld>();

            buffer.Dispose();
            var failure = Assert.ThrowsExactly<ObjectDisposedException>(buffer.Dispose);
            Assert.AreEqual(typeof(MutationBuffer<EmptyDisposeWorld>).FullName, failure.ObjectName);
        }

        [TestMethod]
        public void Buffer_and_world_preflight_reject_pending_commands_without_changing_them()
        {
            var world = global::StarEcs.Ecs.CreateWorld<PreflightWorld>();
            var buffer = global::StarEcs.Ecs.CreateBuffer<PreflightWorld>();
            buffer.Spawn<StorageArchetype>().Commit();

            Assert.ThrowsExactly<InvalidOperationException>(buffer.ThrowIfNotEmpty);
            Assert.ThrowsExactly<InvalidOperationException>(world.Dispose);

            buffer.Replay();
            Assert.AreEqual(1, ArchetypeState<PreflightWorld, StorageArchetype>.ActiveCount);

            // A refused disposal leaves the lifetime unused, so the world is disposed once its commands have replayed.
            buffer.Dispose();
            world.Dispose();
            using var recreated = global::StarEcs.Ecs.CreateWorld<PreflightWorld>();
        }

        [TestMethod]
        public void Failed_buffer_disposal_is_consumed_on_entry()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FailedDisposeWorld>();
            var buffer = global::StarEcs.Ecs.CreateBuffer<FailedDisposeWorld>();
            buffer.Spawn<StorageArchetype>().Commit();
            try
            {
                Assert.ThrowsExactly<InvalidOperationException>(buffer.Dispose);
                Assert.ThrowsExactly<InvalidOperationException>(buffer.ThrowIfNotEmpty);
                Assert.ThrowsExactly<ObjectDisposedException>(buffer.Dispose);
                Assert.ThrowsExactly<ObjectDisposedException>(() => buffer.Spawn<StorageArchetype>().Commit());
                Assert.ThrowsExactly<ObjectDisposedException>(buffer.Replay);
            }
            finally
            {
                // Failed disposal is terminal; detach this deliberately invalid fixture before world cleanup.
                WorldState<FailedDisposeWorld>.UnregisterBuffer(buffer);
            }
        }

        [TestMethod]
        public void Successful_world_disposal_clears_unresolved_results()
        {
            var world = global::StarEcs.Ecs.CreateWorld<ResultCleanupWorld>();
            MutationBuffer<ResultCleanupWorld> buffer;
            try
            {
                buffer = global::StarEcs.Ecs.CreateBuffer<ResultCleanupWorld>();
            }
            catch
            {
                world.Dispose();
                throw;
            }

            buffer.Spawn<StorageArchetype>().Commit(out var pending);
            buffer.Replay();
            buffer.Dispose();
            world.Dispose();

            Assert.ThrowsExactly<InvalidOperationException>(() => pending.Resolve());
        }

        [TestMethod]
        public void Explicit_buffer_cannot_cross_world_lifetimes()
        {
            var firstWorld = global::StarEcs.Ecs.CreateWorld<RecreatedWorld>();
            var buffer = global::StarEcs.Ecs.CreateBuffer<RecreatedWorld>();
            firstWorld.Dispose();

            using var secondWorld = global::StarEcs.Ecs.CreateWorld<RecreatedWorld>();
            Assert.ThrowsExactly<InvalidOperationException>(() => buffer.Spawn<StorageArchetype>().Commit());
            buffer.Dispose();
        }

        [TestMethod]
        public void World_disposal_invalidates_registered_buffers_before_the_world_can_be_recreated()
        {
            var world = global::StarEcs.Ecs.CreateWorld<InvalidationWorld>();
            var buffer = global::StarEcs.Ecs.CreateBuffer<InvalidationWorld>();

            world.Dispose();

            Assert.ThrowsExactly<InvalidOperationException>(() => buffer.Spawn<StorageArchetype>().Commit());
            buffer.Dispose();
        }
    }
}
