using System.Numerics;
using StarEcs.Physics.Tests.Geometry;

namespace StarEcs.Physics.Tests.World;

public sealed partial class PhysicsWorldTest
{
    [TestClass]
    public sealed class StepCasters
    {
        private readonly struct CrossWorld;
        private readonly struct RotatingWorld;
        private readonly struct NearestWorld;
        private readonly struct InsideWorld;
        private readonly struct KeepsMovingWorld;
        private readonly struct FilterWorld;
        private readonly struct SensorWorld;
        private readonly struct DisabledWorld;
        private readonly struct StaticWorld;
        private readonly struct BeamWorld;
        private readonly struct ZeroBeamWorld;

        private static List<(Entity<TWorld, TestShot> Caster, Entity<TWorld, TestRock> Target, CastHitEvent Event)> RockHits<TWorld>(TestPhysics<TWorld> scope)
        {
            EventRecorder<TWorld, TestShot, TestRock> recorder = new();
            scope.Physics.DispatchCastHits<TestShot, TestRock, EventRecorder<TWorld, TestShot, TestRock>>(recorder).Complete();
            return [.. recorder.CastHits];
        }

        [TestMethod]
        public void Step_ProjectileCrossesTargetWithinOneStep_ReportsHitAtEntryPoint()
        {
            using TestPhysics<CrossWorld> scope = new();
            Entity<CrossWorld, TestShot> shot = scope.Shot(new(-5, 0), new(360, 0));
            Entity<CrossWorld, TestRock> rock = scope.Rock(Vector2.Zero);

            scope.Run(1);

            var hits = RockHits(scope);
            Assert.HasCount(1, hits);
            Assert.AreEqual(shot, hits[0].Caster);
            Assert.AreEqual(rock, hits[0].Target);
            Assert.AreEqual(-0.5f, hits[0].Event.Point.X, 0.01f);
            Assert.AreEqual(-1f, hits[0].Event.Normal.X, 1e-3f);
            Assert.AreEqual(0.75f, hits[0].Event.Fraction, 2e-3f);
            Assert.AreEqual(4.5f, hits[0].Event.Distance, 0.01f);
        }

        [TestMethod]
        public void Step_ProjectileAgainstFastRotatingTarget_ReportsHit()
        {
            using TestPhysics<RotatingWorld> scope = new();
            scope.Shot(2 * new Vector2(MathF.Sqrt(0.5f), MathF.Sqrt(0.5f)), Vector2.Zero);
            Entity<RotatingWorld, TestRock> arm = scope.Rock(Vector2.Zero, shape: Shape2D.Polygon(TestOutlines.Box(3, 0.1f)));
            arm.Get<TestMotion>().Value.Angular = MathF.PI / 2 / TestPhysics<RotatingWorld>.TimeStep;

            scope.Run(1);

            var hits = RockHits(scope);
            Assert.HasCount(1, hits);
            Assert.IsGreaterThan(0.4f, hits[0].Event.Fraction);
            Assert.IsLessThan(0.5f, hits[0].Event.Fraction);
        }

        [TestMethod]
        public void Step_ProjectilePathCrossesTwoTargets_ReportsOnlyTheNearest()
        {
            using TestPhysics<NearestWorld> scope = new();
            scope.Shot(new(-3, 0), new(360, 0));
            Entity<NearestWorld, TestRock> near = scope.Rock(Vector2.Zero);
            scope.Rock(new(2, 0));

            scope.Run(1);

            var hits = RockHits(scope);
            Assert.HasCount(1, hits);
            Assert.AreEqual(near, hits[0].Target);
        }

        [TestMethod]
        public void Step_ProjectileStartsInsideTarget_ReportsNoHitForIt()
        {
            // The shot starts inside one convex part of the L-shaped rock and travels on through its other parts before reaching the second rock.
            using TestPhysics<InsideWorld> scope = new();
            scope.Shot(new(0.5f, 0.5f), new(360, 0));
            scope.Rock(Vector2.Zero, shape: Shape2D.Polygon(TestOutlines.LShape()));
            Entity<InsideWorld, TestRock> beyond = scope.Rock(new(5, 0.5f));

            scope.Run(1);

            var hits = RockHits(scope);
            Assert.HasCount(1, hits);
            Assert.AreEqual(beyond, hits[0].Target);
        }

