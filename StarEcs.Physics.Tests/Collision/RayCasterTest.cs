using System.Numerics;
using StarEcs.Physics.Tests.Geometry;

namespace StarEcs.Physics.Tests.Collision;

[TestClass]
public sealed class RayCasterTest
{
    private const float Tolerance = 1e-4f;

    private static readonly ConvexPolygon UnitBox = Shape2D.Polygon(TestOutlines.Box(1, 1)).Parts[0];

    private static Pose At(float x, float y, float angle = 0) => new(new(x, y), Rotation.FromAngle(angle));

    [TestClass]
    public sealed class CastCircle
    {
        [TestMethod]
        public void CastCircle_RayThroughCircle_HitsNearSurface()
        {
            Assert.IsTrue(RayCaster.CastCircle(Vector2.Zero, 1, At(5, 0), Vector2.Zero, new(10, 0), out RayCastResult hit));

            Assert.AreEqual(0.4f, hit.Fraction, Tolerance);
            Assert.AreEqual(-1f, hit.Normal.X, Tolerance);
        }

        [TestMethod]
        public void CastCircle_Miss_ReturnsFalse() => Assert.IsFalse(RayCaster.CastCircle(Vector2.Zero, 1, At(5, 0), new(0, 2), new(10, 0), out _));

        [TestMethod]
        public void CastCircle_OriginInside_ReturnsFalse() => Assert.IsFalse(RayCaster.CastCircle(Vector2.Zero, 1, At(5, 0), new(5, 0.5f), new(10, 0), out _));

        [TestMethod]
        public void CastCircle_TooShort_ReturnsFalse() => Assert.IsFalse(RayCaster.CastCircle(Vector2.Zero, 1, At(5, 0), Vector2.Zero, new(3, 0), out _));
    }

    [TestClass]
    public sealed class CastPolygon
    {
        [TestMethod]
        public void CastPolygon_RayThroughBox_HitsEntryFaceWithFaceNormal()
        {
            Assert.IsTrue(RayCaster.CastPolygon(UnitBox, At(5, 0), new(0, 0.3f), new(10, 0), out RayCastResult hit));

            Assert.AreEqual(0.4f, hit.Fraction, Tolerance);
            Assert.AreEqual(new Vector2(-1, 0), hit.Normal);
        }

        [TestMethod]
        public void CastPolygon_RotatedBox_HitsCorrectFace()
        {
            Assert.IsTrue(RayCaster.CastPolygon(UnitBox, At(5, 0, MathF.PI / 4), new(0, 0.2f), new(10, 0), out RayCastResult hit));

            Assert.AreEqual((5.2f - MathF.Sqrt(2)) / 10, hit.Fraction, Tolerance);
            Assert.AreEqual(-MathF.Sqrt(0.5f), hit.Normal.X, Tolerance);
            Assert.AreEqual(MathF.Sqrt(0.5f), hit.Normal.Y, Tolerance);
        }

        [TestMethod]
        public void CastPolygon_OriginInside_ReturnsFalse() => Assert.IsFalse(RayCaster.CastPolygon(UnitBox, At(5, 0), new(5, 0), new(10, 0), out _));

        [TestMethod]
        public void CastPolygon_ParallelOutsideFace_ReturnsFalse() => Assert.IsFalse(RayCaster.CastPolygon(UnitBox, At(5, 0), new(0, 1.5f), new(10, 0), out _));
    }
}
