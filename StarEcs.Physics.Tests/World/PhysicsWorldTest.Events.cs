using System.Numerics;

namespace StarEcs.Physics.Tests.World;

public sealed partial class PhysicsWorldTest
{
    [TestClass]
    public sealed class StepEvents
    {
        private readonly struct BeginWorld;
        private readonly struct EndWorld;
        private readonly struct HitWorld;
        private readonly struct GentleWorld;
        private readonly struct DestroyedWorld;
        private readonly struct SensorWorld;
        private readonly struct SensorPushWorld;
        private readonly struct DisabledWorld;
        private readonly struct FilterWorld;

        private static List<EventRecorder<TWorld, TestShip, TestRock>> RunAndCollect<TWorld>(TestPhysics<TWorld> scope, int steps)
        {
            List<EventRecorder<TWorld, TestShip, TestRock>> perStep = [];
            for (var step = 0; step < steps; step++)
            {
                scope.Run(1);
                perStep.Add(new EventRecorder<TWorld, TestShip, TestRock>().Collect(scope.Physics));
            }

            return perStep;
        }

        [TestMethod]
        public void Step_BodiesStartTouching_RaisesOneContactBegin()
        {
            using TestPhysics<BeginWorld> scope = new();
            Entity<BeginWorld, TestShip> ship = scope.Ship(new(-1.2f, 0), new(3, 0));
            Entity<BeginWorld, TestRock> rock = scope.Rock(Vector2.Zero);

            var begins = RunAndCollect(scope, 30).SelectMany(recorder => recorder.Begins).ToList();

            Assert.HasCount(1, begins);
            Assert.AreEqual(ship, begins[0].A);
            Assert.AreEqual(rock, begins[0].B);
            Assert.AreEqual(1f, begins[0].Event.Normal.X, 1e-3f);
            Assert.AreEqual(3f, begins[0].Event.ApproachSpeed, 0.1f);
        }

        [TestMethod]
        public void Step_BodiesSeparate_RaisesOneContactEnd()
        {
            using TestPhysics<EndWorld> scope = new();
            scope.Ship(new(-0.5f, 0), new(-3, 0));
            scope.Rock(new(0.5f, 0), new(3, 0));

            var steps = RunAndCollect(scope, 10);

            Assert.HasCount(1, steps[0].Begins);
            Assert.HasCount(1, steps.SelectMany(recorder => recorder.Ends).ToList());
        }

        [TestMethod]
        public void Step_HardImpact_RaisesContactHitWithImpulse()
        {
            using TestPhysics<HitWorld> scope = new();
            scope.Ship(new(-2, 0), new(10, 0), mass: 2);
            scope.Rock(Vector2.Zero, mass: 2);

            var hits = RunAndCollect(scope, 30).SelectMany(recorder => recorder.Hits).ToList();

            Assert.HasCount(1, hits);
            Assert.AreEqual(10f, hits[0].Event.ApproachSpeed, 0.2f);
            // Perfectly inelastic equal masses: each ends at 5 m/s, so the ship received an impulse of 2 kg x 5 m/s.
            Assert.AreEqual(10f, hits[0].Event.NormalImpulse, 0.5f);
        }

        [TestMethod]
        public void Step_GentleTouchBelowThreshold_RaisesNoHit()
        {
            using TestPhysics<GentleWorld> scope = new();
            scope.Ship(new(-1.05f, 0), new(0.5f, 0));
            scope.Rock(Vector2.Zero);

            var steps = RunAndCollect(scope, 30);

            Assert.HasCount(1, steps.SelectMany(recorder => recorder.Begins).ToList());
            Assert.IsEmpty(steps.SelectMany(recorder => recorder.Hits).ToList());
        }

        [TestMethod]
        public void Step_EntityDestroyedWhileTouching_RaisesContactEnd()
        {
            using TestPhysics<DestroyedWorld> scope = new();
            scope.Ship(new(-0.45f, 0));
            Entity<DestroyedWorld, TestRock> rock = scope.Rock(new(0.45f, 0));
            scope.Run(1);

            Ecs.Destroy(rock);
            scope.Run(1);

            var ends = new EventRecorder<DestroyedWorld, TestShip, TestRock>().Collect(scope.Physics).Ends.ToList();
            Assert.HasCount(1, ends);
            Assert.IsFalse(ends[0].B.IsAlive);
        }

        [TestMethod]
        public void Step_SensorOverlap_RaisesSensorBeginAndEnd()
        {
            using TestPhysics<SensorWorld> scope = new();
            Entity<SensorWorld, TestShip> sensor = scope.Ship(new(-3, 0), new(6, 0));
            sensor.Get<TestShape>().Value.IsSensor = true;
            Entity<SensorWorld, TestRock> rock = scope.Rock(Vector2.Zero);

            var steps = RunAndCollect(scope, 60);

            var begins = steps.SelectMany(recorder => recorder.SensorBegins).ToList();
            var ends = steps.SelectMany(recorder => recorder.SensorEnds).ToList();
            Assert.HasCount(1, begins);
            Assert.HasCount(1, ends);
            Assert.AreEqual(sensor, begins[0].Sensor);
            Assert.AreEqual(rock, begins[0].Visitor);
            Assert.IsEmpty(steps.SelectMany(recorder => recorder.Begins).ToList());
        }

        [TestMethod]
        public void Step_SensorOverlap_DoesNotPush()
        {
            using TestPhysics<SensorPushWorld> scope = new();
            Entity<SensorPushWorld, TestShip> sensor = scope.Ship(new(-3, 0), new(6, 0));
            sensor.Get<TestShape>().Value.IsSensor = true;
            Entity<SensorPushWorld, TestRock> rock = scope.Rock(Vector2.Zero);

            scope.Run(60);

            Assert.AreEqual(Vector2.Zero, rock.Get<TestPose>().Value.Position);
            Assert.AreEqual(6f, sensor.Get<TestMotion>().Value.Linear.X, 1e-4f);
        }

        [TestMethod]
        public void Step_DisabledCollider_NeitherCollidesNorRaisesEvents()
        {
            using TestPhysics<DisabledWorld> scope = new();
            Entity<DisabledWorld, TestShip> phased = scope.Ship(new(-3, 0), new(6, 0));
            phased.Get<TestShape>().Value.CollisionsDisabled = true;
            Entity<DisabledWorld, TestRock> rock = scope.Rock(Vector2.Zero);

            var steps = RunAndCollect(scope, 60);

            Assert.AreEqual(Vector2.Zero, rock.Get<TestPose>().Value.Position);
            Assert.IsEmpty(steps.SelectMany(recorder => recorder.Begins).ToList());
        }

        [TestMethod]
        public void Step_FilteredPair_DoesNotCollide()
        {
            using TestPhysics<FilterWorld> scope = new();
            Entity<FilterWorld, TestShip> fighter = scope.Ship(new(-3, 0), new(6, 0));
            fighter.Get<TestShape>().Value.Filter = new() { Categories = 2, IgnoreMask = 1 };
            Entity<FilterWorld, TestRock> carrier = scope.Rock(Vector2.Zero);
            carrier.Get<TestShape>().Value.Filter = new() { Categories = 1 };

            var steps = RunAndCollect(scope, 60);

            Assert.AreEqual(Vector2.Zero, carrier.Get<TestPose>().Value.Position);
            Assert.IsEmpty(steps.SelectMany(recorder => recorder.Begins).ToList());
        }
    }
}
