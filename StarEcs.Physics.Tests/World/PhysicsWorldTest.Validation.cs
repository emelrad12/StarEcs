using System.Numerics;

namespace StarEcs.Physics.Tests.World;

[TestClass]
public sealed partial class PhysicsWorldTest
{
    [TestClass]
    public sealed class StepValidation
    {
        private readonly struct NullShapeWorld;
        private readonly struct MassWorld;
        private readonly struct InertiaWorld;
        private readonly struct TransformWorld;
        private readonly struct BeamWorld;
        private readonly struct DeltaWorld;
        private readonly struct InactiveWorld;

        // Each case keeps a valid moving entity next to the invalid one and checks that the failed step left it untouched.
        private static void AssertStepThrowsWithoutWrites<TWorld>(TestPhysics<TWorld> scope)
        {
            Entity<TWorld, TestDebris> witness = scope.Debris(Vector2.Zero, new(10, 0));

            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => scope.Physics.Step(TestPhysics<TWorld>.TimeStep));

            StringAssert.Contains(exception.Message, "slot");
            Assert.AreEqual(Vector2.Zero, witness.Get<TestPose>().Value.Position);
        }

        [TestMethod]
        public void Step_NullShape_Throws()
        {
            using TestPhysics<NullShapeWorld> scope = new();
            scope.Ship(Vector2.Zero).Get<TestShape>().Value.Shape = null;

            AssertStepThrowsWithoutWrites(scope);
        }

        [TestMethod]
        [DataRow(0f)]
        [DataRow(-1f)]
        [DataRow(float.NaN)]
        [DoNotParallelize]
        public void Step_InvalidMass_Throws(float mass)
        {
            using TestPhysics<MassWorld> scope = new();
            scope.Ship(Vector2.Zero, mass: mass);

            AssertStepThrowsWithoutWrites(scope);
        }

        [TestMethod]
        public void Step_NegativeInertia_Throws()
        {
            using TestPhysics<InertiaWorld> scope = new();
            scope.Rock(Vector2.Zero, inertia: -1);

            AssertStepThrowsWithoutWrites(scope);
        }

        [TestMethod]
        public void Step_NonFiniteTransform_Throws()
        {
            using TestPhysics<TransformWorld> scope = new();
            scope.Wall(new(float.PositiveInfinity, 0), Shape2D.Circle(1));

            AssertStepThrowsWithoutWrites(scope);
        }

        [TestMethod]
        public void Step_NegativeBeamLength_Throws()
        {
            using TestPhysics<BeamWorld> scope = new();
            scope.Shot(Vector2.Zero, Vector2.Zero, CasterMode.Beam, length: -1);

            AssertStepThrowsWithoutWrites(scope);
        }

        [TestMethod]
        [DataRow(0f)]
        [DataRow(-1f)]
        [DataRow(float.NaN)]
        [DoNotParallelize]
        public void Step_NonPositiveDeltaTime_Throws(float deltaTime)
        {
            using TestPhysics<DeltaWorld> scope = new();

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => scope.Physics.Step(deltaTime));
        }

        [TestMethod]
        public void Step_InactiveEcsWorld_Throws()
        {
            WorldLifetime<InactiveWorld> world = Ecs.CreateWorld<InactiveWorld>();
            PhysicsWorld<InactiveWorld> physics = PhysicsWorld.Create<InactiveWorld>(new());
            world.Dispose();

            Assert.ThrowsExactly<InvalidOperationException>(() => physics.Step(TestPhysics<InactiveWorld>.TimeStep));
            physics.Dispose();
        }
    }
}
