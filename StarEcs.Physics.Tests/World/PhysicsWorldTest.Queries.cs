using System.Numerics;
using StarEcs.Physics.Tests.Geometry;

namespace StarEcs.Physics.Tests.World;

public sealed partial class PhysicsWorldTest
{
    [TestClass]
    public sealed class Queries
    {
        private readonly struct CircleWorld;
        private readonly struct ExcludedWorld;
        private readonly struct FilterWorld;
        private readonly struct BeforeStepWorld;
        private readonly struct NotchWorld;
        private readonly struct ClosestWorld;
        private readonly struct MissWorld;
        private readonly struct SnapshotWorld;
        private readonly struct TryGetWorld;
        private readonly struct TryGetOtherWorld;

        private static List<PhysicsEntity> OverlapCircle<TWorld>(TestPhysics<TWorld> scope, Vector2 center, float radius, CollisionFilter filter = default)
        {
            List<PhysicsEntity> results = [];
            scope.Physics.OverlapCircle(center, radius, filter, results);
            return results;
        }

        [TestMethod]
        public void OverlapCircle_Scene_ReturnsBodiesTouchingCircle()
        {
            using TestPhysics<CircleWorld> scope = new();
            Entity<CircleWorld, TestShip> near = scope.Ship(Vector2.Zero);
            scope.Ship(new(3, 0));
            scope.Wall(new(10, 0), Shape2D.Circle(1));
            scope.Run(1);

            List<PhysicsEntity> results = OverlapCircle(scope, new(1.4f, 0), 1);

            Assert.HasCount(1, results);
            Assert.IsTrue(scope.Physics.TryGet(results[0], out Entity<CircleWorld, TestShip> found));
            Assert.AreEqual(near, found);
        }

        [TestMethod]
        public void OverlapCircle_SensorsAndDisabledColliders_AreExcluded()
        {
            using TestPhysics<ExcludedWorld> scope = new();
            scope.Ship(Vector2.Zero).Get<TestShape>().Value.IsSensor = true;
            scope.Rock(new(0, 3)).Get<TestShape>().Value.CollisionsDisabled = true;
            scope.Run(1);

            Assert.IsEmpty(OverlapCircle(scope, new(0, 1.5f), 3));
        }

        [TestMethod]
        public void OverlapCircle_Filter_IsHonoured()
        {
            using TestPhysics<FilterWorld> scope = new();
            scope.Ship(Vector2.Zero).Get<TestShape>().Value.Filter = new() { Categories = 4 };
            scope.Run(1);

            Assert.IsEmpty(OverlapCircle(scope, Vector2.Zero, 1, new() { IgnoreMask = 4 }));
            Assert.HasCount(1, OverlapCircle(scope, Vector2.Zero, 1, new() { IgnoreMask = 8 }));
        }

        [TestMethod]
        public void OverlapCircle_BeforeFirstStep_ReturnsNothing()
        {
            using TestPhysics<BeforeStepWorld> scope = new();
            scope.Ship(Vector2.Zero);

            Assert.IsEmpty(OverlapCircle(scope, Vector2.Zero, 1));
        }

        [TestMethod]
        public void OverlapAabb_ConcaveNotch_TestsExactShapeNotBounds()
        {
            using TestPhysics<NotchWorld> scope = new();
            scope.Wall(Vector2.Zero, Shape2D.Polygon(TestOutlines.LShape()));
            scope.Run(1);
            List<PhysicsEntity> inNotch = [];
            List<PhysicsEntity> onArm = [];

            scope.Physics.OverlapAabb(new(new(2, 2), new(3, 2.5f)), default, inNotch);
            scope.Physics.OverlapAabb(new(new(0.5f, 2), new(3, 2.5f)), default, onArm);

            Assert.IsEmpty(inNotch);
            Assert.HasCount(1, onArm);
        }

        [TestMethod]
        public void RayCast_SeveralTargets_ReturnsClosestHit()
        {
            using TestPhysics<ClosestWorld> scope = new();
            scope.Ship(new(6, 0));
            Entity<ClosestWorld, TestRock> nearest = scope.Rock(new(3, 0));
            scope.Wall(new(9, 0), Shape2D.Circle(1));
            scope.Run(1);

            Assert.IsTrue(scope.Physics.RayCast(Vector2.Zero, new(20, 0), default, out RayHit hit));

            Assert.IsTrue(scope.Physics.TryGet(hit.Entity, out Entity<ClosestWorld, TestRock> found));
            Assert.AreEqual(nearest, found);
            Assert.AreEqual(2.5f, hit.Point.X, 1e-4f);
            Assert.AreEqual(-1f, hit.Normal.X, 1e-4f);
            Assert.AreEqual(0.125f, hit.Fraction, 1e-5f);
        }

        [TestMethod]
        public void RayCast_Miss_ReturnsFalse()
        {
            using TestPhysics<MissWorld> scope = new();
            scope.Ship(new(3, 2));
            scope.Run(1);

            Assert.IsFalse(scope.Physics.RayCast(Vector2.Zero, new(20, 0), default, out _));
        }

        [TestMethod]
        public void RayCast_TransformWrittenAfterStep_UsesEndOfStepPose()
        {
            using TestPhysics<SnapshotWorld> scope = new();
            Entity<SnapshotWorld, TestShip> ship = scope.Ship(new(3, 0));
            scope.Run(1);

            ship.Get<TestPose>().Value.Position = new(3, 50);

            Assert.IsTrue(scope.Physics.RayCast(Vector2.Zero, new(20, 0), default, out _));
        }

        [TestMethod]
        public void TryGet_MatchingArchetype_ReturnsTypedHandle()
        {
            using TestPhysics<TryGetWorld> scope = new();
            Entity<TryGetWorld, TestRock> rock = scope.Rock(Vector2.Zero);
            scope.Run(1);

            Assert.IsTrue(scope.Physics.TryGet(OverlapCircle(scope, Vector2.Zero, 0.1f).Single(), out Entity<TryGetWorld, TestRock> found));
            Assert.AreEqual(rock, found);
        }

        [TestMethod]
        public void TryGet_OtherArchetype_ReturnsFalse()
        {
            using TestPhysics<TryGetOtherWorld> scope = new();
            scope.Rock(Vector2.Zero);
            scope.Run(1);

            Assert.IsFalse(scope.Physics.TryGet(OverlapCircle(scope, Vector2.Zero, 0.1f).Single(), out Entity<TryGetOtherWorld, TestShip> _));
        }
    }
}
