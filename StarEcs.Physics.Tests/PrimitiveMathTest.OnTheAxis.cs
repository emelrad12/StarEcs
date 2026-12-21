using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

public partial class PrimitiveMathTest
{
    /// <summary>
    /// Primitives whose cores meet, so the nearest points give no direction: a sphere centred on a capsule's segment, and capsules lying along one line. The
    /// normal must be square to the segment, the only way out of a long capsule; any other would push the pair along it, or deeper in.
    /// </summary>
    [TestClass]
    public class OnTheAxis
    {
        private static readonly Vector3[] Directions = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Normalize(new Vector3(1, -2, 3))];

        [TestMethod]
        public void Measure_CollinearOverlappingCapsules_PointsTheNormalSquareToThem()
        {
            foreach (Vector3 direction in Directions)
            {
                Separation separation = PrimitiveMath.Measure(Capsule(-direction * 10, direction, 10, 0.5f), Capsule(direction * 0.5f, direction, 1, 0.5f));

                Assert.AreEqual(-1f, separation.Distance, 1e-5f, $"{direction}");
                Assert.AreEqual(1f, separation.Normal.Length(), 1e-5f, $"{direction}");
                Assert.AreEqual(0f, Vector3.Dot(separation.Normal, direction), 1e-5f, $"{direction}: square to the capsules");
            }
        }

        [TestMethod]
        public void Measure_SphereCentredOnACapsuleSegment_PointsTheNormalSquareToIt()
        {
            foreach (Vector3 direction in Directions)
            {
                Separation separation = PrimitiveMath.Measure(Sphere(direction.X * 3, direction.Y * 3, direction.Z * 3, 0.5f), Capsule(Vector3.Zero, direction, 10, 0.5f));

                Assert.AreEqual(-1f, separation.Distance, 1e-5f, $"{direction}");
                Assert.AreEqual(1f, separation.Normal.Length(), 1e-5f, $"{direction}");
                Assert.AreEqual(0f, Vector3.Dot(separation.Normal, direction), 1e-5f, $"{direction}: square to the capsule");
            }
        }
    }
}
