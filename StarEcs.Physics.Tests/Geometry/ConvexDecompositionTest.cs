using System.Numerics;

namespace StarEcs.Physics.Tests.Geometry;

[TestClass]
public sealed class ConvexDecompositionTest
{
    [TestMethod]
    public void Decompose_ConvexOutlineOfEightVertices_ReturnsItUnchanged()
    {
        Vector2[] octagon = TestOutlines.RegularPolygon(8, 3);

        ConvexPolygon[] parts = ConvexDecomposition.Decompose(octagon);

        Assert.HasCount(1, parts);
        CollectionAssert.AreEquivalent(octagon, parts[0].Vertices);
    }

    [TestMethod]
    public void Decompose_ConvexOutlineOfTwentyVertices_SplitsIntoPartsOfAtMostEight() =>
        AssertValidDecomposition(TestOutlines.RegularPolygon(20, 10), ConvexDecomposition.Decompose(TestOutlines.RegularPolygon(20, 10)));

    [TestMethod]
    public void Decompose_LShape_PartsAreConvexWithTheOutlineArea() =>
        AssertValidDecomposition(TestOutlines.LShape(), ConvexDecomposition.Decompose(TestOutlines.LShape()));

    [TestMethod]
    public void Decompose_CombShape_EveryPartIsConvexAndCounterClockwise() =>
        AssertValidDecomposition(TestOutlines.Comb(5), ConvexDecomposition.Decompose(TestOutlines.Comb(5)));

    [TestMethod]
    public void Decompose_CollinearOutlineVertices_ProducesNoDegenerateParts()
    {
        Vector2[] boxWithMidpoints = [new(0, 0), new(1, 0), new(2, 0), new(2, 1), new(2, 2), new(1, 2), new(0, 2), new(0, 1)];

        ConvexPolygon[] parts = ConvexDecomposition.Decompose(boxWithMidpoints);

        AssertValidDecomposition(boxWithMidpoints, parts);
        Assert.HasCount(1, parts);
        Assert.HasCount(4, parts[0].Vertices);
    }

    [TestMethod]
    public void Decompose_HullLikeOutline_PartAreasSumToOutlineArea() =>
        AssertValidDecomposition(TestOutlines.Hull(), ConvexDecomposition.Decompose(TestOutlines.Hull()));

    [TestMethod]
    public void Decompose_RandomStarShapedOutlines_PartsAreConvexWithTheOutlineArea()
    {
        Random random = new(1234);
        for (var outlineIndex = 0; outlineIndex < 200; outlineIndex++)
        {
            var count = random.Next(3, 60);
            var outline = new Vector2[count];
            for (var index = 0; index < count; index++)
            {
                var angle = 2 * MathF.PI * (index + 0.8f * random.NextSingle()) / count;
                var radius = 10 + 90 * random.NextSingle();
                outline[index] = new(radius * MathF.Cos(angle), radius * MathF.Sin(angle));
            }

            AssertValidDecomposition(outline, ConvexDecomposition.Decompose(outline));
        }
    }

    private static void AssertValidDecomposition(ReadOnlySpan<Vector2> outline, ConvexPolygon[] parts)
    {
        var area = 0f;
        foreach (ConvexPolygon part in parts)
        {
            Assert.IsTrue(TestOutlines.IsStrictlyConvexCounterClockwise(part.Vertices), "A part is not strictly convex and counter-clockwise.");
            Assert.IsLessThanOrEqualTo(ConvexPolygon.MaxVertices, part.Vertices.Length);
            area += TestOutlines.SignedArea(part.Vertices);
        }

        Assert.AreEqual(TestOutlines.SignedArea(outline), area, 1e-3f * MathF.Max(1, TestOutlines.SignedArea(outline)));
    }
}
