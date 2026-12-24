using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

public partial class PrimitiveMathTest
{
    /// <summary>The corner tetrahedron of a cube of 2 m: its slanted face lies square to (1, 1, 1), 2 / √3 from the origin.</summary>
    private static readonly Vector3[] CornerPoints = [Vector3.Zero, new(2, 0, 0), new(0, 2, 0), new(0, 0, 2)];

    private static readonly Vector3 Slant = Vector3.Normalize(Vector3.One);

    /// <summary>A wedge whose sharp edge runs along Z at the origin, opening toward +X, 2 m long and 2 m high at its back.</summary>
    private static readonly Vector3[] WedgePoints = [new(0, 0, -3), new(0, 0, 3), new(2, 1, -3), new(2, 1, 3), new(2, -1, -3), new(2, -1, 3)];

    [TestClass]
    public class SphereHull
    {
        private readonly WorldPrimitive _corner = Hull(CornerPoints);

        [TestMethod]
        public void Measure_SphereOffTheSlantedFace_GivesGapToTheFace()
        {
            Vector3 centre = Slant * (2 / Root3 + 3);
            Separation separation = AssertMeasures(_corner, Sphere(centre.X, centre.Y, centre.Z, 0.5f), 2.5f, Slant);

            AreNear(Slant * (2 / Root3), separation.PointA, 1e-5f, "point A");
        }

        [TestMethod]
        public void Measure_SphereOffACorner_GivesGapToTheCorner() => AssertMeasures(_corner, Sphere(5, -4, 0, 0.5f), 4.5f, Vector3.Normalize(new Vector3(3, -4, 0)));

        [TestMethod]
        public void Measure_SphereOffAnEdge_GivesGapToTheEdge() => AssertMeasures(_corner, Sphere(1, -3, -4, 0.5f), 4.5f, new Vector3(0, -0.6f, -0.8f));

        [TestMethod]
        public void Measure_Touching_GivesZero() => AssertMeasures(_corner, Sphere(0.4f, -0.5f, 0.4f, 0.5f), 0, -Vector3.UnitY);

        [TestMethod]
        public void Measure_CentreInsideNearAFace_GivesDepthOutThroughThatFace() => AssertMeasures(_corner, Sphere(0.4f, 0.1f, 0.4f, 0.5f), -0.6f, -Vector3.UnitY);

        [TestMethod]
        public void Measure_SphereFirstWithCentreInside_PointsTheNormalIntoTheHull() => AssertMeasures(Sphere(0.4f, 0.1f, 0.4f, 0.5f), _corner, -0.6f, Vector3.UnitY);

        [TestMethod]
        public void Measure_PointRestingOnAFace_GivesTheFacesOwnNormal()
        {
            // A particle at rest on a face is off it by rounding only, and a normal across that hair would point anywhere.
            foreach (float off in new[] { 0f, 1e-7f, -1e-7f, 1e-6f, 1e-5f })
                AreNear(-Vector3.UnitY, PrimitiveMath.Measure(_corner, Sphere(0.4f, -off, 0.4f, 1e-9f)).Normal, 1e-5f, $"{off} off the face");
        }

        [TestMethod]
        public void Sweep_TowardAFace_HitsTheFace() => AssertSweepHits(_corner, Sphere(0.3f, -5, 0.3f, 0.5f), new Vector3(0, 10, 0), 0.45f, -Vector3.UnitY);

        [TestMethod]
        public void Sweep_TowardACorner_HitsTheCorner() => AssertSweepHits(_corner, Sphere(7, 0, 0, 0.5f), new Vector3(-10, 0, 0), 0.45f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_GrazingTheSharpEdge_HitsWhereThePathFirstComesWithinReach() =>
            AssertSweepHits(Hull(WedgePoints), Sphere(0, -10, 0, 0.5f).Moved(new Vector3(-0.4f, 0, 0)), new Vector3(0, 20, 0), 0.485f, new Vector3(-0.8f, -0.6f, 0), 0.01f, 0.02f);

        [TestMethod]
        public void Sweep_PassingJustOutOfReachOfTheSharpEdge_Misses() => AssertSweepMisses(Hull(WedgePoints), Sphere(-0.6f, -10, 0, 0.5f), new Vector3(0, 20, 0));

        [TestMethod]
        public void Sweep_SeparatedMovingApart_Misses() => AssertSweepMisses(_corner, Sphere(5, 0, 0, 0.5f), new Vector3(10, 0, 0));

        [TestMethod]
        public void Sweep_TouchingMovingApart_Misses() => AssertSweepMisses(_corner, Sphere(0.4f, -0.5f, 0.4f, 0.5f), new Vector3(0, -10, 0));

        [TestMethod]
        public void Sweep_OverlappingMovingApart_HitsAtTheStartWithTheDepth() =>
            AssertSweepOverlaps(_corner, Sphere(0.4f, -0.3f, 0.4f, 0.5f), new Vector3(0, -10, 0), 0.2f, -Vector3.UnitY);
    }

