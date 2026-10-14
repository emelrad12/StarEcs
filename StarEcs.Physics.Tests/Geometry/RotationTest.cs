using System.Numerics;

namespace StarEcs.Physics.Tests.Geometry;

[TestClass]
public sealed class RotationTest
{
    private const float Tolerance = 1e-5f;

    [TestMethod]
    public void FromAngle_QuarterTurn_RotatesXToY()
    {
        Vector2 rotated = Rotation.FromAngle(MathF.PI / 2).Rotate(Vector2.UnitX);

        Assert.AreEqual(0f, rotated.X, Tolerance);
        Assert.AreEqual(1f, rotated.Y, Tolerance);
    }

    [TestMethod]
    public void InverseRotate_AfterRotate_ReturnsOriginal()
    {
        Rotation rotation = Rotation.FromAngle(2.3f);
        Vector2 original = new(3, -7);

        Vector2 roundTrip = rotation.InverseRotate(rotation.Rotate(original));

        Assert.AreEqual(original.X, roundTrip.X, Tolerance);
        Assert.AreEqual(original.Y, roundTrip.Y, Tolerance);
    }

    [TestMethod]
    [DataRow(MathF.PI, MathF.PI)]
    [DataRow(-MathF.PI, MathF.PI)]
    [DataRow(3 * MathF.PI / 2, -MathF.PI / 2)]
    [DataRow(-3 * MathF.PI / 2, MathF.PI / 2)]
    [DataRow(7 * MathF.PI + 0.25f, -MathF.PI + 0.25f)]
    [DataRow(0.5f, 0.5f)]
    public void NormalizeAngle_AnyAngle_WrapsIntoMinusPiExclusiveToPiInclusive(float angle, float expected) =>
        Assert.AreEqual(expected, Rotation.NormalizeAngle(angle), 1e-4f);
}
