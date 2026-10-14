namespace StarEcs.Physics.Tests.World;

public sealed partial class PhysicsWorldTest
{
    [TestClass]
    public sealed class Create
    {
        private readonly struct ReturnsWorld;
        private readonly struct SecondWorld;
        private readonly struct InactiveWorld;
        private readonly struct InvalidSettingsWorld;
        private readonly struct RecreatedWorld;

        [TestMethod]
        public void Create_ActiveEcsWorld_ReturnsWorld()
        {
            using TestPhysics<ReturnsWorld> scope = new(register: false);

            Assert.IsNotNull(scope.Physics);
        }

        [TestMethod]
        public void Create_SecondWorldForSameMarker_Throws()
        {
            using TestPhysics<SecondWorld> scope = new(register: false);

            Assert.ThrowsExactly<InvalidOperationException>(() => PhysicsWorld.Create<SecondWorld>(new()));
        }

        [TestMethod]
        public void Create_InactiveEcsWorld_Throws() => Assert.ThrowsExactly<InvalidOperationException>(() => PhysicsWorld.Create<InactiveWorld>(new()));

        [TestMethod]
        public void Create_InvalidSettings_Throws()
        {
            using WorldLifetime<InvalidSettingsWorld> world = Ecs.CreateWorld<InvalidSettingsWorld>();

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PhysicsWorld.Create<InvalidSettingsWorld>(new() { SubstepCount = 0 }));
            PhysicsWorld.Create<InvalidSettingsWorld>(new()).Dispose();
        }

        [TestMethod]
        public void Create_AfterDispose_CanCreateAgain()
        {
            using WorldLifetime<RecreatedWorld> world = Ecs.CreateWorld<RecreatedWorld>();
            PhysicsWorld.Create<RecreatedWorld>(new()).Dispose();

            PhysicsWorld.Create<RecreatedWorld>(new()).Dispose();
        }
    }

    [TestClass]
    public sealed class Dispose
    {
        private readonly struct TwiceWorld;
        private readonly struct StepWorld;

        [TestMethod]
        public void Dispose_Twice_Throws()
        {
            using TestPhysics<TwiceWorld> scope = new();
            scope.DisposePhysics();

            Assert.ThrowsExactly<ObjectDisposedException>(scope.Physics.Dispose);
        }

        [TestMethod]
        public void Dispose_ThenStep_Throws()
        {
            using TestPhysics<StepWorld> scope = new();
            scope.DisposePhysics();

            Assert.ThrowsExactly<ObjectDisposedException>(() => scope.Physics.Step(TestPhysics<StepWorld>.TimeStep));
        }
    }

    [TestClass]
    public sealed class Registration
    {
        private readonly struct TwiceWorld;
        private readonly struct OtherKindWorld;
        private readonly struct AfterStepWorld;

        [TestMethod]
        public void AddDynamicBodies_SameArchetypeTwice_Throws()
        {
            using TestPhysics<TwiceWorld> scope = new(register: false);
            scope.Physics.AddDynamicBodies<TestShip, TestPose, TestMotion, TestMass, TestShape>();

            Assert.ThrowsExactly<InvalidOperationException>(scope.Physics.AddDynamicBodies<TestShip, TestPose, TestMotion, TestMass, TestShape>);
        }

        [TestMethod]
        public void AddStaticBodies_ArchetypeAlreadyRegistered_Throws()
        {
            using TestPhysics<OtherKindWorld> scope = new(register: false);
            scope.Physics.AddDynamicBodies<TestShip, TestPose, TestMotion, TestMass, TestShape>();

            Assert.ThrowsExactly<InvalidOperationException>(scope.Physics.AddStaticBodies<TestShip, TestPose, TestShape>);
        }

        [TestMethod]
        public void AddMoving_AfterFirstStep_Throws()
        {
            using TestPhysics<AfterStepWorld> scope = new(register: false);
            scope.Physics.Step(TestPhysics<AfterStepWorld>.TimeStep);

            Assert.ThrowsExactly<InvalidOperationException>(scope.Physics.AddMoving<TestDebris, TestPose, TestMotion>);
        }
    }
}