    [TestClass]
    public class CapsuleHull
    {
        private readonly WorldPrimitive _wedge = Hull(WedgePoints);

        [TestMethod]
        public void Measure_CapsuleBesideTheSharpEdge_GivesGapToTheEdge() => AssertMeasures(_wedge, Capsule(new Vector3(-3, 0, 1), Vector3.UnitZ, 2, 0.5f), 2.5f, -Vector3.UnitX);

        [TestMethod]
        public void Measure_CapsuleAcrossTheSharpEdge_GivesGapWhereTheyCross() => AssertMeasures(_wedge, Capsule(new Vector3(-3, 0.5f, 1), Vector3.UnitY, 2, 0.5f), 2.5f, -Vector3.UnitX);

        [TestMethod]
        public void Measure_CapsuleLyingOverTheBack_GivesGapToTheFace() => AssertMeasures(_wedge, Capsule(new Vector3(4, 0, 0), Vector3.UnitZ, 2, 0.5f), 1.5f, Vector3.UnitX);

        [TestMethod]
        public void Measure_CapsuleFirst_FlipsTheNormal() => AssertMeasures(Capsule(new Vector3(4, 0, 0), Vector3.UnitZ, 2, 0.5f), _wedge, 1.5f, -Vector3.UnitX);

        [TestMethod]
        public void Measure_RadiusInsideAFace_GivesMinusTheDepth() => AssertMeasures(_wedge, Capsule(new Vector3(2.3f, 0, 0), Vector3.UnitZ, 2, 0.5f), -0.2f, Vector3.UnitX);

        [TestMethod]
        public void Measure_SegmentEndInsideAFace_GivesTheDepthToPushTheEndOut() =>
            AssertMeasures(_wedge, Capsule(new Vector3(3.8f, 0, 0), Vector3.UnitX, 2, 0.5f), -0.7f, Vector3.UnitX);

        [TestMethod]
        public void Measure_SegmentThroughAcrossTheSharpEdge_GivesTheDepthSquareToBoth() =>
            // The segment stands 0.1 m behind the edge and crosses it: pushing it out past the edge is the shortest way.
            AssertMeasures(_wedge, Capsule(new Vector3(0.1f, 0, 0), Vector3.UnitY, 4, 0.5f), -0.6f, -Vector3.UnitX);

        [TestMethod]
        public void Sweep_LyingFallingOntoAFace_HitsTheFaceInTheMiddleOfThePartOverIt()
        {
            SweepHit hit = AssertSweepHits(_wedge, Capsule(new Vector3(7, 0, 2), Vector3.UnitZ, 2, 0.5f), new Vector3(-10, 0, 0), 0.45f, Vector3.UnitX);

            AreNear(new Vector3(2, 0, 1.5f), hit.Point, 0.01f, "contact point");
        }

        [TestMethod]
        public void Sweep_EndFirst_HitsWithTheEnd() => AssertSweepHits(_wedge, Capsule(new Vector3(9, 0, 0), Vector3.UnitX, 2, 0.5f), new Vector3(-10, 0, 0), 0.45f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_PassingJustOutOfReach_Misses() => AssertSweepMisses(_wedge, Capsule(new Vector3(-0.6f, -10, 0), Vector3.UnitZ, 2, 0.5f), new Vector3(0, 20, 0));

        [TestMethod]
        public void Sweep_OverlappingMovingApart_HitsAtTheStartWithTheDepth() =>
            AssertSweepOverlaps(_wedge, Capsule(new Vector3(2.3f, 0, 0), Vector3.UnitZ, 2, 0.5f), new Vector3(10, 0, 0), 0.2f, Vector3.UnitX);
    }

