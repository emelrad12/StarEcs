using System.Numerics;

namespace StarEcs.Physics.Tests.Geometry;

[TestClass]
public sealed class SimplePolygonCheckTest
{
    [TestMethod]
    public void IsSimple_ConvexOutline_ReturnsTrue() => Assert.IsTrue(SimplePolygonCheck.IsSimple(TestOutlines.RegularPolygon(12, 5)));

    [TestMethod]
    public void IsSimple_ConcaveOutline_ReturnsTrue() => Assert.IsTrue(SimplePolygonCheck.IsSimple(TestOutlines.Hull()));

    [TestMethod]
    public void IsSimple_BowTie_ReturnsFalse() => Assert.IsFalse(SimplePolygonCheck.IsSimple([new(0, 0), new(2, 2), new(2, 0), new(0, 2)]));

    [TestMethod]
    public void IsSimple_NonAdjacentEdgesTouchAtVertex_ReturnsFalse()
    {
        // The vertex (2, 0) lies on the bottom edge from (0, 0) to (4, 0).
        Vector2[] outline = [new(0, 0), new(4, 0), new(4, 4), new(2, 0), new(0, 4)];

        Assert.IsFalse(SimplePolygonCheck.IsSimple(outline));
    }

    [TestMethod]
    public void IsSimple_AdjacentEdgesFoldBack_ReturnsFalse() => Assert.IsFalse(SimplePolygonCheck.IsSimple([new(0, 0), new(4, 0), new(2, 0), new(2, 3)]));

    [TestMethod]
    public void IsSimple_ManyVertexStar_ReturnsTrue() => Assert.IsTrue(SimplePolygonCheck.IsSimple(TestOutlines.Star(100, 50, 30)));
}
