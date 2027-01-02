using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

/// <summary>Swept tests and distances of whole shapes, each a list of primitives.</summary>
public partial class ShapeMathTest
{
    private readonly ShapeRegistry _shapes = new();

    private ShapeData Shape(params Primitive[] primitives)
    {
        int id = _shapes.Register(new ShapeDefinition(primitives, 0, 0));
        return _shapes.Table.Shapes[id];
    }

    [TestClass]
    public class SweepShapes : ShapeMathTest
    {
        [TestMethod]
        public void SweepShapes_SeveralPrimitives_HitsWithThePairThatTouchesFirst()
        {
            // A dumbbell along X: spheres at x = −4 and x = 4. A ball coming down from above at x = 4 meets only the second sphere.
            ShapeData dumbbell = Shape(Primitive.Sphere(new Vector3(-4, 0, 0), 1), Primitive.Sphere(new Vector3(4, 0, 0), 1));
            ShapeData ball = Shape(Primitive.Sphere(Vector3.Zero, 1));

            Assert.IsTrue(ShapeMath.SweepShapes(_shapes.Table, dumbbell, Quaternion.Identity, ball, Quaternion.Identity, new Vector3(4, 10, 0), new Vector3(0, -10, 0), out SweepHit hit));

            Assert.AreEqual(0.8f, hit.Time, 2e-3f);
            AreNear(Vector3.UnitY, hit.Normal, 1e-3f, "normal");
            AreNear(new Vector3(4, 1, 0), hit.Point, 0.01f, "contact point");
        }

        [TestMethod]
        public void SweepShapes_SecondPrimitiveOfAMovingShapeLeads_HitsWithIt()
        {
            ShapeData target = Shape(Primitive.Sphere(Vector3.Zero, 1));
            ShapeData train = Shape(Primitive.Sphere(Vector3.Zero, 1), Primitive.Sphere(new Vector3(3, 0, 0), 1));

            // The second sphere starts at x = −7 and meets the target when it reaches x = −2.
            Assert.IsTrue(ShapeMath.SweepShapes(_shapes.Table, target, Quaternion.Identity, train, Quaternion.Identity, new Vector3(-10, 0, 0), new Vector3(10, 0, 0), out SweepHit hit));

            Assert.AreEqual(0.5f, hit.Time, 2e-3f);
        }

        [TestMethod]
        public void SweepShapes_RotatedShape_PlacesItsPrimitivesTurned()
        {
            // A sphere 4 m along local X, turned 90° about Z, sits 4 m along world Y.
            ShapeData offset = Shape(Primitive.Sphere(new Vector3(4, 0, 0), 1));
            ShapeData ball = Shape(Primitive.Sphere(Vector3.Zero, 1));

            Assert.IsTrue(ShapeMath.SweepShapes(_shapes.Table, offset, About(Vector3.UnitZ, 90), ball, Quaternion.Identity, new Vector3(0, 4, 10), new Vector3(0, 0, -10), out SweepHit hit));

            Assert.AreEqual(0.8f, hit.Time, 2e-3f);
            AreNear(Vector3.UnitZ, hit.Normal, 1e-3f, "normal");
        }

        [TestMethod]
        public void SweepShapes_SeveralPrimitivesOverlapping_GivesTheDeepestAtTheStart()
        {
            ShapeData pair = Shape(Primitive.Sphere(new Vector3(-1, 0, 0), 1), Primitive.Sphere(new Vector3(1, 0, 0), 1));
            ShapeData ball = Shape(Primitive.Sphere(Vector3.Zero, 1));

            // The ball overlaps both spheres, the first one by 0.5 m and the second one by 1.5 m.
            Assert.IsTrue(ShapeMath.SweepShapes(_shapes.Table, pair, Quaternion.Identity, ball, Quaternion.Identity, new Vector3(0.5f, 0, 0), Vector3.Zero, out SweepHit hit));

            Assert.AreEqual(0f, hit.Time);
            Assert.AreEqual(1.5f, hit.Depth, 1e-4f);
        }

