using System.Numerics;
using StarEcs.Physics.Tests.Geometry;

namespace StarEcs.Physics.Tests.Collision;

[TestClass]
public sealed class ManifoldBuilderTest
{
    private const float Speculative = 0.1f;
    private const float Slop = 0.005f;
    private const float Tolerance = 1e-4f;

    private static readonly ConvexPolygon UnitBox = Shape2D.Polygon(TestOutlines.Box(1, 1)).Parts[0];

    private static Pose At(float x, float y, float angle = 0) => new(new(x, y), Rotation.FromAngle(angle));

    private static Vector2 WorldPoint(Pose poseA, in ManifoldPoint point) => poseA.Position + point.AnchorA;

    [TestClass]
    public sealed class CollideCircles
    {
        [TestMethod]
        public void CollideCircles_Overlapping_ReportsOnePointWithNegativeSeparation()
        {
            Manifold manifold = ManifoldBuilder.CollideCircles(Vector2.Zero, 1, At(0, 0), Vector2.Zero, 1, At(1.5f, 0), Speculative);

            Assert.AreEqual(1, manifold.PointCount);
            Assert.AreEqual(-0.5f, manifold.Points[0].Separation, Tolerance);
            Assert.AreEqual(0.75f, WorldPoint(At(0, 0), manifold.Points[0]).X, Tolerance);
        }

        [TestMethod]
        public void CollideCircles_GapWithinSpeculativeDistance_ReportsPositiveSeparation()
        {
            Manifold manifold = ManifoldBuilder.CollideCircles(Vector2.Zero, 1, At(0, 0), Vector2.Zero, 1, At(2.05f, 0), Speculative);

            Assert.AreEqual(1, manifold.PointCount);
            Assert.AreEqual(0.05f, manifold.Points[0].Separation, Tolerance);
        }

        [TestMethod]
        public void CollideCircles_GapBeyondSpeculativeDistance_ReportsNoPoints() =>
            Assert.AreEqual(0, ManifoldBuilder.CollideCircles(Vector2.Zero, 1, At(0, 0), Vector2.Zero, 1, At(2.2f, 0), Speculative).PointCount);

        [TestMethod]
        public void CollideCircles_Always_NormalPointsFromFirstToSecond()
        {
            Manifold manifold = ManifoldBuilder.CollideCircles(Vector2.Zero, 2.5f, At(0, 0), Vector2.Zero, 1, At(0, -3), Speculative);

            Assert.AreEqual(0f, manifold.Normal.X, Tolerance);
            Assert.AreEqual(-1f, manifold.Normal.Y, Tolerance);
        }

        [TestMethod]
        public void CollideCircles_OffsetLocalCenters_UseWorldCenters()
        {
            // A's local center (1, 0) rotated a quarter turn sits at (10, 1); B's sits at (10, 3).
            Pose poseA = At(10, 0, MathF.PI / 2);
            Manifold manifold = ManifoldBuilder.CollideCircles(new(1, 0), 1, poseA, new(0, 1), 1, At(10, 2), Speculative);

            Assert.AreEqual(1, manifold.PointCount);
            Assert.AreEqual(0f, manifold.Points[0].Separation, Tolerance);
            Assert.AreEqual(1f, manifold.Normal.Y, Tolerance);
            Assert.AreEqual(new Vector2(10, 2), WorldPoint(poseA, manifold.Points[0]));
        }

        [TestMethod]
        public void CollideCircles_CoincidentCenters_ReportsFiniteNormal()
        {
            Manifold manifold = ManifoldBuilder.CollideCircles(Vector2.Zero, 1, At(5, 5), Vector2.Zero, 1, At(5, 5), Speculative);

            Assert.AreEqual(1, manifold.PointCount);
            Assert.AreEqual(1f, manifold.Normal.Length(), Tolerance);
            Assert.AreEqual(-2f, manifold.Points[0].Separation, Tolerance);
        }
    }

