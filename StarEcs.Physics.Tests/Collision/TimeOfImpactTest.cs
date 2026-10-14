using System.Numerics;
using StarEcs.Physics.Tests.Geometry;

namespace StarEcs.Physics.Tests.Collision;

[TestClass]
public sealed class TimeOfImpactTest
{
    private const float Slop = 0.005f;

    private static readonly DistanceProxy Point = DistanceProxy.FromPoint(Vector2.Zero);

    private static DistanceProxy Box(float halfWidth, float halfHeight) => DistanceProxy.FromPolygon(Shape2D.Polygon(TestOutlines.Box(halfWidth, halfHeight)).Parts[0]);

    private static Sweep Moving(Vector2 from, Vector2 to, float angleFrom = 0, float angleTo = 0) => new(Vector2.Zero, from, to, angleFrom, angleTo);

    private static Sweep Still(Vector2 at, float angle = 0) => Moving(at, at, angle, angle);

    [TestMethod]
    public void Compute_PointCrossingStaticBox_ReturnsEntryTime()
    {
        TimeOfImpactResult result = TimeOfImpact.Compute(Point, Moving(Vector2.Zero, new(10, 0)), Box(1, 1), Still(new(5, 0)), 1, Slop);

        Assert.AreEqual(TimeOfImpactState.Hit, result.State);
        Assert.AreEqual(0.4f, result.Fraction, 1e-3f);
        Assert.IsLessThanOrEqualTo(0.4f, result.Fraction);
    }

    [TestMethod]
    public void Compute_PointMissingBox_ReturnsSeparated() =>
        Assert.AreEqual(TimeOfImpactState.Separated, TimeOfImpact.Compute(Point, Moving(new(0, 3), new(10, 3)), Box(1, 1), Still(new(5, 0)), 1, Slop).State);

    [TestMethod]
    public void Compute_PointAgainstFastRotatingBox_FindsHitOfTheSweepingArm()
    {
        // The arm turns a quarter turn in one step; it misses the point at both ends of the step but sweeps through it near 45 degrees.
        Vector2 target = 2 * new Vector2(MathF.Sqrt(0.5f), MathF.Sqrt(0.5f));

        TimeOfImpactResult result = TimeOfImpact.Compute(Point, Still(target), Box(3, 0.1f), Moving(Vector2.Zero, Vector2.Zero, 0, MathF.PI / 2), 1, Slop);

        Assert.AreEqual(TimeOfImpactState.Hit, result.State);
        Assert.IsGreaterThan(0.4f, result.Fraction);
        Assert.IsLessThan(0.5f, result.Fraction);
    }

    [TestMethod]
    public void Compute_StartOverlapping_ReturnsOverlapped() =>
        Assert.AreEqual(TimeOfImpactState.Overlapped, TimeOfImpact.Compute(Point, Moving(new(5, 0), new(15, 0)), Box(1, 1), Still(new(5, 0)), 1, Slop).State);

    [TestMethod]
    public void Compute_FastBoxThroughThinWall_ReturnsHitBeforeTheWall()
    {
        TimeOfImpactResult result = TimeOfImpact.Compute(Box(0.5f, 0.5f), Moving(Vector2.Zero, new(20, 0)), Box(0.05f, 5), Still(new(10, 0)), 1, Slop);

        Assert.AreEqual(TimeOfImpactState.Hit, result.State);
        Assert.AreEqual(9.45f / 20, result.Fraction, 1e-3f);
    }

    [TestMethod]
    public void Compute_BothMovingTowardEachOther_ReturnsMeetingTime()
    {
        TimeOfImpactResult result = TimeOfImpact.Compute(Point, Moving(Vector2.Zero, new(10, 0)), Box(1, 1), Moving(new(10, 0), Vector2.Zero), 1, Slop);

        Assert.AreEqual(TimeOfImpactState.Hit, result.State);
        Assert.AreEqual(0.45f, result.Fraction, 1e-3f);
    }

    [TestMethod]
    public void Compute_OffsetLocalCenter_SweepsTheShapeAroundItsCenterOfMass()
    {
        // The box's origin sits 2 units from its center of mass, which stays at the world origin while the box makes a half turn.
        // Its long arm lies on the x axis at both ends of the step and sweeps through the point above the center near the quarter turn.
        Sweep sweep = new(new(-2, 0), Vector2.Zero, Vector2.Zero, 0, MathF.PI);

        TimeOfImpactResult result = TimeOfImpact.Compute(Point, Still(new(0, 2.5f)), Box(3, 0.2f), sweep, 1, Slop);

        Assert.AreEqual(TimeOfImpactState.Hit, result.State);
        Assert.IsGreaterThan(0.4f, result.Fraction);
        Assert.IsLessThan(0.5f, result.Fraction);
    }
}