    [TestClass]
    public class HullHull
    {
        private readonly WorldPrimitive _cube = Hull(TestHulls.BoxCorners(Vector3.One)), _wedge = Hull(WedgePoints);

        [TestMethod]
        public void Measure_FaceOffAFace_GivesTheGap() => AssertMeasures(_cube, _wedge.Moved(new Vector3(-6, 0, 0)), 3, -Vector3.UnitX);

        [TestMethod]
        public void Measure_SharpEdgeOffAFace_GivesTheGap() => AssertMeasures(_cube, _wedge.Moved(new Vector3(3, 0, 0)), 2, Vector3.UnitX);

        [TestMethod]
        public void Measure_CornerOffACorner_GivesTheGapBetweenThem() => AssertMeasures(_cube, Hull(TestHulls.BoxCorners(Vector3.One)).Moved(new Vector3(4)), 2 * Root3, Slant);

        [TestMethod]
        public void Measure_AcrossEachOther_GivesTheGapBetweenTheEdges() =>
            AssertMeasures(_wedge, Hull([.. WedgePoints.Select(point => new Vector3(-point.X, point.Z, point.Y))]).Moved(new Vector3(-1.5f, 0.3f, 0.2f)), 1.5f, -Vector3.UnitX);

        [TestMethod]
        public void Sweep_FaceToFace_HitsInTheMiddleOfThePatch()
        {
            SweepHit hit = AssertSweepHits(_cube, _wedge.Moved(new Vector3(-6, 0.5f, 2.5f)), new Vector3(6, 0, 0), 0.5f, -Vector3.UnitX);

            // The wedge's back covers y from −0.5 to 1.5 and z from −0.5 to 5.5, the cube's side −1 to 1 each way.
            AreNear(new Vector3(-1, 0.25f, 0.25f), hit.Point, 0.01f, "contact point");
        }

        [TestMethod]
        public void Sweep_SharpEdgeIntoAFace_HitsInTheMiddleOfThePartOverTheFace()
        {
            SweepHit hit = AssertSweepHits(_cube, _wedge.Moved(new Vector3(6, 0.25f, 3)), new Vector3(-10, 0, 0), 0.5f, Vector3.UnitX);

            AreNear(new Vector3(1, 0.25f, 0.5f), hit.Point, 0.01f, "contact point");
        }

        [TestMethod]
        public void Sweep_EdgeAcrossEdge_HitsWhereTheEdgesCross()
        {
            WorldPrimitive across = Hull([.. WedgePoints.Select(point => new Vector3(-point.X, point.Z, point.Y))]).Moved(new Vector3(-5, 0.3f, 0.2f));

            SweepHit hit = AssertSweepHits(_wedge, across, new Vector3(10, 0, 0), 0.5f, -Vector3.UnitX);

            AreNear(new Vector3(0, 0, 0.2f), hit.Point, 0.01f, "contact point");
        }

        [TestMethod]
        public void Sweep_CornerOntoAFace_HitsAtTheCorner()
        {
            // The tip points along −Y: a pyramid standing on its point.
            WorldPrimitive pyramid = Hull([Vector3.Zero, new(1, 2, 0), new(-1, 2, 1), new(-1, 2, -1)]);

            SweepHit hit = AssertSweepHits(_cube, pyramid.Moved(new Vector3(0.3f, 6, -0.4f)), new Vector3(0, -10, 0), 0.5f, Vector3.UnitY);

            AreNear(new Vector3(0.3f, 1, -0.4f), hit.Point, 0.01f, "contact point");
        }

        [TestMethod]
        public void Sweep_SeparatedMovingApart_Misses() => AssertSweepMisses(_cube, _wedge.Moved(new Vector3(3, 0, 0)), new Vector3(10, 0, 0));

        [TestMethod]
        public void Sweep_SeparatedAndStill_Misses() => AssertSweepMisses(_cube, _wedge.Moved(new Vector3(3, 0, 0)), Vector3.Zero);

        [TestMethod]
        public void Sweep_TouchingMovingAlongTheFace_Misses() => AssertSweepMisses(_cube, _wedge.Moved(new Vector3(-3, 0, 0)), new Vector3(0, 10, 0));