    [TestClass]
    public sealed class CollidePolygonAndCircle
    {
        [TestMethod]
        public void CollidePolygonAndCircle_CircleAgainstFace_NormalIsFaceNormal()
        {
            Manifold manifold = ManifoldBuilder.CollidePolygonAndCircle(UnitBox, At(0, 0), Vector2.Zero, 0.5f, At(1.4f, 0.2f), Speculative);

            Assert.AreEqual(1, manifold.PointCount);
            Assert.AreEqual(new Vector2(1, 0), manifold.Normal);
            Assert.AreEqual(-0.1f, manifold.Points[0].Separation, Tolerance);
            Assert.AreEqual(0.95f, manifold.Points[0].AnchorA.X, Tolerance);
            Assert.AreEqual(0.2f, manifold.Points[0].AnchorA.Y, Tolerance);
        }

        [TestMethod]
        public void CollidePolygonAndCircle_CircleNearVertex_NormalPointsFromVertex()
        {
            Manifold manifold = ManifoldBuilder.CollidePolygonAndCircle(UnitBox, At(0, 0), Vector2.Zero, 0.5f, At(1.3f, 1.4f), Speculative);

            Assert.AreEqual(1, manifold.PointCount);
            Assert.AreEqual(0.6f, manifold.Normal.X, Tolerance);
            Assert.AreEqual(0.8f, manifold.Normal.Y, Tolerance);
            Assert.AreEqual(0f, manifold.Points[0].Separation, Tolerance);
        }

        [TestMethod]
        public void CollidePolygonAndCircle_CenterInsidePolygon_UsesLeastPenetratedFace()
        {
            Manifold manifold = ManifoldBuilder.CollidePolygonAndCircle(UnitBox, At(0, 0), Vector2.Zero, 0.2f, At(0.9f, 0), Speculative);

            Assert.AreEqual(new Vector2(1, 0), manifold.Normal);
            Assert.AreEqual(-0.3f, manifold.Points[0].Separation, Tolerance);
        }

        [TestMethod]
        public void CollidePolygonAndCircle_GapBeyondSpeculativeDistance_ReportsNoPoints() =>
            Assert.AreEqual(0, ManifoldBuilder.CollidePolygonAndCircle(UnitBox, At(0, 0), Vector2.Zero, 0.5f, At(1.7f, 0), Speculative).PointCount);

        [TestMethod]
        public void CollidePolygonAndCircle_RotatedPolygon_NormalIsRotatedFaceNormal()
        {
            Manifold manifold = ManifoldBuilder.CollidePolygonAndCircle(UnitBox, At(0, 0, MathF.PI / 2), Vector2.Zero, 0.5f, At(0, 1.4f), Speculative);

            Assert.AreEqual(0f, manifold.Normal.X, Tolerance);
            Assert.AreEqual(1f, manifold.Normal.Y, Tolerance);
            Assert.AreEqual(-0.1f, manifold.Points[0].Separation, Tolerance);
        }
    }

    [TestClass]
    public sealed class CollidePolygons
    {
        [TestMethod]
        public void CollidePolygons_BoxRestingOnBox_ReportsTwoPoints()
        {
            Manifold manifold = ManifoldBuilder.CollidePolygons(UnitBox, At(0, 0), UnitBox, At(0.5f, 1.95f), Speculative, Slop);

            Assert.AreEqual(2, manifold.PointCount);
            Assert.AreEqual(0f, manifold.Normal.X, Tolerance);
            Assert.AreEqual(1f, manifold.Normal.Y, Tolerance);
            float[] xs = [manifold.Points[0].AnchorA.X, manifold.Points[1].AnchorA.X];
            Array.Sort(xs);
            Assert.AreEqual(-0.5f, xs[0], Tolerance);
            Assert.AreEqual(1f, xs[1], Tolerance);
            Assert.AreEqual(-0.05f, manifold.Points[0].Separation, Tolerance);
            Assert.AreEqual(-0.05f, manifold.Points[1].Separation, Tolerance);
        }

