using System.Numerics;
using StarEcs.Physics.Tests.Geometry;

namespace StarEcs.Physics.Tests.World;

public sealed partial class PhysicsWorldTest
{
    [TestClass]
    public sealed class StepMotion
    {
        private const float Tolerance = 1e-4f;

        private readonly struct EmptyWorld;
        private readonly struct DragWorld;
        private readonly struct RotationWorld;
        private readonly struct ForceWorld;
        private readonly struct CollideWorld;
        private readonly struct StaticWorld;
        private readonly struct DestroyedWorld;
        private readonly struct RestWorld;

        [TestMethod]
        public void Step_EmptyWorld_DoesNothing()
        {
            using TestPhysics<EmptyWorld> scope = new();

            scope.Run(3);
        }

        [TestMethod]
        public void Step_MovingEntity_IntegratesPositionWithDrag()
        {
            using TestPhysics<DragWorld> scope = new(new PhysicsSettings());
            Entity<DragWorld, TestDebris> debris = scope.Debris(Vector2.Zero, new(10, 0));

            scope.Run(1);

            var substep = TestPhysics<DragWorld>.TimeStep / 4;
            var speed = 10f;
            var distance = 0f;
            for (var index = 0; index < 4; index++)
            {
                speed /= 1 + substep * 0.1f;
                distance += substep * speed;
            }

            Assert.AreEqual(speed, debris.Get<TestMotion>().Value.Linear.X, Tolerance);
            Assert.AreEqual(distance, debris.Get<TestPose>().Value.Position.X, Tolerance);
        }

        [TestMethod]
        public void Step_RotationBeyondPi_IsWrittenBackNormalized()
        {
            using TestPhysics<RotationWorld> scope = new();
            Entity<RotationWorld, TestDebris> debris = scope.Debris(Vector2.Zero, angularVelocity: 30);
            debris.Get<TestPose>().Value.Rotation = 3;

            scope.Run(1);

            Assert.AreEqual(3.5f - 2 * MathF.PI, debris.Get<TestPose>().Value.Rotation, Tolerance);
        }

        [TestMethod]
        public void Step_DynamicBody_ClearsForceAndTorque()
        {
            using TestPhysics<ForceWorld> scope = new();
            Entity<ForceWorld, TestShip> ship = scope.Ship(Vector2.Zero, mass: 2, inertia: 4);
            ship.Get<TestMass>().Value.Force = new(120, 0);
            ship.Get<TestMass>().Value.Torque = 240;

            scope.Run(1);

            Assert.AreEqual(1f, ship.Get<TestMotion>().Value.Linear.X, Tolerance);
            Assert.AreEqual(1f, ship.Get<TestMotion>().Value.Angular, Tolerance);
            Assert.AreEqual(Vector2.Zero, ship.Get<TestMass>().Value.Force);
            Assert.AreEqual(0f, ship.Get<TestMass>().Value.Torque);
        }

        [TestMethod]
        public void Step_TwoBodiesCollide_SeparateConservingMomentum()
        {
            using TestPhysics<CollideWorld> scope = new();
            Entity<CollideWorld, TestShip> ship = scope.Ship(new(-2, 0), new(5, 0), mass: 2);
            Entity<CollideWorld, TestRock> rock = scope.Rock(new(2, 0), new(-5, 0), mass: 1);

            scope.Run(60);

            Vector2 momentum = 2 * ship.Get<TestMotion>().Value.Linear + rock.Get<TestMotion>().Value.Linear;
            Assert.AreEqual(5f, momentum.X, 1e-2f);
            Assert.IsGreaterThanOrEqualTo(1 - 0.01f, rock.Get<TestPose>().Value.Position.X - ship.Get<TestPose>().Value.Position.X);
        }

        [TestMethod]
        public void Step_StaticBody_NeverMoves()
        {
            using TestPhysics<StaticWorld> scope = new();
            Entity<StaticWorld, TestWall> wall = scope.Wall(new(1, 0), Shape2D.Polygon(TestOutlines.Box(0.5f, 2)), 0.3f);
            Entity<StaticWorld, TestShip> ship = scope.Ship(new(-2, 0), new(8, 0));

            scope.Run(60);

            Assert.AreEqual(new Vector2(1, 0), wall.Get<TestPose>().Value.Position);
            Assert.AreEqual(0.3f, wall.Get<TestPose>().Value.Rotation);
            Assert.IsLessThan(1f, ship.Get<TestPose>().Value.Position.X);
        }

        [TestMethod]
        public void Step_EntityDestroyedBetweenSteps_IsIgnored()
        {
            using TestPhysics<DestroyedWorld> scope = new();
            Entity<DestroyedWorld, TestShip> survivor = scope.Ship(new(0, 0), new(1, 0));
            Entity<DestroyedWorld, TestShip> doomed = scope.Ship(new(0.9f, 0));
            scope.Run(1);

            Ecs.Destroy(doomed);
            scope.Run(5);

            Assert.AreEqual(1f, survivor.Get<TestMotion>().Value.Linear.X, 0.6f);
        }