        [TestMethod]
        public void SweepShapes_PassingBetweenPrimitives_Misses()
        {
            ShapeData dumbbell = Shape(Primitive.Sphere(new Vector3(-4, 0, 0), 1), Primitive.Sphere(new Vector3(4, 0, 0), 1));
            ShapeData ball = Shape(Primitive.Sphere(Vector3.Zero, 1));

            Assert.IsFalse(ShapeMath.SweepShapes(_shapes.Table, dumbbell, Quaternion.Identity, ball, Quaternion.Identity, new Vector3(0, 10, 0), new Vector3(0, -20, 0), out _));
        }

        [TestMethod]
        public void SweepShapes_FarFromTheOriginByLargeOffsets_HitsAtTheRightTime()
        {
            // A 100 km body: the offset and motion are large, the hit still lands where the surfaces meet.
            ShapeData hull = Shape(Primitive.Box(Vector3.Zero, Quaternion.Identity, new Vector3(50_000, 1_000, 1_000)));
            ShapeData ball = Shape(Primitive.Sphere(Vector3.Zero, 10));

            Assert.IsTrue(ShapeMath.SweepShapes(_shapes.Table, hull, Quaternion.Identity, ball, Quaternion.Identity, new Vector3(40_000, 1_210, 0), new Vector3(0, -400, 0), out SweepHit hit));

            Assert.AreEqual(0.5f, hit.Time, 0.15f / 400);
        }

        [TestMethod]
        public void SweepShapes_HighSpeedPastFloatSquaredLimit_StillHits()
        {
            ShapeData target = Shape(Primitive.Sphere(Vector3.Zero, 1));
            ShapeData mover = Shape(Primitive.Sphere(Vector3.Zero, 1));

            Assert.IsTrue(ShapeMath.SweepShapes(_shapes.Table, target, Quaternion.Identity, mover, Quaternion.Identity, new Vector3(1.5e19f, 0, 0), new Vector3(-3e19f, 0, 0), out SweepHit hit));

            Assert.AreEqual(0.5f, hit.Time, 1e-5f);
        }

        [TestMethod]
        [DataRow(2.05f, 0f, false, true)]
        [DataRow(2.05f, -1f, true, true)]
        [DataRow(2.05f, 1f, false, true)]
        [DataRow(2.2f, 0f, false, false)]
        [DataRow(2.2f, -1f, true, false)]
        [DataRow(1.9f, 0f, true, true)]
        public void SweepShapes_WithAReach_TellsWhatIsNearFromWhatHits(float at, float motion, bool hits, bool near)
        {
            foreach (Primitive primitive in new[] { Primitive.Box(Vector3.Zero, Quaternion.Identity, Vector3.One), Primitive.Sphere(Vector3.Zero, 1) })
            {
                ShapeData shape = Shape(primitive);

                bool found = ShapeMath.SweepShapes(_shapes.Table, shape, Quaternion.Identity, shape, Quaternion.Identity, new Vector3(at, 0, 0), new Vector3(motion, 0, 0), 0.1f, default, false, out _,
                    out bool isNear, out int patches);

                Assert.AreEqual(hits, found, $"{primitive.Kind}: hits");
                Assert.AreEqual(near, isNear, $"{primitive.Kind}: near");
                Assert.AreEqual(hits || near ? 1 : 0, patches, $"{primitive.Kind}: patches");
            }
        }

