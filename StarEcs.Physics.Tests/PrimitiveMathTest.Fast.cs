using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

public partial class PrimitiveMathTest
{
    /// <summary>
    /// A point on a 100 km path, a 1,000 km/s particle over a 100 ms tick, against a 10 m body: conservative advancement
    /// must neither miss the body nor report a hit for a path that passes it, within its 32 steps.
    /// </summary>
    [TestClass]
    public class FastPoint
    {
        private static readonly Vector3 Motion = new(100_000, 0, 0);

        private static WorldPrimitive Body(string name) => name switch
        {
            "box" => Box(Vector3.Zero, new Vector3(5, 5, 5)),
            "turned box" => Box(Vector3.Zero, About(Vector3.Normalize(new Vector3(1, 2, 3)), 37), new Vector3(5, 3, 2)),
            "sphere" => Sphere(0, 0, 0, 5),
            "capsule" => Capsule(Vector3.Zero, Vector3.UnitZ, 3, 2),
            "hull" => Hull(TestHulls.Cloud(new Random(3), 40, new Vector3(5, 4, 3), onSurface: true)),
            _ => Capsule(Vector3.Zero, Vector3.Normalize(new Vector3(1, 1, 1)), 3, 2),
        };

        [TestMethod]
        [DataRow("box")]
        [DataRow("turned box")]
        [DataRow("sphere")]
        [DataRow("capsule")]
        [DataRow("tilted capsule")]
        [DataRow("hull")]
        public void Sweep_PointThroughTheMiddle_HitsTheNearSurface(string name)
        {
            WorldPrimitive body = Body(name);
            WorldPrimitive point = WorldPrimitive.Ball(new Vector3(-50_000, 0, 0), 0);

            Assert.IsTrue(PrimitiveMath.Sweep(body, point, Motion, 1, out SweepHit hit), name);

            // Where the X axis enters the body, bisected on the distance, which falls to zero there and stays zero up to the origin.
            float outside = -100, inside = 0;
            for (int step = 0; step < 60; step++)
            {
                float middle = (outside + inside) * 0.5f;
                if (PrimitiveMath.DistanceToPoint(new Vector3(middle, 0, 0), body) > 0) outside = middle;
                else inside = middle;
            }

            float expected = (50_000 + inside) / 100_000;
            Assert.AreEqual(expected, hit.Time, PrimitiveMath.Tolerance(body, point) / 100_000 + 1e-6f, name);
        }

        [TestMethod]
        [DataRow("box")]
        [DataRow("turned box")]
        [DataRow("sphere")]
        [DataRow("capsule")]
        [DataRow("tilted capsule")]
        [DataRow("hull")]
        public void Sweep_PointPassingJustOutsideAtAnyAngle_Misses(string name)
        {
            WorldPrimitive body = Body(name);
            for (int angle = 0; angle < 360; angle += 15)
            {
                // A path along X whose nearest approach to the body is 5 cm beyond its surface, from each direction around the X axis.
                Vector3 side = Vector3.Transform(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle * MathF.PI / 180));
                float reach = ReachAlong(body, side);
                WorldPrimitive point = WorldPrimitive.Ball(new Vector3(-50_000, 0, 0) + side * (reach + 0.05f), 0);

                Assert.IsFalse(PrimitiveMath.Sweep(body, point, Motion, 1, out SweepHit hit), $"{name} at {angle}°: hit at time {hit.Time}.");
            }
        }

        [TestMethod]
        [DataRow("box")]
        [DataRow("turned box")]
        [DataRow("sphere")]
        [DataRow("capsule")]
        [DataRow("tilted capsule")]
        [DataRow("hull")]
        public void Sweep_PointPassingJustInsideAtAnyAngle_Hits(string name)
        {
            WorldPrimitive body = Body(name);
            for (int angle = 0; angle < 360; angle += 15)
            {
                Vector3 side = Vector3.Transform(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle * MathF.PI / 180));
                float reach = ReachAlong(body, side);
                WorldPrimitive point = WorldPrimitive.Ball(new Vector3(-50_000, 0, 0) + side * (reach - 0.05f), 0);

                Assert.IsTrue(PrimitiveMath.Sweep(body, point, Motion, 1, out _), $"{name} at {angle}°");
            }
        }

        /// <summary>How far off the X axis, in direction <paramref name="side"/>, a line along X just touches the body: bisected on the measured distance.</summary>
        private static float ReachAlong(in WorldPrimitive body, Vector3 side)
        {
            float low = 0, high = 100;
            for (int step = 0; step < 60; step++)
            {
                float middle = (low + high) * 0.5f;
                if (DistanceToLine(body, side * middle) > 0) high = middle;
                else low = middle;
            }

            return high;
        }

        /// <summary>The distance from the body to the line along X through <paramref name="through"/>, sampled finely near the body.</summary>
        private static float DistanceToLine(in WorldPrimitive body, Vector3 through)
        {
            float nearest = float.PositiveInfinity;
            for (float x = -20; x <= 20; x += 0.01f) nearest = MathF.Min(nearest, PrimitiveMath.DistanceToPoint(through + new Vector3(x, 0, 0), body));
            return nearest;
        }
    }
}