        [TestMethod]
        public void Sweep_TouchingClosing_HitsAtTheStart() => AssertSweepOverlaps(_cube, _wedge.Moved(new Vector3(-3, 0, 0)), new Vector3(10, 0, 0), 0, -Vector3.UnitX);

        [TestMethod]
        public void Sweep_OverlappingAndStill_HitsAtTheStartWithTheDepth() => AssertSweepOverlaps(_cube, _wedge.Moved(new Vector3(-2.8f, 0, 0)), Vector3.Zero, 0.2f, -Vector3.UnitX);

        [TestMethod]
        public void Sweep_PassingJustOutOfReach_Misses() => AssertSweepMisses(_cube, _wedge.Moved(new Vector3(1.05f, 20, 0)), new Vector3(0, -40, 0));

        [TestMethod]
        public void Sweep_HitAfterLatest_Misses() => AssertSweepMisses(_cube, _wedge.Moved(new Vector3(6, 0, 0)), new Vector3(-10, 0, 0), 0.45f);

        [TestMethod]
        public void Sweep_HundredKilometresATick_StillHits() =>
            AssertSweepHits(_cube, _wedge.Moved(new Vector3(50_000, 0, 0)), new Vector3(-100_000, 0, 0), 0.49999f, Vector3.UnitX, 1e-6f);

        [TestMethod]
        public void Sweep_BoxAgainstAHull_HitsAsABox() =>
            AssertSweepHits(Box(Vector3.Zero, Vector3.One), _wedge.Moved(new Vector3(6, 0, 0)), new Vector3(-10, 0, 0), 0.5f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_LongThinPlateFallingFlatOntoALargerOne_HitsInItsMiddle()
        {
            // A deck and a craft's flat belly: the contact must be under the craft's middle, or it would tip over.
            WorldPrimitive deck = Hull(TestHulls.BoxCorners(new Vector3(150, 0.2f, 40))), belly = Hull(TestHulls.BoxCorners(new Vector3(8, 0.1f, 5)));

            SweepHit hit = AssertSweepHits(deck, belly.Moved(new Vector3(97, 5.3f, -21)), new Vector3(0, -10, 0), 0.5f, Vector3.UnitY);

            AreNear(new Vector3(97, 0.2f, -21), hit.Point, 0.01f, "contact point");
        }
    }

    /// <summary>A hull with a box's corners is that box, whichever way it meets each kind of primitive.</summary>
    [TestClass]
    public class HullAsABox
    {
        [TestMethod]
        [DataRow("sphere")]
        [DataRow("capsule")]
        [DataRow("point")]
        public void Measure_AgainstARoundPrimitive_GivesWhatTheBoxGives(string kind)
        {
            var random = new Random(7);
            for (int round = 0; round < 2000; round++)
            {
                (WorldPrimitive box, WorldPrimitive hull) = Pair(random);
                Vector3 at = TestHulls.Direction(random) * (5 * (float)random.NextDouble());
                WorldPrimitive other = kind switch
                {
                    "sphere" => WorldPrimitive.Ball(at, 0.4f),
                    "point" => WorldPrimitive.Ball(at, 0),
                    _ => Capsule(at, TestHulls.Direction(random), 1.5f, 0.3f),
                };

                Separation expected = PrimitiveMath.Measure(box, other), actual = PrimitiveMath.Measure(hull, other);

                Assert.AreEqual(expected.Distance, actual.Distance, 1e-4f, $"round {round}: distance");
                Assert.AreEqual(PrimitiveMath.DistanceToPoint(at, box), PrimitiveMath.DistanceToPoint(at, hull), 1e-4f, $"round {round}: distance to a point");
            }
        }

