using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

public partial class PrimitiveMathTest
{
    private static readonly float Root2 = MathF.Sqrt(2), Root3 = MathF.Sqrt(3);

    [TestClass]
    public class SphereBox
    {
        private readonly WorldPrimitive _box = Box(Vector3.Zero, new Vector3(1, 2, 3));
        private readonly WorldPrimitive _cube = Box(Vector3.Zero, Vector3.One);

        [TestMethod]
        public void Measure_SphereOffAFace_GivesGapToTheFace()
        {
            Separation separation = AssertMeasures(_box, Sphere(3, 0, 0, 0.5f), 1.5f, Vector3.UnitX);

            AreNear(new Vector3(1, 0, 0), separation.PointA, 1e-5f, "point A");
            AreNear(new Vector3(2.5f, 0, 0), separation.PointB, 1e-5f, "point B");
        }

        [TestMethod]
        public void Measure_SphereOffACorner_GivesGapToTheCorner() => AssertMeasures(_box, Sphere(2, 3, 4, 0.5f), Root3 - 0.5f, Vector3.Normalize(Vector3.One));

        [TestMethod]
        public void Measure_SphereOffAnEdge_GivesGapToTheEdge() => AssertMeasures(_box, Sphere(2, 3, 0, 0.5f), Root2 - 0.5f, Vector3.Normalize(new Vector3(1, 1, 0)));

        [TestMethod]
        public void Measure_Touching_GivesZero() => AssertMeasures(_box, Sphere(0, 2.5f, 0, 0.5f), 0, Vector3.UnitY);

        [TestMethod]
        public void Measure_CentreInsideNearAFace_GivesDepthOutThroughThatFace() => AssertMeasures(_box, Sphere(0.8f, 0, 0, 0.5f), -0.7f, Vector3.UnitX);

        [TestMethod]
        public void Measure_SphereFirstWithCentreInside_PointsTheNormalIntoTheBox() => AssertMeasures(Sphere(0.8f, 0, 0, 0.5f), _box, -0.7f, -Vector3.UnitX);

        [TestMethod]
        public void Measure_TurnedBox_GivesGapToItsCorner() =>
            AssertMeasures(Box(Vector3.Zero, About(Vector3.UnitZ, 45), Vector3.One), Sphere(3, 0, 0, 0.5f), 3 - Root2 - 0.5f, Vector3.UnitX);

        [TestMethod]
        public void Measure_TinyGapOutsideBox_GivesFiniteUnitNormal()
        {
            Separation separation = PrimitiveMath.Measure(Box(Vector3.Zero, new Vector3(1e-23f)), Sphere(2e-23f, 0, 0, 1e-24f));

            Assert.AreEqual(9e-24f, separation.Distance, 1e-25f);
            AreNear(Vector3.UnitX, separation.Normal, 1e-5f, "finite unit normal");
        }

        [TestMethod]
        public void Sweep_TowardAFace_HitsTheFace() => AssertSweepHits(_box, Sphere(5, 0, 0, 0.5f), new Vector3(-10, 0, 0), 0.35f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_TowardATurnedBoxsCorner_HitsTheCorner() =>
            AssertSweepHits(Box(Vector3.Zero, About(Vector3.UnitZ, 45), Vector3.One), Sphere(5, 0, 0, 0.5f), new Vector3(-10, 0, 0), (5 - Root2 - 0.5f) / 10, Vector3.UnitX);

        [TestMethod]
        public void Sweep_GrazingAnEdge_HitsWhereThePathFirstComesWithinReach() =>
            AssertSweepHits(_cube, Sphere(-10, 1.4f, 0, 0.5f), new Vector3(20, 0, 0), 0.435f, new Vector3(-0.6f, 0.8f, 0), 0.01f, 0.02f);

        [TestMethod]
        public void Sweep_PassingJustOutOfReachOfAnEdge_Misses() => AssertSweepMisses(_cube, Sphere(-10, 1.6f, 0, 0.5f), new Vector3(20, 0, 0));

        [TestMethod]
        public void Sweep_SeparatedMovingApart_Misses() => AssertSweepMisses(_box, Sphere(5, 0, 0, 0.5f), new Vector3(10, 0, 0));

        [TestMethod]
        public void Sweep_OverlappingMovingApart_HitsAtTheStartWithTheDepth() => AssertSweepOverlaps(_box, Sphere(1.3f, 0, 0, 0.5f), new Vector3(10, 0, 0), 0.2f, Vector3.UnitX);
    }