        [TestMethod]
        public void Step_ProjectileAfterHit_KeepsMoving()
        {
            using TestPhysics<KeepsMovingWorld> scope = new();
            Entity<KeepsMovingWorld, TestShot> shot = scope.Shot(new(-5, 0), new(360, 0));
            scope.Rock(Vector2.Zero);

            scope.Run(1);

            Assert.HasCount(1, RockHits(scope));
            Assert.AreEqual(1f, shot.Get<TestPose>().Value.Position.X, 1e-3f);
            Assert.AreEqual(360f, shot.Get<TestMotion>().Value.Linear.X);
        }

        [TestMethod]
        public void Step_FilteredTarget_IsNotHit()
        {
            using TestPhysics<FilterWorld> scope = new();
            scope.Shot(new(-5, 0), new(360, 0)).Get<TestCast>().Value.Filter = new() { IgnoreMask = 1 };
            scope.Rock(Vector2.Zero).Get<TestShape>().Value.Filter = new() { Categories = 1 };

            scope.Run(1);

            Assert.IsEmpty(RockHits(scope));
        }

        [TestMethod]
        public void Step_SensorTarget_IsNeverHit()
        {
            using TestPhysics<SensorWorld> scope = new();
            scope.Shot(new(-5, 0), new(360, 0));
            scope.Rock(Vector2.Zero).Get<TestShape>().Value.IsSensor = true;

            scope.Run(1);

            Assert.IsEmpty(RockHits(scope));
        }

        [TestMethod]
        public void Step_DisabledCaster_DoesNotCast()
        {
            using TestPhysics<DisabledWorld> scope = new();
            scope.Shot(new(-5, 0), new(360, 0)).Get<TestCast>().Value.Disabled = true;
            scope.Rock(Vector2.Zero);

            scope.Run(1);

            Assert.IsEmpty(RockHits(scope));
        }

        [TestMethod]
        public void Step_StaticTarget_IsHit()
        {
            using TestPhysics<StaticWorld> scope = new();
            scope.Shot(new(-5, 0), new(360, 0));
            Entity<StaticWorld, TestWall> wall = scope.Wall(Vector2.Zero, Shape2D.Polygon(TestOutlines.Box(0.05f, 3)));

            scope.Run(1);

            EventRecorder<StaticWorld, TestShot, TestWall> recorder = new();
            scope.Physics.DispatchCastHits<TestShot, TestWall, EventRecorder<StaticWorld, TestShot, TestWall>>(recorder).Complete();
            Assert.HasCount(1, recorder.CastHits);
            Assert.AreEqual(wall, recorder.CastHits.Single().Target);
        }

        [TestMethod]
        public void Step_Beam_ReportsFirstHitAndDistanceEveryStep()
        {
            using TestPhysics<BeamWorld> scope = new();
            scope.Shot(new(-5, 0), Vector2.Zero, CasterMode.Beam, length: 10);
            scope.Rock(Vector2.Zero);
            scope.Rock(new(2, 0));

            for (var step = 0; step < 3; step++)
            {
                scope.Run(1);

                var hits = RockHits(scope);
                Assert.HasCount(1, hits, $"Step {step} did not report exactly one hit.");
                Assert.AreEqual(4.5f, hits[0].Event.Distance, 1e-3f);
                Assert.AreEqual(0.45f, hits[0].Event.Fraction, 1e-4f);
                Assert.AreEqual(-1f, hits[0].Event.Normal.X, 1e-4f);
            }
        }

        [TestMethod]
        public void Step_BeamOfLengthZero_NeverHits()
        {
            using TestPhysics<ZeroBeamWorld> scope = new();
            scope.Shot(new(-0.6f, 0), Vector2.Zero, CasterMode.Beam);
            scope.Rock(Vector2.Zero);

            scope.Run(1);

            Assert.IsEmpty(RockHits(scope));
        }
    }
}
