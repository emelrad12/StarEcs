using System.Numerics;

namespace StarEcs.Physics.Tests.Geometry;

[TestClass]
public sealed class Shape2DTest
{
    [TestClass]
    public sealed class Circle
    {
        [TestMethod]
        [DataRow(0f)]
        [DataRow(-1f)]
        [DataRow(float.NaN)]
        [DataRow(float.PositiveInfinity)]
        public void Circle_InvalidRadius_Throws(float radius) => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Shape2D.Circle(radius));

        [TestMethod]
        public void Circle_NonFiniteCenter_Throws() => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Shape2D.Circle(1, new(float.NaN, 0)));

        [TestMethod]
        public void Circle_OffsetCenter_LocalBoundsCoverCircle()
        {
            Shape2D circle = Shape2D.Circle(2, new(3, -1));

            Assert.AreEqual(ShapeKind.Circle, circle.Kind);
            Assert.AreEqual(new Aabb(new(1, -3), new(5, 1)), circle.LocalBounds);
        }
    }

    [TestClass]
    public sealed class Polygon
    {
        [TestMethod]
        public void Polygon_FewerThanThreeVertices_Throws() => Assert.ThrowsExactly<ArgumentException>(() => Shape2D.Polygon([new(0, 0), new(1, 0)]));

        [TestMethod]
        public void Polygon_MoreThanMaximumVertices_Throws() =>
            Assert.ThrowsExactly<ArgumentException>(() => Shape2D.Polygon(TestOutlines.RegularPolygon(Shape2D.MaxOutlineVertices + 1, 100)));

        [TestMethod]
        public void Polygon_MaximumVertices_IsDecomposed()
        {
            Vector2[] star = TestOutlines.Star(Shape2D.MaxOutlineVertices / 2, 100, 60);

            Shape2D shape = Shape2D.Polygon(star);

            Assert.AreEqual(TestOutlines.SignedArea(star), PartArea(shape), 1e-1f);
            AssertPartsConvex(shape);
        }

        [TestMethod]
        public void Polygon_NonFiniteVertex_Throws() => Assert.ThrowsExactly<ArgumentException>(() => Shape2D.Polygon([new(0, 0), new(1, 0), new(float.NaN, 1)]));

        [TestMethod]
        public void Polygon_DuplicateVertex_Throws() =>
            Assert.ThrowsExactly<ArgumentException>(() => Shape2D.Polygon([new(0, 0), new(2, 0), new(2, 2), new(2, 0), new(0, 2)]));

        [TestMethod]
        public void Polygon_ZeroArea_Throws() => Assert.ThrowsExactly<ArgumentException>(() => Shape2D.Polygon([new(0, 0), new(1, 1), new(2, 2)]));

        [TestMethod]
        public void Polygon_SelfIntersecting_Throws() => Assert.ThrowsExactly<ArgumentException>(() => Shape2D.Polygon([new(0, 0), new(2, 2), new(2, 0), new(0, 2)]));

        [TestMethod]
        public void Polygon_ClockwiseOutline_IsAccepted()
        {
            Vector2[] clockwise = TestOutlines.LShape();
            Array.Reverse(clockwise);

            Shape2D shape = Shape2D.Polygon(clockwise);

            Assert.AreEqual(6f, PartArea(shape), 1e-4f);
            AssertPartsConvex(shape);
        }

        [TestMethod]
        public void Polygon_ConvexOutline_HasOnePart()
        {
            Shape2D shape = Shape2D.Polygon(TestOutlines.Box(2, 1));

            Assert.AreEqual(ShapeKind.Polygon, shape.Kind);
            Assert.HasCount(1, shape.Parts);
            Assert.HasCount(4, shape.Parts[0].Vertices);
        }

        [TestMethod]
        public void Polygon_ConcaveOutline_PartsAreConvexAndCoverItsArea()
        {
            Shape2D shape = Shape2D.Polygon(TestOutlines.Hull());

            Assert.IsGreaterThan(1, shape.Parts.Length);
            Assert.AreEqual(TestOutlines.SignedArea(TestOutlines.Hull()), PartArea(shape), 1e-2f);
            AssertPartsConvex(shape);
        }

        [TestMethod]
        public void Polygon_LocalBounds_CoverOutline() => Assert.AreEqual(new Aabb(new(-38, -24), new(60, 24)), Shape2D.Polygon(TestOutlines.Hull()).LocalBounds);

        [TestMethod]
        public void Polygon_SourceArrayChangedAfterCreation_ShapeIsUnchanged()
        {
            Vector2[] outline = TestOutlines.Box(1, 1);
            Shape2D shape = Shape2D.Polygon(outline);

            outline[0] = new(-50, -50);

            Assert.AreEqual(new Aabb(new(-1, -1), new(1, 1)), shape.LocalBounds);
            CollectionAssert.DoesNotContain(shape.Parts[0].Vertices, new Vector2(-50, -50));
        }

        private static float PartArea(Shape2D shape) => shape.Parts.Sum(part => TestOutlines.SignedArea(part.Vertices));

        private static void AssertPartsConvex(Shape2D shape)
        {
            foreach (ConvexPolygon part in shape.Parts)
            {
                Assert.IsTrue(TestOutlines.IsStrictlyConvexCounterClockwise(part.Vertices), "A part is not strictly convex and counter-clockwise.");
                Assert.IsLessThanOrEqualTo(ConvexPolygon.MaxVertices, part.Vertices.Length);
            }
        }
    }
}