    [TestClass]
    public class CapsuleBox
    {
        private readonly WorldPrimitive _cube = Box(Vector3.Zero, Vector3.One);

        [TestMethod]
        public void Measure_CapsuleBesideAFace_GivesGapToTheFace() => AssertMeasures(_cube, Capsule(new Vector3(3, 0, 0), Vector3.UnitY, 2, 0.5f), 1.5f, Vector3.UnitX);

        [TestMethod]
        public void Measure_CapsuleLyingOverAFace_GivesGapToTheFace() => AssertMeasures(_cube, Capsule(new Vector3(0, 3, 0), Vector3.UnitX, 2, 0.5f), 1.5f, Vector3.UnitY);

        [TestMethod]
        public void Measure_CapsuleBesideAnEdge_GivesGapToTheEdge() =>
            AssertMeasures(_cube, Capsule(new Vector3(2, 2, 0), Vector3.UnitZ, 2, 0.5f), Root2 - 0.5f, Vector3.Normalize(new Vector3(1, 1, 0)));

        [TestMethod]
        public void Measure_CapsuleEndOffAFace_GivesGapToTheEnd() => AssertMeasures(_cube, Capsule(new Vector3(4, 0, 0), Vector3.UnitX, 2, 0.5f), 0.5f, Vector3.UnitX);

        [TestMethod]
        public void Measure_CapsuleFirst_FlipsTheNormal() => AssertMeasures(Capsule(new Vector3(3, 0, 0), Vector3.UnitY, 2, 0.5f), _cube, 1.5f, -Vector3.UnitX);

        [TestMethod]
        public void Measure_Touching_GivesZero() => AssertMeasures(_cube, Capsule(new Vector3(1.5f, 0, 0), Vector3.UnitY, 2, 0.5f), 0, Vector3.UnitX);

        [TestMethod]
        public void Measure_RadiusInsideAFace_GivesMinusTheDepth() => AssertMeasures(_cube, Capsule(new Vector3(1.3f, 0, 0), Vector3.UnitY, 2, 0.5f), -0.2f, Vector3.UnitX);

        [TestMethod]
        public void Measure_SegmentEndInsideAFace_GivesTheDepthToPushTheEndOut() =>
            AssertMeasures(_cube, Capsule(new Vector3(2.8f, 0, 0), Vector3.UnitX, 2, 0.5f), -0.7f, Vector3.UnitX);

        [TestMethod]
        public void Measure_SegmentThroughTheCentreAlongAnAxis_GivesTheDepthSquareToTheSegment()
        {
            Separation separation = PrimitiveMath.Measure(_cube, Capsule(Vector3.Zero, Vector3.UnitX, 5, 0.5f));

            Assert.AreEqual(-1.5f, separation.Distance, 1e-5f);
            Assert.AreEqual(0f, separation.Normal.X, 1e-5f);
            Assert.AreEqual(1f, separation.Normal.Length(), 1e-5f);
        }

        [TestMethod]
        public void Measure_SegmentThroughOffCentre_GivesTheDepthOutTheNearerSide() =>
            AssertMeasures(_cube, Capsule(new Vector3(0, 0.6f, 0), Vector3.UnitX, 5, 0.5f), -0.9f, Vector3.UnitY);

        [TestMethod]
        public void Measure_SegmentThroughDiagonally_GivesTheDepthAlongTheSmallestSeparatingAxis()
        {
            // The segment runs along (1, 1, 0) through (0, 0, 0.7): pushing it along Z by 0.3 + 0.5 frees it, less than any other direction.
            AssertMeasures(_cube, Capsule(new Vector3(0, 0, 0.7f), Vector3.Normalize(new Vector3(1, 1, 0)), 4, 0.5f), -0.8f, Vector3.UnitZ);
        }

