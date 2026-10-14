using System.Numerics;
using StarEcs.Physics.Tests.Geometry;

namespace StarEcs.Physics.Tests.Collision;

[TestClass]
public sealed class DistanceQueryTest
{
    private const float Tolerance = 1e-4f;

    private static readonly DistanceProxy UnitBox = DistanceProxy.FromPolygon(Shape2D.Polygon(TestOutlines.Box(1, 1)).Parts[0]);

    private static Pose At(float x, float y, float angle = 0) => new(new(x, y), Rotation.FromAngle(angle));

    [TestMethod]
    public void Compute_SeparatedCircles_ReturnsGap()
    {
        DistanceResult result = DistanceQuery.Compute(DistanceProxy.FromCircle(Vector2.Zero, 1), At(0, 0), DistanceProxy.FromCircle(Vector2.Zero, 2), At(5, 0));

        Assert.AreEqual(2f, result.Distance, Tolerance);
        Assert.AreEqual(1f, result.PointA.X, Tolerance);
        Assert.AreEqual(3f, result.PointB.X, Tolerance);
    }

    [TestMethod]
    public void Compute_SeparatedBoxes_ReturnsClosestPoints()
    {
        DistanceResult result = DistanceQuery.Compute(UnitBox, At(0, 0), UnitBox, At(4, 0.5f));

        Assert.AreEqual(2f, result.Distance, Tolerance);
        Assert.AreEqual(1f, result.PointA.X, Tolerance);
        Assert.AreEqual(3f, result.PointB.X, Tolerance);
        Assert.AreEqual(result.PointA.Y, result.PointB.Y, Tolerance);
    }

    [TestMethod]
    public void Compute_OverlappingShapes_ReturnsZero() => Assert.AreEqual(0f, DistanceQuery.Compute(UnitBox, At(0, 0), UnitBox, At(1, 0.3f)).Distance);

    [TestMethod]
    public void Compute_PointAgainstBox_ReturnsDistanceToNearestFace() =>
        Assert.AreEqual(2f, DistanceQuery.Compute(DistanceProxy.FromPoint(Vector2.Zero), At(3, 0.5f), UnitBox, At(0, 0)).Distance, Tolerance);

    [TestMethod]
    public void Compute_PointAgainstRotatedBox_ReturnsDistanceToCorner() =>
        Assert.AreEqual(3 - MathF.Sqrt(2), DistanceQuery.Compute(DistanceProxy.FromPoint(Vector2.Zero), At(3, 0), UnitBox, At(0, 0, MathF.PI / 4)).Distance, Tolerance);
}