        [TestMethod]
        public void Step_DebrisWithDefaultDrag_ComesToRest()
        {
            using TestPhysics<RestWorld> scope = new(new PhysicsSettings());
            Entity<RestWorld, TestDebris> debris = scope.Debris(Vector2.Zero, new(5, 0));

            scope.Run(6000);

            Assert.IsLessThan(1e-3f, debris.Get<TestMotion>().Value.Linear.Length());
        }
    }

    [TestClass]
    public sealed class StepContinuous
    {
        private readonly struct TeleportWorld;
        private readonly struct WallWorld;
        private readonly struct HeadOnWorld;
        private readonly struct LeavingWorld;
        private readonly struct PressingWorld;

        /// <summary>A tenth-of-a-second step: at 10 units per second, a half-unit box crosses more than half its smallest extent and takes the continuous pass.</summary>
        private const float CoarseStep = 0.1f;

        /// <summary>A box whose right face starts 0.002 from the wall's left face at x = 1, inside the linear slop: the sweep reports a hit at fraction 0.</summary>
        private static Entity<TWorld, TestShip> BoxTouchingWall<TWorld>(TestPhysics<TWorld> scope, float velocityX)
        {
            scope.Wall(new(2, 0), Shape2D.Polygon(TestOutlines.Box(1, 5)));
            return scope.Ship(new(0.498f, 0), new(velocityX, 0), Shape2D.Polygon(TestOutlines.Box(0.5f, 0.5f)));
        }

        [TestMethod]
        public void Step_TeleportedBody_IsNotSweptAcrossTheJump()
        {
            using TestPhysics<TeleportWorld> scope = new();
            scope.Wall(new(5, 0), Shape2D.Polygon(TestOutlines.Box(0.05f, 5)));
            Entity<TeleportWorld, TestShip> ship = scope.Ship(Vector2.Zero, shape: Shape2D.Circle(0.25f));
            scope.Run(1);

            ship.Get<TestPose>().Value.Position = new(10, 0);
            scope.Run(1);

            Assert.AreEqual(new Vector2(10, 0), ship.Get<TestPose>().Value.Position);
            Assert.IsEmpty(new EventRecorder<TeleportWorld, TestShip, TestWall>().Collect(scope.Physics).Begins);
        }

        [TestMethod]
        public void Step_FastBodyTowardThinStaticWall_NeverPassesThrough()
        {
            using TestPhysics<WallWorld> scope = new();
            scope.Wall(new(10, 0), Shape2D.Polygon(TestOutlines.Box(0.05f, 5)));
            Entity<WallWorld, TestShip> ship = scope.Ship(Vector2.Zero, new(1000, 0), Shape2D.Polygon(TestOutlines.Box(0.25f, 0.25f)));

            for (var step = 0; step < 30; step++)
            {
                scope.Run(1);
                Assert.IsLessThan(10f, ship.Get<TestPose>().Value.Position.X, $"The body passed the wall at step {step}.");
            }
        }

        [TestMethod]
        public void Step_FastBodyLeavingAStaticWallItTouches_MovesItsWholeStep()
        {
            using TestPhysics<LeavingWorld> scope = new(TestPhysics<LeavingWorld>.NoDrag);
            Entity<LeavingWorld, TestShip> ship = BoxTouchingWall(scope, velocityX: -10);

            scope.Physics.Step(CoarseStep);

            Assert.AreEqual(-0.502f, ship.Get<TestPose>().Value.Position.X, 1e-3f);
        }

        [TestMethod]
        public void Step_FastBodyPressingIntoAStaticWallItTouches_IsStoppedByItsContact()
        {
            using TestPhysics<PressingWorld> scope = new(TestPhysics<PressingWorld>.NoDrag);
            Entity<PressingWorld, TestShip> ship = BoxTouchingWall(scope, velocityX: 10);

            for (var step = 0; step < 10; step++)
            {
                scope.Physics.Step(CoarseStep);
                Assert.IsLessThan(0.55f, ship.Get<TestPose>().Value.Position.X, $"The body sank into the wall at step {step}.");
            }
        }

        [TestMethod]
        public void Step_FastBodiesHeadOn_NeverPassThroughEachOther()
        {
            using TestPhysics<HeadOnWorld> scope = new();
            Entity<HeadOnWorld, TestShip> ship = scope.Ship(new(-5, 0), new(600, 0), Shape2D.Circle(0.1f));
            Entity<HeadOnWorld, TestRock> rock = scope.Rock(new(5, 0), new(-600, 0), Shape2D.Circle(0.1f));

            for (var step = 0; step < 30; step++)
            {
                scope.Run(1);
                Assert.IsLessThan(rock.Get<TestPose>().Value.Position.X, ship.Get<TestPose>().Value.Position.X, $"The bodies passed through each other at step {step}.");
            }
        }
    }
}