        [TestMethod]
        public void Sweep_UprightTowardAFace_HitsTheFace() => AssertSweepHits(_cube, Capsule(new Vector3(5, 0, 0), Vector3.UnitY, 2, 0.5f), new Vector3(-10, 0, 0), 0.35f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_LyingFallingOntoAFace_HitsTheFace() => AssertSweepHits(_cube, Capsule(new Vector3(0, 5, 0), Vector3.UnitX, 2, 0.5f), new Vector3(0, -10, 0), 0.35f, Vector3.UnitY);

        [TestMethod]
        public void Sweep_EndFirst_HitsWithTheEnd() => AssertSweepHits(_cube, Capsule(new Vector3(10, 0, 0), Vector3.UnitX, 2, 0.5f), new Vector3(-10, 0, 0), 0.65f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_TiltedFallingOntoAFace_HitsWithItsLowerEnd() =>
            AssertSweepHits(_cube, Capsule(new Vector3(0, 5, 0), Vector3.Normalize(new Vector3(1, 1, 0)), 1, 0.5f), new Vector3(0, -10, 0), (5 - 1.5f - 1 / Root2) / 10, Vector3.UnitY);

        [TestMethod]
        public void Sweep_GrazingAnEdge_HitsWhereThePathFirstComesWithinReach() =>
            AssertSweepHits(_cube, Capsule(new Vector3(-10, 1.4f, 0), Vector3.UnitZ, 2, 0.5f), new Vector3(20, 0, 0), 0.435f, new Vector3(-0.6f, 0.8f, 0), 0.01f, 0.02f);

        [TestMethod]
        public void Sweep_PassingJustOutOfReachOfAnEdge_Misses() => AssertSweepMisses(_cube, Capsule(new Vector3(-10, 1.6f, 0), Vector3.UnitZ, 2, 0.5f), new Vector3(20, 0, 0));

        [TestMethod]
        public void Sweep_SeparatedMovingApart_Misses() => AssertSweepMisses(_cube, Capsule(new Vector3(5, 0, 0), Vector3.UnitY, 2, 0.5f), new Vector3(10, 0, 0));

        [TestMethod]
        public void Sweep_OverlappingMovingApart_HitsAtTheStartWithTheDepth() =>
            AssertSweepOverlaps(_cube, Capsule(new Vector3(1.3f, 0, 0), Vector3.UnitY, 2, 0.5f), new Vector3(10, 0, 0), 0.2f, Vector3.UnitX);
    }

    [TestClass]
    public class BoxBox
    {
        private readonly WorldPrimitive _cube = Box(Vector3.Zero, Vector3.One);
        private static readonly Vector3 Half = new(0.5f, 0.5f, 0.5f);

        [TestMethod]
        public void Sweep_SeparatedAndStill_Misses() => AssertSweepMisses(_cube, Box(new Vector3(3, 0, 0), Half), Vector3.Zero);

        [TestMethod]
        public void Sweep_TouchingAndStill_Misses() => AssertSweepMisses(_cube, Box(new Vector3(1.5f, 0, 0), Half), Vector3.Zero);

        [TestMethod]
        public void Sweep_TouchingClosing_HitsAtTheStart() => AssertSweepOverlaps(_cube, Box(new Vector3(1.5f, 0, 0), Half), new Vector3(-10, 0, 0), 0, Vector3.UnitX);

        [TestMethod]
        public void Sweep_OverlappingAndStill_HitsAtTheStartWithTheDepth()
        {
            SweepHit hit = AssertSweepOverlaps(_cube, Box(new Vector3(1.3f, 0, 0), Half), Vector3.Zero, 0.2f, Vector3.UnitX);

            AreNear(new Vector3(0.9f, 0, 0), hit.Point, 0.02f, "contact point");
        }

        [TestMethod]
        public void Sweep_TurnedCornerOverlapping_HitsAtTheStartWithTheDepth() =>
            AssertSweepOverlaps(_cube, Box(new Vector3(1 + Root2 / 2 - 0.1f, 0, 0), About(Vector3.UnitZ, 45), Half), Vector3.Zero, 0.1f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_OverlappingMovingApart_HitsAtTheStartWithTheDepth() => AssertSweepOverlaps(_cube, Box(new Vector3(1.3f, 0, 0), Half), new Vector3(10, 0, 0), 0.2f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_FaceToFace_HitsAtTheExactTimeWithTheFacesCentre()
        {
            SweepHit hit = AssertSweepHits(_cube, Box(new Vector3(5, 0, 0), Half), new Vector3(-10, 0, 0), 0.35f, Vector3.UnitX, 1e-6f);

            AreNear(new Vector3(1, 0, 0), hit.Point, 1e-5f, "contact point");
        }

        [TestMethod]
        public void Sweep_TurnedEdgeIntoAFace_HitsWithTheEdgesCentre()
        {
            SweepHit hit = AssertSweepHits(_cube, Box(new Vector3(5, 0, 0), About(Vector3.UnitZ, 45), Half), new Vector3(-10, 0, 0), (5 - 1 - Root2 / 2) / 10, Vector3.UnitX, 1e-6f);

            AreNear(new Vector3(1, 0, 0), hit.Point, 1e-5f, "contact point");
        }

        [TestMethod]
        public void Sweep_EdgeAcrossEdge_HitsWhereTheEdgesCross()
        {
            WorldPrimitive a = Box(Vector3.Zero, About(Vector3.UnitZ, 45), Vector3.One);
            WorldPrimitive b = Box(new Vector3(5, 0, 0), About(Vector3.UnitY, 45), Half);

            SweepHit hit = AssertSweepHits(a, b, new Vector3(-10, 0, 0), (5 - 1.5f * Root2) / 10, Vector3.UnitX, 1e-5f);

            AreNear(new Vector3(Root2, 0, 0), hit.Point, 1e-4f, "contact point");
        }

        [TestMethod]
        public void Sweep_Grazing_HitsWhenTheFacesMeet() => AssertSweepHits(_cube, Box(new Vector3(-10, 1.4f, 0), Half), new Vector3(20, 0, 0), 0.425f, -Vector3.UnitX, 1e-6f);

        [TestMethod]
        public void Sweep_PassingJustOutOfReach_Misses() => AssertSweepMisses(_cube, Box(new Vector3(-10, 1.6f, 0), Half), new Vector3(20, 0, 0));

        [TestMethod]
        public void Sweep_SeparatedMovingApart_Misses() => AssertSweepMisses(_cube, Box(new Vector3(3, 0, 0), Half), new Vector3(10, 0, 0));

        [TestMethod]
        public void Sweep_HitAfterLatest_Misses() => AssertSweepMisses(_cube, Box(new Vector3(5, 0, 0), Half), new Vector3(-10, 0, 0), 0.3f);
    }

    [TestClass]
    public class DistanceToPoint
    {
        [TestMethod]
        [DataRow(3f, 0f, 0f, 2f)]
        [DataRow(0.5f, 0f, 0f, 0f)]
        public void DistanceToPoint_Sphere_GivesDistanceToTheSurfaceOrZeroInside(float x, float y, float z, float expected) =>
            Assert.AreEqual(expected, PrimitiveMath.DistanceToPoint(new Vector3(x, y, z), Sphere(0, 0, 0, 1)), 1e-5f);

        [TestMethod]
        [DataRow(3f, 1f, 0f, 2.5f)]
        [DataRow(0f, 5f, 0f, 2.5f)]
        [DataRow(0.2f, -1.9f, 0f, 0f)]
        public void DistanceToPoint_Capsule_GivesDistanceToTheSurfaceOrZeroInside(float x, float y, float z, float expected) =>
            Assert.AreEqual(expected, PrimitiveMath.DistanceToPoint(new Vector3(x, y, z), Capsule(Vector3.Zero, Vector3.UnitY, 2, 0.5f)), 1e-5f);

        [TestMethod]
        [DataRow(3f, 0f, 0f, 2f)]
        [DataRow(2f, 2f, 2f, 1.7320508f)]
        [DataRow(0.9f, -0.9f, 0.9f, 0f)]
        public void DistanceToPoint_Box_GivesDistanceToTheSurfaceOrZeroInside(float x, float y, float z, float expected) =>
            Assert.AreEqual(expected, PrimitiveMath.DistanceToPoint(new Vector3(x, y, z), Box(Vector3.Zero, Vector3.One)), 1e-5f);
    }
}
