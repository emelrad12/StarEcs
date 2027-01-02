using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

/// <summary>The shortest way out of an overlap of two shapes, checked against ways found by trying them all.</summary>
[TestClass]
public class WayOutTest
{
    /// <summary>How far pieces of the sizes used here may overlap and still count as touching.</summary>
    private const float Touching = 0.011f;

    private readonly ShapeRegistry _shapes = new();
    private readonly Random _random = new(4);

    [TestMethod]
    public void Find_OnePieceEach_GoesTheDepthOfTheOverlapAlongItsNormal()
    {
        AreNear(new Vector3(0.4f, 0, 0), Find([Cube(Vector3.Zero, 1)], [Cube(new Vector3(1.6f, 0.3f, 0.2f), 1)]), 1e-5f, "two boxes");
        AreNear(new Vector3(0, -0.5f, 0), Find([Primitive.Sphere(Vector3.Zero, 1)], [Primitive.Sphere(new Vector3(0, -1.5f, 0), 1)]), 1e-5f, "two spheres");
        AreNear(new Vector3(0, 0, 0.7f), Find([Primitive.Capsule(-Vector3.UnitX, Vector3.UnitX, 0.5f)], [Cube(new Vector3(0, 0, 0.8f), 1)]), 1e-5f, "a capsule and a box");
        AreNear(new Vector3(0.4f, 0, 0), Find([TestHulls.BoxHull(Vector3.Zero, Vector3.One)], [TestHulls.BoxHull(new Vector3(1.6f, 0.3f, 0.2f), Vector3.One)]), 1e-5f, "two convex hulls");
    }

    [TestMethod]
    public void Find_PiecesThatOnlyTouch_IsNoWay()
    {
        Assert.AreEqual(Vector3.Zero, Find([Cube(Vector3.Zero, 1)], [Cube(new Vector3(1.995f, 0, 0), 1)]));
        Assert.AreEqual(Vector3.Zero, Find([Cube(Vector3.Zero, 1)], [Cube(new Vector3(9, 0, 0), 1)]));
    }

    [TestMethod]
    public void Find_InTheCornerOfTwoWalls_GoesOutOfBothAtOnce()
    {
        Primitive[] corner = [Primitive.Box(new Vector3(0, 0, -5), Quaternion.Identity, new Vector3(50, 50, 5)), Primitive.Box(new Vector3(-5, 0, 0), Quaternion.Identity, new Vector3(5, 50, 50))];

        AreNear(new Vector3(0.6f, 0, 0.8f), Find(corner, [Cube(new Vector3(0.4f, 0, 0.2f), 1)]), 1e-5f, "way");
    }

    /// <remarks>
    /// If all boxes stand square to the axes, each part of the shortest way is zero or takes one box just to the face of another. The search does not look at
    /// every way, so once in a while it settles for one that is a little longer.
    /// </remarks>
    [TestMethod]
    public void Find_ShapesOfBoxesSquareToEachOther_IsNearlyAlwaysTheShortestOfAllWays()
    {
        int longer = 0;
        for (int run = 0; run < 300; run++)
        {
            Primitive[] a = [.. Enumerable.Range(0, 3).Select(_ => SquareBox())], b = [.. Enumerable.Range(0, 2).Select(_ => SquareBox())];

            Vector3 way = Find(a, b);

            float shortest = float.PositiveInfinity;
            float[] ofX = Parts(at => at.X), ofY = Parts(at => at.Y), ofZ = Parts(at => at.Z);
            foreach (float x in ofX)
            foreach (float y in ofY)
            foreach (float z in ofZ)
            {
                var tried = new Vector3(x, y, z);
                if (tried.Length() < shortest && !a.Any(one => b.Any(other => Overlap(one, other, tried) > 1e-3f))) shortest = tried.Length();
            }

            // It may leave pieces overlapping by as much as touching ones may, so it may be a little shorter.
            Assert.IsGreaterThan(shortest - 0.03f, way.Length(), $"run {run}: {way}");
            Assert.IsLessThan(1.25f * shortest + 0.03f, way.Length(), $"run {run}: {way}");
            if (way.Length() > shortest + 0.03f) longer++;
            Assert.DoesNotContain(one => b.Any(other => Overlap(one, other, way) > Touching), a, $"run {run}: {way} ends clear");

            float[] Parts(Func<Vector3, float> part) =>
                [0, .. a.SelectMany(one => b.SelectMany(other => new[] { 1, -1 }.Select(side => part(one.Centre - other.Centre) + side * part(one.HalfExtents + other.HalfExtents))))];
        }

        Assert.IsLessThan(10, longer, "of 300 ways that are longer than the shortest");

        static float Overlap(Primitive one, Primitive other, Vector3 way)
        {
            Vector3 depth = one.HalfExtents + other.HalfExtents - Vector3.Abs(other.Centre + way - one.Centre);
            return MathF.Min(depth.X, MathF.Min(depth.Y, depth.Z));
        }

        Primitive SquareBox() => Primitive.Box(Point(4), Quaternion.Identity, new Vector3(1) + Vector3.Abs(Point(3)));
    }

