using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

/// <summary>The points at which two primitives touch or nearly do.</summary>
[TestClass]
public class ManifoldTest
{
    private readonly WorldPrimitive _slab = Box(Vector3.Zero, new Vector3(5, 5, 1));

    [TestMethod]
    public void Find_FartherApartThanTheReach_FindsNone()
    {
        Assert.IsFalse(Manifold.Find(_slab, Box(new Vector3(0, 0, 2.2f), Vector3.One), 0.1f, out _));
        Assert.IsFalse(Manifold.Find(_slab, Sphere(0, 0, 2.2f, 1), 0.1f, out _));
        Assert.IsFalse(Manifold.Find(_slab, Capsule(new Vector3(0, 0, 2.2f), Vector3.UnitX, 1, 1), 0.1f, out _));
    }

    [TestMethod]
    [DataRow(0.05f)]
    [DataRow(-0.05f)]
    public void Find_BoxLyingOnABox_FindsItsFourCorners(float gap)
    {
        Manifold manifold = Found(_slab, Box(new Vector3(1, 2, 2 + gap), Vector3.One), 0.1f);

        AreNear(Vector3.UnitZ, manifold.Normal, 1e-5f, "normal");
        AssertPoints(manifold, gap, new Vector3(0, 1, 1 + gap / 2), new Vector3(2, 1, 1 + gap / 2), new Vector3(2, 3, 1 + gap / 2), new Vector3(0, 3, 1 + gap / 2));
    }

    [TestMethod]
    public void Find_BigBoxOnASmallOne_FindsTheCornersOfTheSmallOne()
    {
        Manifold manifold = Found(Box(Vector3.Zero, Vector3.One), Box(new Vector3(3, 0, 2), new Vector3(5, 5, 1)), 0.1f);

        AssertPoints(manifold, 0, new Vector3(-1, -1, 1), new Vector3(1, -1, 1), new Vector3(1, 1, 1), new Vector3(-1, 1, 1));
    }

    [TestMethod]
    public void Find_BoxOverhangingAnother_FindsThePartThatLiesOnIt()
    {
        Manifold manifold = Found(_slab, Box(new Vector3(5.5f, 0, 2), Vector3.One), 0.1f);

        AssertPoints(manifold, 0, new Vector3(4.5f, -1, 1), new Vector3(5, -1, 1), new Vector3(5, 1, 1), new Vector3(4.5f, 1, 1));
    }

    [TestMethod]
    public void Find_BoxTurnedOnAnother_KeepsFourCornersFarApart()
    {
        // Two equal squares with one turned by 45 degrees overlap in an octagon.
        Manifold manifold = Found(Box(Vector3.Zero, Vector3.One), Box(new Vector3(0, 0, 2), About(Vector3.UnitZ, 45), Vector3.One), 0.1f);

        Assert.AreEqual(4, manifold.Count);
        Vector3 middle = Vector3.Zero;
        for (int index = 0; index < 4; index++)
        {
            middle += manifold.Points[index].Position / 4;
            for (int other = index + 1; other < 4; other++) Assert.IsGreaterThan(0.7f, Vector3.Distance(manifold.Points[index].Position, manifold.Points[other].Position));
        }

        Assert.IsLessThan(0.4f, Vector3.Distance(Vector3.UnitZ, middle), "the points stand around the middle");
    }

    [TestMethod]
    public void Find_BoxTiltedOverAFace_FindsTheEdgeWithinReach()
    {
        WorldPrimitive tilted = Box(new Vector3(0, 0, 1 + MathF.Sqrt(2)), About(Vector3.UnitY, 44), Vector3.One);

        Manifold manifold = Found(_slab, tilted, 0.1f);

        AreNear(Vector3.UnitZ, manifold.Normal, 1e-4f, "normal");
        Assert.AreEqual(2, manifold.Count, "the two ends of the lower edge");
        Assert.AreEqual(2f, MathF.Abs(manifold.Points[0].Position.Y - manifold.Points[1].Position.Y), 1e-3f);
    }

    [TestMethod]
    public void Find_EdgesCrossing_FindsThePointWhereTheyPass()
    {
        WorldPrimitive lower = Box(Vector3.Zero, About(Vector3.UnitX, 45), Vector3.One), upper = Box(new Vector3(0.1f, 0.2f, 2 * MathF.Sqrt(2) + 0.02f), About(Vector3.UnitY, 45), Vector3.One);

        Manifold manifold = Found(lower, upper, 0.1f);

        AreNear(Vector3.UnitZ, manifold.Normal, 1e-4f, "normal");
        Assert.AreEqual(1, manifold.Count);
        AreNear(new Vector3(0.1f, 0, MathF.Sqrt(2) + 0.01f), manifold.Points[0].Position, 0.02f, "point");
        Assert.AreEqual(0.02f, manifold.Points[0].Gap, 1e-4f);
    }

