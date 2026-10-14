using System.Numerics;

namespace StarEcs.Physics.Tests.Geometry;

[TestClass]
public sealed class AabbTest
{
    private static readonly Aabb Unit = new(Vector2.Zero, Vector2.One);

    [TestClass]
    public sealed class Overlaps
    {
        [TestMethod]
        public void Overlaps_SharedEdge_ReturnsTrue() => Assert.IsTrue(Unit.Overlaps(new(new(1, 0), new(2, 1))));

        [TestMethod]
        public void Overlaps_Separated_ReturnsFalse() => Assert.IsFalse(Unit.Overlaps(new(new(1.01f, 0), new(2, 1))));

        [TestMethod]
        public void Overlaps_Contained_ReturnsTrue() => Assert.IsTrue(Unit.Overlaps(new(new(0.25f, 0.25f), new(0.75f, 0.75f))));
    }

    [TestClass]
    public sealed class Contains
    {
        [TestMethod]
        public void Contains_PointOnBoundary_ReturnsTrue() => Assert.IsTrue(Unit.Contains(new(1, 0.5f)));

        [TestMethod]
        public void Contains_PointOutside_ReturnsFalse() => Assert.IsFalse(Unit.Contains(new(0.5f, -0.01f)));
    }

    [TestClass]
    public sealed class Inflate
    {
        [TestMethod]
        public void Inflate_PositiveAmount_GrowsEverySide() => Assert.AreEqual(new Aabb(new(-2, -2), new(3, 3)), Unit.Inflate(2));
    }

    [TestClass]
    public sealed class Union
    {
        [TestMethod]
        public void Union_DisjointBoxes_CoversBoth() => Assert.AreEqual(new Aabb(new(-3, 0), new(1, 5)), Aabb.Union(Unit, new(new(-3, 2), new(-2, 5))));
    }
}
