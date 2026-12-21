using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Distances and swept tests of every primitive pair against hand-computed cases: separated, touching, overlapping, grazing and moving apart (physics spec
/// C7, O2, criterion 4). <c>b</c> moves while <c>a</c> rests, and normals point from <c>a</c> toward <c>b</c>.
/// </summary>
[TestClass]
public partial class PrimitiveMathTest
{
    [TestClass]
    public class SphereSphere
    {
        private readonly WorldPrimitive _a = Sphere(0, 0, 0, 1);

        [TestMethod]
        public void Measure_Separated_GivesGapAndSurfacePoints()
        {
            Separation separation = AssertMeasures(_a, Sphere(5, 0, 0, 0.5f), 3.5f, Vector3.UnitX);

            AreNear(new Vector3(1, 0, 0), separation.PointA, 1e-5f, "point A");
            AreNear(new Vector3(4.5f, 0, 0), separation.PointB, 1e-5f, "point B");
        }

        [TestMethod]
        public void Measure_Touching_GivesZero() => AssertMeasures(_a, Sphere(0, 1.5f, 0, 0.5f), 0, Vector3.UnitY);

        [TestMethod]
        public void Measure_Overlapping_GivesMinusTheDepth() => AssertMeasures(_a, Sphere(0, 0, -1.2f, 0.5f), -0.3f, -Vector3.UnitZ);

        [TestMethod]
        public void Measure_SameCentre_GivesMinusBothRadiiAndSomeUnitNormal()
        {
            Separation separation = PrimitiveMath.Measure(_a, Sphere(0, 0, 0, 0.5f));

            Assert.AreEqual(-1.5f, separation.Distance, 1e-6f);
            Assert.AreEqual(1f, separation.Normal.Length(), 1e-6f);
        }

        [TestMethod]
        public void Sweep_HeadOn_HitsWhenTheSurfacesMeet()
        {
            SweepHit hit = AssertSweepHits(_a, Sphere(5, 0, 0, 0.5f), new Vector3(-10, 0, 0), 0.35f, Vector3.UnitX);

            AreNear(new Vector3(1, 0, 0), hit.Point, 0.01f, "contact point");
        }

        [TestMethod]
        public void Sweep_Grazing_HitsWhereThePathFirstComesWithinReach() =>
            AssertSweepHits(_a, Sphere(-10, 1.4f, 0, 0.5f), new Vector3(20, 0, 0), (10 - MathF.Sqrt(1.5f * 1.5f - 1.4f * 1.4f)) / 20,
                Vector3.Normalize(new Vector3(-MathF.Sqrt(0.29f), 1.4f, 0)), 0.01f, 0.02f);

        [TestMethod]
        public void Sweep_PassingJustOutOfReach_Misses() => AssertSweepMisses(_a, Sphere(-10, 1.6f, 0, 0.5f), new Vector3(20, 0, 0));

        [TestMethod]
        public void Sweep_StoppingShort_Misses() => AssertSweepMisses(_a, Sphere(5, 0, 0, 0.5f), new Vector3(-3, 0, 0));

        [TestMethod]
        public void Sweep_HitAfterLatest_Misses() => AssertSweepMisses(_a, Sphere(5, 0, 0, 0.5f), new Vector3(-10, 0, 0), 0.3f);

        [TestMethod]
        public void Sweep_SeparatedMovingApart_Misses() => AssertSweepMisses(_a, Sphere(5, 0, 0, 0.5f), new Vector3(10, 0, 0));

        [TestMethod]
        public void Sweep_NotMoving_Misses() => AssertSweepMisses(_a, Sphere(5, 0, 0, 0.5f), Vector3.Zero);

        [TestMethod]
        public void Sweep_TouchingMovingApart_Misses() => AssertSweepMisses(_a, Sphere(1.505f, 0, 0, 0.5f), new Vector3(10, 0, 0));

        [TestMethod]
        public void Sweep_TouchingClosing_HitsAtTheStart() => AssertSweepOverlaps(_a, Sphere(1.505f, 0, 0, 0.5f), new Vector3(-10, 0, 0), 0, Vector3.UnitX);

        [TestMethod]
        public void Sweep_OverlappingMovingApart_HitsAtTheStartWithTheDepth() => AssertSweepOverlaps(_a, Sphere(1.2f, 0, 0, 0.5f), new Vector3(10, 0, 0), 0.3f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_PointAgainstSphere_HitsTheSurface() => AssertSweepHits(_a, WorldPrimitive.Ball(new Vector3(0, 10, 0), 0), new Vector3(0, -20, 0), 0.45f, Vector3.UnitY);
    }

    [TestClass]
    public class SphereCapsule
    {
        // A capsule along Y from (0, −2, 0) to (0, 2, 0), radius 0.5.
        private readonly WorldPrimitive _capsule = Capsule(Vector3.Zero, Vector3.UnitY, 2, 0.5f);

        [TestMethod]
        public void Measure_SphereBesideTheSegment_GivesGapToTheSide()
        {
            Separation separation = AssertMeasures(_capsule, Sphere(3, 1, 0, 0.5f), 2, Vector3.UnitX);

            AreNear(new Vector3(0.5f, 1, 0), separation.PointA, 1e-5f, "point A");
            AreNear(new Vector3(2.5f, 1, 0), separation.PointB, 1e-5f, "point B");
        }

        [TestMethod]
        public void Measure_SphereBeyondAnEnd_GivesGapToTheEndCap() => AssertMeasures(_capsule, Sphere(0, 4, 0, 0.5f), 1, Vector3.UnitY);

        [TestMethod]
        public void Measure_SphereFirst_FlipsNormalAndPoints()
        {
            Separation separation = AssertMeasures(Sphere(3, 1, 0, 0.5f), _capsule, 2, -Vector3.UnitX);

            AreNear(new Vector3(2.5f, 1, 0), separation.PointA, 1e-5f, "point A");
        }

        [TestMethod]
        public void Measure_Touching_GivesZero() => AssertMeasures(_capsule, Sphere(1, -1.5f, 0, 0.5f), 0, Vector3.UnitX);

        [TestMethod]
        public void Measure_Overlapping_GivesMinusTheDepth() => AssertMeasures(_capsule, Sphere(0, 0, -0.8f, 0.5f), -0.2f, -Vector3.UnitZ);

        [TestMethod]
        public void Sweep_SphereTowardTheSide_HitsTheSide() => AssertSweepHits(_capsule, Sphere(5, 1, 0, 0.5f), new Vector3(-10, 0, 0), 0.4f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_SphereTowardAnEnd_HitsTheEndCap() => AssertSweepHits(_capsule, Sphere(0, 10, 0, 0.5f), new Vector3(0, -10, 0), 0.7f, Vector3.UnitY);

        [TestMethod]
        public void Sweep_CapsuleTowardSphere_HitsWithTheCapsuleMoving() =>
            AssertSweepHits(Sphere(0, 0, 0, 0.5f), Capsule(new Vector3(5, 0, 0), Vector3.UnitY, 2, 0.5f), new Vector3(-10, 0, 0), 0.4f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_GrazingAnEndCap_HitsWhereThePathFirstComesWithinReach() =>
            AssertSweepHits(_capsule, Sphere(-10, 2.9f, 0, 0.5f), new Vector3(20, 0, 0), (10 - MathF.Sqrt(1 - 0.81f)) / 20,
                Vector3.Normalize(new Vector3(-MathF.Sqrt(0.19f), 0.9f, 0)), 0.01f, 0.02f);

        [TestMethod]
        public void Sweep_PassingJustBeyondAnEndCap_Misses() => AssertSweepMisses(_capsule, Sphere(-10, 3.1f, 0, 0.5f), new Vector3(20, 0, 0));

        [TestMethod]
        public void Sweep_SeparatedMovingApart_Misses() => AssertSweepMisses(_capsule, Sphere(5, 1, 0, 0.5f), new Vector3(10, 0, 0));

        [TestMethod]
        public void Sweep_OverlappingMovingApart_HitsAtTheStartWithTheDepth() => AssertSweepOverlaps(_capsule, Sphere(0.8f, 0, 0, 0.5f), new Vector3(10, 0, 0), 0.2f, Vector3.UnitX);
    }

    [TestClass]
    public class CapsuleCapsule
    {
        private readonly WorldPrimitive _a = Capsule(Vector3.Zero, Vector3.UnitY, 2, 0.5f);

        [TestMethod]
        public void Measure_Parallel_GivesGapBetweenTheSegments() => AssertMeasures(_a, Capsule(new Vector3(3, 0, 0), Vector3.UnitY, 1, 0.5f), 2, Vector3.UnitX);

        [TestMethod]
        public void Measure_SquareAndApart_GivesGapAlongTheCommonNormal() => AssertMeasures(_a, Capsule(new Vector3(0, 0, 3), Vector3.UnitX, 1, 0.5f), 2, Vector3.UnitZ);

        [TestMethod]
        public void Measure_Skew_GivesGapBetweenNearestPoints() => AssertMeasures(_a, Capsule(new Vector3(0, 1, 2), Vector3.UnitX, 3, 0.5f), 1, Vector3.UnitZ);

        [TestMethod]
        public void Measure_EndToEnd_GivesGapBetweenTheEnds() => AssertMeasures(_a, Capsule(new Vector3(0, 5, 0), Vector3.UnitY, 1, 0.5f), 1, Vector3.UnitY);

        [TestMethod]
        public void Measure_Touching_GivesZero() => AssertMeasures(_a, Capsule(new Vector3(1, 0, 0), Vector3.UnitZ, 1, 0.5f), 0, Vector3.UnitX);

        [TestMethod]
        public void Measure_SegmentsCrossing_GivesBothRadiiDeepAlongTheirCommonNormal()
        {
            Separation separation = PrimitiveMath.Measure(_a, Capsule(Vector3.Zero, Vector3.UnitX, 1, 0.5f));

            Assert.AreEqual(-1f, separation.Distance, 1e-5f);
            Assert.AreEqual(1f, MathF.Abs(separation.Normal.Z), 1e-5f);
        }

        [TestMethod]
        public void Sweep_SquareFallingOntoTheSide_HitsTheSide() =>
            AssertSweepHits(_a, Capsule(new Vector3(0, 0, 5), Vector3.UnitX, 1, 0.5f), new Vector3(0, 0, -10), 0.4f, Vector3.UnitZ);

        [TestMethod]
        public void Sweep_ParallelSideways_HitsTheSide() =>
            AssertSweepHits(_a, Capsule(new Vector3(5, 0, 0), Vector3.UnitY, 1, 0.5f), new Vector3(-10, 0, 0), 0.4f, Vector3.UnitX);

        [TestMethod]
        public void Sweep_EndOn_HitsEndToEnd() => AssertSweepHits(_a, Capsule(new Vector3(0, 10, 0), Vector3.UnitY, 1, 0.5f), new Vector3(0, -10, 0), 0.6f, Vector3.UnitY);

        [TestMethod]
        public void Sweep_GrazingAnEnd_HitsWhereTheEndsFirstComeWithinReach() =>
            AssertSweepHits(_a, Capsule(new Vector3(-10, 2.9f, 0), Vector3.UnitX, 1, 0.5f), new Vector3(20, 0, 0), (10 - 1 - MathF.Sqrt(0.19f)) / 20,
                Vector3.Normalize(new Vector3(-MathF.Sqrt(0.19f), 0.9f, 0)), 0.01f, 0.02f);

        [TestMethod]
        public void Sweep_PassingJustBeyondAnEnd_Misses() => AssertSweepMisses(_a, Capsule(new Vector3(-10, 3.1f, 0), Vector3.UnitX, 1, 0.5f), new Vector3(20, 0, 0));

        [TestMethod]
        public void Sweep_SeparatedMovingApart_Misses() => AssertSweepMisses(_a, Capsule(new Vector3(5, 0, 0), Vector3.UnitY, 1, 0.5f), new Vector3(10, 0, 0));

        [TestMethod]
        public void Sweep_OverlappingMovingApart_HitsAtTheStartWithTheDepth() =>
            AssertSweepOverlaps(_a, Capsule(new Vector3(0.7f, 0, 0), Vector3.UnitY, 1, 0.5f), new Vector3(10, 0, 0), 0.3f, Vector3.UnitX);

        [TestMethod]
        public void Measure_HugeSkewCapsules_AvoidsLengthToTheFourthOverflow()
        {
            WorldPrimitive hugeA = Capsule(Vector3.Zero, Vector3.UnitY, 1e10f, 1);
            WorldPrimitive hugeB = Capsule(new Vector3(5, 0, 0), Vector3.UnitZ, 1e10f, 1);

            Separation separation = PrimitiveMath.Measure(hugeA, hugeB);

            Assert.AreEqual(3f, separation.Distance, 1e-4f);
            AreNear(Vector3.UnitX, separation.Normal, 1e-5f, "normal");
        }
    }
}