    [TestMethod]
    public void Find_Sphere_FindsItsNearestPoint()
    {
        Manifold manifold = Found(_slab, Sphere(1, 2, 1.95f, 1), 0.1f);

        AssertPoints(manifold, -0.05f, new Vector3(1, 2, 0.975f));
        AreNear(Vector3.UnitZ, manifold.Normal, 1e-5f, "normal");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Find_CapsuleLyingOnABox_FindsBothItsEnds(bool capsuleFirst)
    {
        WorldPrimitive capsule = Capsule(new Vector3(0, 0, 2), Vector3.UnitX, 2, 1);

        Manifold manifold = capsuleFirst ? Found(capsule, _slab, 0.1f) : Found(_slab, capsule, 0.1f);

        AssertPoints(manifold, 0, new Vector3(-2, 0, 1), new Vector3(2, 0, 1));
        AreNear(capsuleFirst ? -Vector3.UnitZ : Vector3.UnitZ, manifold.Normal, 1e-4f, "normal");
    }

    [TestMethod]
    public void Find_CapsuleStandingOnABox_FindsOnePoint() =>
        AssertPoints(Found(_slab, Capsule(new Vector3(1, 0, 4), Vector3.UnitZ, 2, 1), 0.1f), 0, new Vector3(1, 0, 1));

    [TestMethod]
    public void Find_CapsuleAcrossAnEdge_FindsOnePointThere()
    {
        // It leans over the slab's edge at x = 5, with neither end near the slab.
        WorldPrimitive leaning = Capsule(new Vector3(5, 0, 1) + Vector3.Normalize(new Vector3(1, 0, 1)), Vector3.Normalize(new Vector3(1, 0, -1)), 3, 1);

        AssertPoints(Found(_slab, leaning, 0.1f), 0, new Vector3(5, 0, 1));
    }

    [TestMethod]
    public void Find_PairTheOtherWayRound_GivesTheSamePointsWithTheNormalReversed()
    {
        WorldPrimitive box = Box(new Vector3(1, 2, 1.97f), About(Vector3.UnitZ, 20), Vector3.One);

        Manifold forward = Found(_slab, box, 0.1f), backward = Found(box, _slab, 0.1f);

        AreNear(-forward.Normal, backward.Normal, 1e-5f, "normal");
        var points = new Vector3[forward.Count];
        for (int index = 0; index < points.Length; index++) points[index] = forward.Points[index].Position;
        AssertPoints(backward, -0.03f, points);
    }

    [TestMethod]
    public void Find_ConvexHullsWithTheCornersOfBoxes_TouchWhereTheBoxesDo()
    {
        (WorldPrimitive A, WorldPrimitive B, string What)[] pairs =
        [
            (_slab, Box(new Vector3(1, 2, 2.05f), Vector3.One), "lying on it, just apart"),
            (_slab, Box(new Vector3(1, 2, 1.95f), About(Vector3.UnitZ, 20), Vector3.One), "lying on it, pressed in"),
            (_slab, Box(new Vector3(5.5f, 0, 2), Vector3.One), "overhanging"),
            (_slab, Box(new Vector3(0, 0, 1 + MathF.Sqrt(2)), About(Vector3.UnitY, 44), Vector3.One), "tilted over a face"),
            (Box(Vector3.Zero, About(Vector3.UnitX, 45), Vector3.One), Box(new Vector3(0.1f, 0.2f, 2 * MathF.Sqrt(2) + 0.02f), About(Vector3.UnitY, 45), Vector3.One), "edges crossing"),
        ];
        foreach ((WorldPrimitive a, WorldPrimitive b, string what) in pairs)
        {
            Manifold expected = Found(a, b, 0.1f);
            WorldPrimitive hullA = HullOf(a), hullB = HullOf(b);
            foreach (Manifold manifold in new[] { Found(hullA, hullB, 0.1f), Found(a, hullB, 0.1f), Found(hullA, b, 0.1f) })
            {
                AreNear(expected.Normal, manifold.Normal, 1e-4f, what);
                Assert.AreEqual(expected.Count, manifold.Count, what);
                foreach (ManifoldPoint point in Points(manifold))
                {
                    ManifoldPoint same = Points(expected).MinBy(other => Vector3.Distance(other.Position, point.Position));
                    AreNear(same.Position, point.Position, 2e-3f, what);
                    Assert.AreEqual(same.Gap, point.Gap, 1e-3f, what);
                }
            }
        }
    }

    [TestMethod]
    public void Find_ConvexHullOnSeveralNearlyLevelFaces_StandsOnItsCornersAndNotOnOneFace()
    {
        // The crown's two slopes meet under the middle of the box and count as one face.
        Manifold manifold = Found(Hull(TestHulls.CrownedDeck(0.02f)), Box(new Vector3(0, 1.02f, 0), new Vector3(2, 1, 3)), 0.1f);

        AreNear(Vector3.UnitY, manifold.Normal, 1e-3f, "normal");
        AssertPoints(manifold, 0, new Vector3(-2, 0.02f, -3), new Vector3(2, 0.02f, -3), new Vector3(2, 0.02f, 3), new Vector3(-2, 0.02f, 3));
    }

    [TestMethod]
    [DataRow("box", "box")]
    [DataRow("box", "hull")]
    [DataRow("hull", "hull")]
    [DataRow("sphere", "hull")]
    [DataRow("capsule", "box")]
    public void Meet_RandomPath_TouchesWhereTheSweepEnds(string kindA, string kindB)
    {
        const float reach = 0.4f;
        var random = new Random(11);
        int met = 0, near = 0, missed = 0;
        for (int round = 0; round < 600; round++)
        {
            WorldPrimitive a = Any(random, kindA), b = Any(random, kindB);
            Vector3 from = TestHulls.Direction(random);
            b = b.Moved(from * (round % 3 == 0 ? 4 : 2.2f));
            Vector3 motion = (TestHulls.Direction(random) * 0.3f - from) * (round % 2 == 0 ? 4 : -1);

            bool hits = PrimitiveMath.Sweep(a, b, motion, 1, reach, out SweepHit hit, out bool isNear);
            Manifold expected = default;
            bool touches = (hits || isNear) && Manifold.Find(a, b.Moved(motion * hit.Time), reach, out expected);

            Assert.AreEqual(touches, Manifold.Meet(a, b, motion, reach, out Manifold actual, out SweepHit found, out _), $"round {round}");
            if (hits) met++;
            else if (isNear) near++;
            else missed++;
            if (!touches) continue;
            Assert.AreEqual((hit.Time, hit.Depth, hit.Normal), (found.Time, found.Depth, found.Normal), $"round {round}: hit");
            AreNear(expected.Normal, actual.Normal, 1e-4f, $"round {round}: normal");
            Assert.AreSequenceEqual(Points(expected).Select(point => point.Position), Points(actual).Select(point => point.Position), $"round {round}: points");
        }

        Assert.IsGreaterThan(50, met);
        Assert.IsGreaterThan(5, near);
        Assert.IsGreaterThan(50, missed);
    }

    private static WorldPrimitive Any(Random random, string kind) => kind switch
    {
        "box" => Box(Vector3.Zero, TestHulls.Turn(random), new Vector3(1, 0.6f, 1.4f)),
        "hull" => Hull(TestHulls.Cloud(random, 14, new Vector3(1, 1.3f, 0.8f), onSurface: true)),
        "capsule" => Capsule(Vector3.Zero, TestHulls.Direction(random), 0.8f, 0.5f),
        _ => Sphere(0, 0, 0, 1),
    };

    /// <summary>A convex hull with the corners of a placed box.</summary>
    private static WorldPrimitive HullOf(WorldPrimitive box) => Hull([.. TestHulls.BoxCorners(box.HalfExtents).Select(corner => box.Centre + box.FromLocal(corner))]);

    private static ManifoldPoint[] Points(Manifold manifold)
    {
        var points = new ManifoldPoint[manifold.Count];
        for (int index = 0; index < points.Length; index++) points[index] = manifold.Points[index];
        return points;
    }

    private static Manifold Found(in WorldPrimitive a, in WorldPrimitive b, float reach)
    {
        Assert.IsTrue(Manifold.Find(a, b, reach, out Manifold manifold), "nothing was found");
        return manifold;
    }

    /// <summary>Asserts that a manifold has the points given, in any order, each with <paramref name="gap"/>.</summary>
    private static void AssertPoints(Manifold manifold, float gap, params Vector3[] expected)
    {
        Assert.AreEqual(expected.Length, manifold.Count, "number of points");
        foreach (Vector3 point in expected)
        {
            float nearest = float.PositiveInfinity;
            for (int index = 0; index < manifold.Count; index++) nearest = MathF.Min(nearest, Vector3.Distance(point, manifold.Points[index].Position));
            Assert.IsLessThan(2e-3f, nearest, $"no point at {point}");
        }

        for (int index = 0; index < manifold.Count; index++) Assert.AreEqual(gap, manifold.Points[index].Gap, 1e-3f, $"the gap of point {index}");
    }
}