        [TestMethod]
        public void Sweep_AgainstAnotherBox_HitsWhenTheBoxDoes()
        {
            var random = new Random(8);
            int hits = 0, overlaps = 0;
            for (int round = 0; round < 1200; round++)
            {
                (WorldPrimitive box, WorldPrimitive hull) = Pair(random);
                (WorldPrimitive otherBox, WorldPrimitive otherHull) = Pair(random);
                Vector3 from = TestHulls.Direction(random) * (round % 4 == 0 ? 2 : 8), motion = (TestHulls.Direction(random) - Vector3.Normalize(from)) * 10;
                var between = new Lazy<TruePair>(() => new TruePair(box, otherBox.Moved(from)));

                bool expected = PrimitiveMath.Sweep(box, otherBox.Moved(from), motion, 1, out SweepHit hit);
                foreach (WorldPrimitive other in new[] { otherHull, otherBox })
                {
                    string what = $"round {round} against a {other.Kind}";
                    bool actual = PrimitiveMath.Sweep(hull, other.Moved(from), motion, 1, out SweepHit found);

                    // The boxes' test is exact, and the hulls' reports the moment they come within a centimetre, so a pass closer than that may differ.
                    if (expected != actual)
                    {
                        Assert.IsTrue(actual && between.Value.Distance(motion * found.Time) < 0.0101, what);
                        continue;
                    }

                    if (!expected) continue;
                    if (hit.Time == 0)
                    {
                        overlaps++;
                        Assert.AreEqual(0f, found.Time, what);
                        Assert.AreEqual(hit.Depth, found.Depth, 1e-3f, $"{what}: depth");
                        continue;
                    }

                    hits++;
                    Assert.IsLessThanOrEqualTo(hit.Time + 1e-5f, found.Time, $"{what}: no later than the box");
                    double gap = between.Value.Distance(motion * found.Time);
                    Assert.IsTrue(gap is >= -1e-4 and <= 0.0101, $"{what}: the gap at the reported time is {gap}");
                }
            }

            Assert.IsGreaterThan(300, hits);
            Assert.IsGreaterThan(150, overlaps);
        }

        private static (WorldPrimitive Box, WorldPrimitive Hull) Pair(Random random)
        {
            var half = new Vector3(0.2f + 2 * (float)random.NextDouble(), 0.2f + 2 * (float)random.NextDouble(), 0.2f + 2 * (float)random.NextDouble());
            Quaternion turn = TestHulls.Turn(random);
            return (Box(Vector3.Zero, turn, half), Hull(TestHulls.BoxCorners(Vector3.Zero, turn, half)));
        }
    }

    /// <summary>Random hulls in random places, against distances found by brute force in doubles.</summary>
    [TestClass]
    public class RandomHulls
    {
        [TestMethod]
        [DataRow("point")]
        [DataRow("sphere")]
        [DataRow("capsule")]
        [DataRow("box")]
        [DataRow("hull")]
        public void Measure_RandomPlacement_GivesTheTrueDistanceOrDepth(string kind)
        {
            var random = new Random(9);
            int apart = 0, overlapping = 0;
            for (int round = 0; round < 400; round++)
            {
                float size = MathF.Pow(10, 3 * (float)random.NextDouble() - 1);
                (WorldPrimitive hull, WorldPrimitive other) = Pair(random, kind, size);
                var between = new TruePair(hull, other);
                double expected = between.Distance(Vector3.Zero);
                (WorldPrimitive a, WorldPrimitive b) = round % 2 == 0 ? (hull, other) : (other, hull);
                string what = $"round {round}, size {size}";

                Separation separation = PrimitiveMath.Measure(a, b);

                // Two solids about to touch are measured along the axis that separates them best, which between two corners is a little less than their distance.
                // Overlapping ones are parted along a face's normal unless an edge's direction is clearly shorter, by a twentieth, so the depth may be that much more.
                double allowed = 2e-5 * size + 2e-4, below = other.Hull is null ? allowed : expected > 0 ? PrimitiveMath.Tolerance(a, b) : -expected / 19 + 2 * allowed;
                Assert.IsTrue(separation.Distance <= expected + allowed && separation.Distance >= expected - below, $"{what}: {separation.Distance}, not {expected}");
                Assert.AreEqual(1f, separation.Normal.Length(), 1e-4f, what);

                // Moving them together by the gap, or apart by the depth, along the normal leaves them touching, and never overlapping.
                Vector3 toTouch = separation.Normal * -separation.Distance;
                double left = between.Distance(round % 2 == 0 ? toTouch : -toTouch);
                Assert.IsTrue(left >= -allowed && left <= Math.Max(allowed, below), $"{what}: {left} apart after closing the gap");
                if (expected > 0) apart++;
                else overlapping++;
            }

            Assert.IsGreaterThan(60, apart);
            Assert.IsGreaterThan(60, overlapping);
        }