    [TestMethod]
    public void Find_TurnedShapesOfAnyPieces_EndsClearAndNoStraightWayIsShorter()
    {
        for (int run = 0; run < 100; run++)
        {
            // Of round pieces only a few of their many directions are looked at, so a way out of them may be a little longer than the shortest.
            bool round = run % 2 == 1;
            ShapeData a = Shape([.. Enumerable.Range(0, 3).Select(_ => AnyPiece(round))]), b = Shape([.. Enumerable.Range(0, 2).Select(_ => AnyPiece(round))]);
            Quaternion rotationA = TestBodies.Turn(_random), rotationB = TestBodies.Turn(_random);
            Vector3 offset = Point(3);

            Vector3 way = new WayOut(_shapes.Table, a, rotationA, b, rotationB, offset).Find(out _);

            Assert.IsLessThanOrEqualTo(Touching, Depth(way), $"run {run}: {way} ends clear");
            if (round || way.Length() < 0.1f) continue;
            for (int tried = 0; tried < 300; tried++)
            {
                Vector3 other = TestBodies.Direction(_random) * (way.Length() * 0.98f - 0.05f);
                Assert.IsGreaterThan(0f, Depth(other), $"run {run}: {way} is not the shortest, {other} is clear too");
            }

            float Depth(Vector3 moved) => ShapeMath.SweepShapes(_shapes.Table, a, rotationA, b, rotationB, offset + moved, Vector3.Zero, out SweepHit hit) ? hit.Depth : 0;
        }
    }

    /// <remarks>Of convex hulls only a few directions are looked at, so the way out of them need not be the shortest.</remarks>
    [TestMethod]
    [DataRow(3)]
    [DataRow(12)]
    public void Find_TurnedShapesOfConvexHulls_EndsClearNoFartherThanTheShapesReach(int pieces)
    {
        for (int run = 0; run < 100; run++)
        {
            ShapeData a = Shape([.. Enumerable.Range(0, pieces).Select(_ => Wedge())]), b = Shape([.. Enumerable.Range(0, 2).Select(_ => Wedge()), AnyPiece(round: true)]);
            Quaternion rotationA = TestBodies.Turn(_random), rotationB = TestBodies.Turn(_random);
            Vector3 offset = Point(3);

            Vector3 way = new WayOut(_shapes.Table, a, rotationA, b, rotationB, offset).Find(out _);

            bool overlaps = ShapeMath.SweepShapes(_shapes.Table, a, rotationA, b, rotationB, offset + way, Vector3.Zero, out SweepHit hit);
            Assert.IsLessThanOrEqualTo(Touching, overlaps ? hit.Depth : 0, $"run {run}: {way} ends clear");
            Assert.IsLessThanOrEqualTo(a.BoundRadius + b.BoundRadius + offset.Length(), way.Length(), $"run {run}");
        }
    }

    /// <remarks>There are too many ways out of these to look at all, so the one found need not be the shortest.</remarks>
    [TestMethod]
    public void Find_ManyPiecesDeepInEachOther_EndsClearNoFartherThanTheShapesReach()
    {
        for (int run = 0; run < 30; run++)
        {
            ShapeData a = Shape([.. Enumerable.Range(0, 30).Select(_ => Primitive.Box(Point(20), TestBodies.Turn(_random), new Vector3(2) + Vector3.Abs(Point(6))))]);
            ShapeData b = Shape([.. Enumerable.Range(0, 30).Select(_ => Primitive.Box(Point(20), TestBodies.Turn(_random), new Vector3(2) + Vector3.Abs(Point(6))))]);

            Vector3 offset = Point(2);

            Vector3 way = new WayOut(_shapes.Table, a, Quaternion.Identity, b, Quaternion.Identity, offset).Find(out _);

            bool overlaps = ShapeMath.SweepShapes(_shapes.Table, a, Quaternion.Identity, b, Quaternion.Identity, offset + way, Vector3.Zero, out SweepHit hit);
            Assert.IsLessThan(0.05f, overlaps ? hit.Depth : 0, $"run {run}: how deep they overlap at the end");
            Assert.IsLessThanOrEqualTo(a.BoundRadius + b.BoundRadius + offset.Length(), way.Length(), $"run {run}");
        }
    }

    private Vector3 Find(Primitive[] a, Primitive[] b)
    {
        ShapeData shapeA = Shape(a), shapeB = Shape(b);
        return new WayOut(_shapes.Table, shapeA, Quaternion.Identity, shapeB, Quaternion.Identity, Vector3.Zero).Find(out _);
    }

    private ShapeData Shape(Primitive[] primitives)
    {
        int id = _shapes.Register(new ShapeDefinition(primitives, 0, 0));
        return _shapes.Table.Shapes[id];
    }

    private static Primitive Cube(Vector3 centre, float half) => Primitive.Box(centre, Quaternion.Identity, new Vector3(half));

    private Primitive AnyPiece(bool round) => (round ? _random.Next(3) : 0) switch
    {
        0 => Primitive.Box(Point(4), TestBodies.Turn(_random), new Vector3(1) + Vector3.Abs(Point(3))),
        1 => Primitive.Sphere(Point(4), 1 + _random.NextSingle() * 2),
        _ => Primitive.Capsule(Point(4), TestBodies.Turn(_random), 1 + _random.NextSingle() * 3, 1),
    };

    /// <summary>A convex hull that reaches much farther from its middle to one side than to the other.</summary>
    private Primitive Wedge()
    {
        Vector3[] corners = [new(-3, -2, -1), new(-3, 2, -1), new(-3, 0, 2), new(2, -1, -1), new(2, 1, -1), new(3, 0, 0)];
        Vector3 centre = Point(4);
        Quaternion rotation = TestBodies.Turn(_random);
        return Primitive.Hull(corners.Select(corner => centre + Vector3.Transform(corner, rotation)).ToArray());
    }

    /// <summary>A point in a cube that reaches so far from the origin along each axis.</summary>
    private Vector3 Point(float reach) => (new Vector3(_random.NextSingle(), _random.NextSingle(), _random.NextSingle()) * 2 - Vector3.One) * reach;
}
