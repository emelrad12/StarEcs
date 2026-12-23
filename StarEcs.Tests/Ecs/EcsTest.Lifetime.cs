using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

public sealed partial class EcsTest
{
    [TestClass]
    public sealed class Lifetime
    {
        [TestMethod]
        public void Duplicate_program_initialization_throws()
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Initialize(new global::StarEcs.EcsSettings { Assemblies = [] }));
        }

        [TestMethod]
        public void Duplicate_active_world_creation_throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DuplicateCreationWorld>();
            Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.CreateWorld<DuplicateCreationWorld>());
        }

        [TestMethod]
        public void Program_disposal_rejects_a_nonzero_active_world_count()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GuardWorld>();

            // On the owner thread, so the active world is the only reason to refuse.
            Assert.ThrowsExactly<InvalidOperationException>(() => EcsTestHost.RunOnOwner(() => { global::StarEcs.Ecs.Dispose(); return 0; }));
        }

        [TestMethod]
        public void EcsInitializationPinsTheSchedulerWithoutAWorld()
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => EcsTestHost.RunOnOwner(() => { StarEcs.Scheduling.Scheduler.Dispose(); return 0; }));
        }

        [TestMethod]
        public void WrongThreadEcsShutdownLeavesTheProgramActive()
        {
            Assert.ThrowsExactly<InvalidOperationException>(global::StarEcs.Ecs.Dispose);
            using var world = global::StarEcs.Ecs.CreateWorld<WrongThreadShutdownWorld>();
        }

        private readonly struct DuplicateCreationWorld : IWorld;

        private readonly struct GuardWorld : IWorld;

        private readonly struct WrongThreadShutdownWorld : IWorld;
    }
}