        [TestMethod]
        [DataRow("point")]
        [DataRow("sphere")]
        [DataRow("capsule")]
        [DataRow("box")]
        [DataRow("hull")]
        public void Sweep_RandomPath_HitsWhereTheyFirstTouch(string kind)
        {
            var random = new Random(10);
            int hits = 0, misses = 0;
            for (int round = 0; round < 300; round++)
            {
                float size = MathF.Pow(10, 3 * (float)random.NextDouble() - 1);
                (WorldPrimitive hull, WorldPrimitive other) = Pair(random, kind, size);
                Vector3 from = TestHulls.Direction(random) * size * 4, motion = (TestHulls.Direction(random) * (round % 3 == 0 ? 0.5f : 0.1f) - Vector3.Normalize(from)) * size * 6;
                other = other.Moved(from);
                var between = new TruePair(hull, other);
                if (between.Distance(Vector3.Zero) <= 0) continue;
                string what = $"round {round}, size {size}";
                double tolerance = PrimitiveMath.Tolerance(hull, other), allowed = 2e-5 * size + 1e-5;

                bool hit = PrimitiveMath.Sweep(hull, other, motion, 1, out SweepHit found);

                if (hit)
                {
                    hits++;
                    double gap = between.Distance(motion * found.Time);
                    Assert.IsTrue(gap >= -allowed && gap <= 1.5 * tolerance + allowed, $"{what}: the gap at the reported time is {gap}, the tolerance {tolerance}");
                    Assert.IsTrue(double.IsFinite(found.Point.Length()) && found.Point.Length() <= hull.Centre.Length() + hull.BoundRadius * 1.1f, $"{what}: the contact point is on the hull");
                    continue;
                }

                // The distance between convex solids is convex along a line, so its least value can be closed in on.
                misses++;
                (double low, double high) = (0, 1);
                for (int step = 0; step < 40; step++)
                {
                    double left = low + (high - low) / 3, right = high - (high - low) / 3;
                    if (between.Distance(motion * (float)left) <= between.Distance(motion * (float)right)) high = right;
                    else low = left;
                }

                Assert.IsGreaterThan(-allowed, between.Distance(motion * (float)low), $"{what}: missed, though they touch at {low}");
            }

            Assert.IsGreaterThan(50, hits);
            Assert.IsGreaterThan(20, misses);
        }

        [TestMethod]
        public void Sweep_SolidsWithLongSliversOfFaces_EndsWhereTheyFirstTouch()
        {
            // A face 180 m long and a metre wide has a normal that is off by rounding, so two of its edges can seem to hold a separating axis where they do not.
            // Taking such an axis hides the true one, and the sweep goes on until the solids are metres inside each other.
            WorldPrimitive a = AtOrigin([new(-12.5f, 82.7f, 11.3f), new(-11.3f, -100f, 12.5f), new(-11.3f, 82.7f, 11.3f), new(-11.3f, 82.7f, 12.5f)],
                new Quaternion(-0.23590483f, 0.46771917f, -0.43131095f, -0.73454654f));
            Vector3[] corners = [new(69.2f, 189.7f, -3.62f), new(100.5f, 190.828f, 6.331f), new(100.525f, 190.828f, 6.324f), new(106.78f, 193.006f, 9.906f), new(109f, 189.7f, -3.82f)];
            WorldPrimitive b = AtOrigin(corners, new Quaternion(-0.7250759f, -0.5634529f, -0.25422472f, 0.30357134f)).Moved(new Vector3(39.9f, -28.6f, 41.1f));
            var motion = new Vector3(-82.8f, 70.5f, -97.4f);

            Assert.IsTrue(PrimitiveMath.Sweep(a, b, motion, 1, out SweepHit hit));

            Assert.IsGreaterThan(0f, hit.Time);
            Assert.AreEqual(0f, PrimitiveMath.Measure(a, b.Moved(motion * hit.Time)).Distance, PrimitiveMath.Tolerance(a, b), "the gap at the reported time");
        }