        [TestMethod]
        public void SweepShapes_SeveralPrimitivesNearOrHit_CountsThemAll()
        {
            // A box in a corner lies on the floor and is near one wall, and flies toward the far wall.
            ShapeData corner = Shape(Primitive.Box(new Vector3(0, 0, -1), Quaternion.Identity, new Vector3(10, 10, 1)),
                Primitive.Box(new Vector3(-6, 0, 5), Quaternion.Identity, new Vector3(1, 10, 5)), Primitive.Box(new Vector3(11, 0, 5), Quaternion.Identity, new Vector3(1, 10, 5)),
                Primitive.Box(new Vector3(0, 11, 5), Quaternion.Identity, new Vector3(10, 1, 5)));
            ShapeData box = Shape(Primitive.Box(Vector3.Zero, Quaternion.Identity, Vector3.One));

            Assert.IsTrue(ShapeMath.SweepShapes(_shapes.Table, corner, Quaternion.Identity, box, Quaternion.Identity, new Vector3(-3.95f, 0, 1), new Vector3(20, 0, 0), 0.1f, default, false,
                out SweepHit hit, out bool near, out int patches));

            Assert.IsTrue(near);
            Assert.AreEqual(3, patches, "the floor, the wall behind it and the wall ahead");
            Assert.AreEqual((9 + 3.95f) / 20, hit.Time, 1e-3f);
        }
    }

    [TestClass]
    public class SweepBall : ShapeMathTest
    {
        [TestMethod]
        public void SweepBall_PathAcrossTwoPrimitives_HitsTheNearerOne()
        {
            ShapeData dumbbell = Shape(Primitive.Sphere(new Vector3(-4, 0, 0), 1), Primitive.Sphere(new Vector3(4, 0, 0), 1));

            // The shape moves toward the ball at the origin, as a ray from (−10, 0, 0) along +X sees it.
            Assert.IsTrue(ShapeMath.SweepBall(_shapes.Table, 0, dumbbell, Quaternion.Identity, new Vector3(10, 0, 0), new Vector3(-20, 0, 0), 1, out SweepHit hit));

            Assert.AreEqual(0.25f, hit.Time, 1e-3f);
            AreNear(Vector3.UnitX, hit.Normal, 1e-3f, "normal");
        }

        [TestMethod]
        public void SweepBall_HitAfterLatest_Misses()
        {
            ShapeData sphere = Shape(Primitive.Sphere(Vector3.Zero, 1));

            Assert.IsFalse(ShapeMath.SweepBall(_shapes.Table, 0, sphere, Quaternion.Identity, new Vector3(10, 0, 0), new Vector3(-20, 0, 0), 0.4f, out _));
        }

        [TestMethod]
        public void SweepBall_WithARadius_HitsThatMuchSooner()
        {
            ShapeData sphere = Shape(Primitive.Sphere(Vector3.Zero, 1));

            Assert.IsTrue(ShapeMath.SweepBall(_shapes.Table, 1, sphere, Quaternion.Identity, new Vector3(10, 0, 0), new Vector3(-20, 0, 0), 1, out SweepHit hit));

            Assert.AreEqual(0.4f, hit.Time, 1e-3f);
        }
    }

    [TestClass]
    public class DistanceToOrigin : ShapeMathTest
    {
        [TestMethod]
        public void DistanceToOrigin_SeveralPrimitives_GivesTheNearest()
        {
            ShapeData shape = Shape(Primitive.Sphere(new Vector3(10, 0, 0), 1), Primitive.Box(new Vector3(0, 5, 0), Quaternion.Identity, Vector3.One));

            Assert.AreEqual(4f, ShapeMath.DistanceToOrigin(_shapes.Table, shape, Quaternion.Identity, Vector3.Zero), 1e-5f);
        }

        [TestMethod]
        public void DistanceToOrigin_OriginInsideOnePrimitive_GivesZero()
        {
            ShapeData shape = Shape(Primitive.Sphere(new Vector3(10, 0, 0), 1), Primitive.Capsule(Vector3.Zero, Quaternion.Identity, 3, 1));

            Assert.AreEqual(0f, ShapeMath.DistanceToOrigin(_shapes.Table, shape, Quaternion.Identity, new Vector3(0.5f, 2, 0)));
        }

        [TestMethod]
        public void DistanceToOrigin_TurnedAndOffset_PlacesThePrimitives()
        {
            ShapeData shape = Shape(Primitive.Sphere(new Vector3(4, 0, 0), 1));

            Assert.AreEqual(2f, ShapeMath.DistanceToOrigin(_shapes.Table, shape, About(Vector3.UnitZ, 90), new Vector3(0, -7, 0)), 1e-5f);
        }
    }
}