        [TestMethod]
        public void CollidePolygons_RotatedCornerIntoFace_ReportsPointAtCorner()
        {
            Manifold manifold = ManifoldBuilder.CollidePolygons(UnitBox, At(0, 0), UnitBox, At(0, 1 + MathF.Sqrt(2) - 0.05f, MathF.PI / 4), Speculative, Slop);

            Assert.AreEqual(1, manifold.PointCount);
            Assert.AreEqual(0f, manifold.Points[0].AnchorA.X, Tolerance);
            Assert.AreEqual(0.975f, manifold.Points[0].AnchorA.Y, Tolerance);
            Assert.AreEqual(-0.05f, manifold.Points[0].Separation, Tolerance);
        }

        [TestMethod]
        public void CollidePolygons_GapWithinSpeculativeDistance_ReportsSpeculativePoints()
        {
            Manifold manifold = ManifoldBuilder.CollidePolygons(UnitBox, At(0, 0), UnitBox, At(0.3f, 2.05f), Speculative, Slop);

            Assert.AreEqual(2, manifold.PointCount);
            Assert.AreEqual(1f, manifold.Normal.Y, Tolerance);
            Assert.AreEqual(0.05f, manifold.Points[0].Separation, Tolerance);
            Assert.AreEqual(0.05f, manifold.Points[1].Separation, Tolerance);
        }

        [TestMethod]
        public void CollidePolygons_SeparatedCorners_UsesCornerToCornerNormal()
        {
            // B's bottom-left corner sits diagonally beyond A's top-right corner, so the closest features are two vertices.
            Manifold manifold = ManifoldBuilder.CollidePolygons(UnitBox, At(0, 0), UnitBox, At(2.03f, 2.04f), Speculative, Slop);

            Assert.AreEqual(1, manifold.PointCount);
            Assert.AreEqual(0.6f, manifold.Normal.X, Tolerance);
            Assert.AreEqual(0.8f, manifold.Normal.Y, Tolerance);
            Assert.AreEqual(0.05f, manifold.Points[0].Separation, Tolerance);
        }

        [TestMethod]
        public void CollidePolygons_GapBeyondSpeculativeDistance_ReportsNoPoints() =>
            Assert.AreEqual(0, ManifoldBuilder.CollidePolygons(UnitBox, At(0, 0), UnitBox, At(0.3f, 2.5f), Speculative, Slop).PointCount);

        [TestMethod]
        public void CollidePolygons_SmallSlide_KeepsFeatureIds()
        {
            Manifold before = ManifoldBuilder.CollidePolygons(UnitBox, At(0, 0), UnitBox, At(0.5f, 1.95f), Speculative, Slop);
            Manifold after = ManifoldBuilder.CollidePolygons(UnitBox, At(0, 0), UnitBox, At(0.52f, 1.95f), Speculative, Slop);

            CollectionAssert.AreEquivalent(new[] { before.Points[0].Id, before.Points[1].Id }, new[] { after.Points[0].Id, after.Points[1].Id });
            Assert.AreNotEqual(before.Points[0].Id, before.Points[1].Id);
        }

        [TestMethod]
        public void CollidePolygons_SwappedOrder_FlipsNormal()
        {
            Manifold forward = ManifoldBuilder.CollidePolygons(UnitBox, At(0, 0), UnitBox, At(0.5f, 1.95f), Speculative, Slop);
            Manifold swapped = ManifoldBuilder.CollidePolygons(UnitBox, At(0.5f, 1.95f), UnitBox, At(0, 0), Speculative, Slop);

            Assert.AreEqual(-forward.Normal.X, swapped.Normal.X, Tolerance);
            Assert.AreEqual(-forward.Normal.Y, swapped.Normal.Y, Tolerance);
            Assert.AreEqual(forward.PointCount, swapped.PointCount);
        }
    }
}