        [TestMethod]
        public void Sweep_SolidsTurnedAlikeWithCornersInOneLine_FindsAFiniteDistance()
        {
            // The differences between the corners of two solids whose edges run the same way often lie in one line, and a triangle of three such points has no plane.
            var turn = new Quaternion(0.24475624f, 0.1314027f, -0.71261436f, 0.64421153f);
            WorldPrimitive a = AtOrigin([new(-97.4f, -50.55f, 2.79f), new(-95f, -52.55f, -2.79f), new(-95f, -52.55f, 2.79f), new(-95f, -50.55f, 2.79f)], turn);
            Vector3[] corners = [new(40f, 27.93f, -19.5f), new(40f, 27.93f, -0.5f), new(40f, 28.73f, -19.5f), new(40f, 28.73f, -0.5f), new(41.6f, 28.73f, -0.5f)];
            WorldPrimitive b = AtOrigin(corners, turn).Moved(new Vector3(3.9909482f, -11.493061f, 6.4101486f));
            var motion = new Vector3(-8.100372f, 12.130173f, -7.802291f);

            bool isHit = PrimitiveMath.Sweep(a, b, motion, 1, out SweepHit hit);

            float end = isHit ? hit.Time : 1;
            for (int step = 0; step <= 50; step++)
                Assert.IsGreaterThan(-1e-3f, PrimitiveMath.Measure(a, b.Moved(motion * (end * step / 50))).Distance, $"they stay apart up to {end}, step {step}");
        }

        /// <summary>A hull with the middle of its bounds at the origin.</summary>
        private static WorldPrimitive AtOrigin(Vector3[] points, Quaternion turn)
        {
            WorldPrimitive placed = Place(Primitive.Hull(points), Vector3.Zero, turn);
            return placed.Moved(-placed.Centre);
        }

        /// <summary>A hull of up to nine points and another primitive, each about <paramref name="size"/> across and near the other, half of the time overlapping.</summary>
        private static (WorldPrimitive Hull, WorldPrimitive Other) Pair(Random random, string kind, float size)
        {
            WorldPrimitive hull = Cloud(random, size);
            Vector3 at = TestHulls.Direction(random) * size * (2.5f * (float)random.NextDouble());
            WorldPrimitive other = kind switch
            {
                "point" => WorldPrimitive.Ball(at * 0.6f, 0),
                "sphere" => WorldPrimitive.Ball(at, size * 0.4f),
                "capsule" => Capsule(at, TestHulls.Direction(random), size * 0.9f, size * 0.2f),
                "box" => Box(at, TestHulls.Turn(random), new Vector3(size, size * 0.6f, size * 0.3f)),
                _ => Cloud(random, size).Moved(at),
            };
            return (hull, other);
        }

        private static WorldPrimitive Cloud(Random random, float size) =>
            Place(Primitive.Hull(TestHulls.Cloud(random, random.Next(5, 10), new Vector3(size, size * 0.8f, size * 0.5f), onSurface: true)), Vector3.Zero, TestHulls.Turn(random));
    }

    [TestClass]
    public class HullContactPoint
    {
        [TestMethod]
        public void ContactPoint_FacesOfManyCorners_IsTheMiddleOfThePatchTheyShare()
        {
            WorldPrimitive drum = Hull(TestHulls.Prism(32, 5, 1)), small = Hull(TestHulls.Prism(24, 1, 1));

            AreNear(new Vector3(3, 1, 0.5f), PrimitiveMath.ContactPoint(drum, small.Moved(new Vector3(3, 2, 0.5f)), Vector3.UnitY), 1e-3f, "a drum on a larger one");
            AreNear(new Vector3(3, 1, 0.5f), PrimitiveMath.ContactPoint(small.Moved(new Vector3(3, 2, 0.5f)), drum, -Vector3.UnitY), 1e-3f, "the other way round");
            AreNear(new Vector3(0, 1, 0), PrimitiveMath.ContactPoint(drum, drum.Moved(new Vector3(0, 2, 0)), Vector3.UnitY), 1e-3f, "on its equal");
        }

        [TestMethod]
        [DataRow(0.01f)]
        [DataRow(0.05f)]
        [DataRow(0.09f)]
        [DataRow(0.11f)]
        [DataRow(0.2f)]
        public void Sweep_BodyOntoADeckOfNearlyLevelFaces_HitsUnderTheBody(float crown)
        {
            WorldPrimitive deck = Hull(TestHulls.CrownedDeck(crown));
            var half = new Vector3(2, 1, 3);
            foreach (WorldPrimitive craft in new[] { Hull(TestHulls.BoxCorners(half)), Box(Vector3.Zero, half) })
            foreach (float x in new[] { -97f, -60f, -1f, 0f, 1f, 60f, 97f })
            {
                string what = $"a {craft.Kind} at {x}";
                WorldPrimitive above = craft.Moved(new Vector3(x, 4, 10));

                Assert.IsTrue(PrimitiveMath.Sweep(deck, above, new Vector3(0, -5, 0), 1, out SweepHit falling), what);
                Assert.IsTrue(PrimitiveMath.Sweep(above, deck, new Vector3(0, 5, 0), 1, out SweepHit rising), what);

                foreach (Vector3 point in new[] { falling.Point, rising.Point - new Vector3(0, 5 * rising.Time, 0) })
                {
                    Assert.IsLessThanOrEqualTo(half.X + 0.01f, MathF.Abs(point.X - x), $"{what}: {point}");
                    Assert.IsLessThanOrEqualTo(half.Z + 0.01f, MathF.Abs(point.Z - 10), $"{what}: {point}");
                    Assert.AreEqual(crown * (1 - MathF.Abs(x) / 100), point.Y, 0.12f, $"{what}: {point}");
                }
            }
        }

        [TestMethod]
        public void ContactPoint_DomeOfNearlyLevelFacesOnAFloor_IsTheMiddleOfThePatchTheyShare()
        {
            // Twelve faces meet in the middle of the dome's underside, half a millimetre lower than its rim, so that corner lies inside the patch and not around it.
            WorldPrimitive floor = Box(new Vector3(2, -1, 0), new Vector3(2, 1, 50));
            Vector3[] dome = [new(0, -5e-4f, 0), .. TestHulls.Prism(12, 3, 1).Select(point => point + Vector3.UnitY)];
            WorldPrimitive placed = Hull(dome);
            Assert.AreEqual(12, Enumerable.Range(0, placed.Hull!.FaceCount).Count(face => placed.Hull.Face(face).Normal.Y < -0.99f), "its underside is not one face");

            // Half of a regular twelve-sided patch, cut along the floor's edge through two of its corners.
            float middle = 0, area = 0;
            for (int side = 0; side < 6; side++)
            {
                (float x0, float x1) = (3 * MathF.Sin(MathF.PI * side / 6), 3 * MathF.Sin(MathF.PI * (side + 1) / 6));
                (float z0, float z1) = (3 * MathF.Cos(MathF.PI * side / 6), 3 * MathF.Cos(MathF.PI * (side + 1) / 6));
                float part = (z0 * x1 - z1 * x0) / 2;
                (middle, area) = (middle + part * (x0 + x1) / 3, area + part);
            }

            AreNear(new Vector3(middle / area, 0, 0), PrimitiveMath.ContactPoint(floor, placed, Vector3.UnitY), 2e-3f, "the half of the dome over the floor");
        }

        [TestMethod]
        public void ContactPoint_DrumOnItsSide_IsTheMiddleOfItsLowestEdgeOrFace()
        {
            WorldPrimitive floor = Box(new Vector3(0, -1, 0), new Vector3(50, 1, 50));
            Vector3[] lying = [.. TestHulls.Prism(32, 5, 2).Select(point => new Vector3(point.Y, point.X, point.Z))];

            AreNear(new Vector3(7, 0, 3), PrimitiveMath.ContactPoint(floor, Hull(lying).Moved(new Vector3(7, 5, 3)), Vector3.UnitY), 1e-3f, "on an edge");
        }
    }
}

/// <summary>The true signed distance between a hull or box and another primitive, wherever that one has moved to since.</summary>
file sealed class TruePair(WorldPrimitive hull, WorldPrimitive other)
{
    private readonly ReferenceHull _between = ReferenceHull.Between(TestHulls.CornersOf(hull), other.Kind switch
    {
        PrimitiveKind.Sphere => TestHulls.InDoubles([other.Centre]),
        PrimitiveKind.Capsule => TestHulls.InDoubles([other.Centre - other.HalfSegment, other.Centre + other.HalfSegment]),
        _ => TestHulls.CornersOf(other),
    });

    private readonly double _radius = other.Radius;

    public double Distance(Vector3 moved) => _between.Distance(DoubleGeometry.Of(-moved)) - _radius;
}
