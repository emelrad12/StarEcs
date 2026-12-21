using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

public partial class PrimitiveMathTest
{
    /// <summary>
    /// The point a contact is reported at, which the response takes its levers from: the middle of where the nearest features meet, halfway between the
    /// surfaces. A point at the end of a flat contact would turn bodies that a square hit does not turn.
    /// </summary>
    [TestClass]
    public class ContactPoint
    {
        private readonly WorldPrimitive _cube = Box(Vector3.Zero, Vector3.One);

        [TestMethod]
        public void ContactPoint_SmallFaceOnALargeFace_IsTheMiddleOfTheSmallFace() =>
            AssertContactPoint(Box(Vector3.Zero, new Vector3(5)), Box(new Vector3(5.5f, 1.5f, 0.7f), new Vector3(0.5f)), Vector3.UnitX, new Vector3(5, 1.5f, 0.7f));

        [TestMethod]
        public void ContactPoint_FacesOverlappingInPart_IsTheMiddleOfTheOverlap() =>
            AssertContactPoint(_cube, Box(new Vector3(2, 1.5f, 0.5f), Vector3.One), Vector3.UnitX, new Vector3(1, 0.75f, 0.25f));

        [TestMethod]
        public void ContactPoint_SmallFaceTurnedInItsPlane_IsTheMiddleOfTheSmallFace() =>
            AssertContactPoint(Box(Vector3.Zero, new Vector3(5)), Box(new Vector3(5.5f, 1, 1), About(Vector3.UnitX, 45), new Vector3(0.5f)), Vector3.UnitX, new Vector3(5, 1, 1));

        [TestMethod]
        public void ContactPoint_FacesOverlappingInDepth_IsHalfwayThroughTheOverlap() =>
            AssertContactPoint(_cube, Box(new Vector3(1.8f, 0, 0), Vector3.One), Vector3.UnitX, new Vector3(0.9f, 0, 0));

        [TestMethod]
        public void ContactPoint_EdgeAcrossAFace_IsTheMiddleOfThePartOverTheFace() =>
            AssertContactPoint(_cube, Box(new Vector3(1 + 0.5f * MathF.Sqrt(2), 0.5f, 0), About(Vector3.UnitZ, 45), new Vector3(0.5f, 0.5f, 3)), Vector3.UnitX, new Vector3(1, 0.5f, 0));

        [TestMethod]
        public void ContactPoint_CapsuleLyingOnAFace_IsTheMiddleOfThePartOverTheFace() =>
            AssertContactPoint(_cube, Capsule(new Vector3(1.5f, 0.5f, 0), Vector3.UnitY, 1, 0.5f), Vector3.UnitX, new Vector3(1, 0.25f, 0));

        [TestMethod]
        public void ContactPoint_ParallelCapsulesSideBySide_IsTheMiddleOfTheirOverlap() =>
            AssertContactPoint(Capsule(Vector3.Zero, Vector3.UnitZ, 2, 0.5f), Capsule(new Vector3(1, 0, 1), Vector3.UnitZ, 2, 0.5f), Vector3.UnitX, new Vector3(0.5f, 0, 0.5f));

        [TestMethod]
        public void ContactPoint_CrossingCapsules_IsWhereTheyCross() =>
            AssertContactPoint(Capsule(Vector3.Zero, Vector3.UnitZ, 2, 0.5f), Capsule(new Vector3(1, 0.3f, 0.4f), Vector3.UnitY, 2, 0.5f), Vector3.UnitX, new Vector3(0.5f, 0, 0.4f));

        [TestMethod]
        public void ContactPoint_SphereOnAFace_IsBelowItsCentre() =>
            AssertContactPoint(_cube, Sphere(2, 0.3f, 0.2f, 1), Vector3.UnitX, new Vector3(1, 0.3f, 0.2f));

        [TestMethod]
        public void ContactPoint_CornerOnAFace_IsTheCorner() =>
            AssertContactPoint(_cube, Box(new Vector3(1 + MathF.Sqrt(3) * 0.5f, 0.2f, 0.1f), Quaternion.CreateFromRotationMatrix(CornerFirst()), new Vector3(0.5f)), Vector3.UnitX,
                new Vector3(1, 0.2f, 0.1f));

        [TestMethod]
        public void ContactPoint_FacesWhoseCornersLieOnTheOtherFacesEdges_IsTheMiddleOfThePatchEitherWayRound()
        {
            // A face turned 45° in the plane of the other: two of its corners lie exactly on the other face's edge, next to a corner outside it. The patch is
            // a triangle, and a corner counted twice would pull the point toward it.
            Vector3 diamond = new(1, MathF.Sqrt(2) / 2, MathF.Sqrt(2) / 2);
            Quaternion turned = About(Vector3.UnitX, 45);
            AssertContactPoint(_cube, Box(new Vector3(2, 1, 0), turned, diamond), Vector3.UnitX, new Vector3(1, 2f / 3, 0));
            AssertContactPoint(_cube, Box(new Vector3(2, -1, 0), turned, diamond), Vector3.UnitX, new Vector3(1, -2f / 3, 0));
            AssertContactPoint(_cube, Box(new Vector3(2, 0, 1), turned, diamond), Vector3.UnitX, new Vector3(1, 0, 2f / 3));
            AssertContactPoint(_cube, Box(new Vector3(2, 1, 1), new Vector3(1, 0.5f, 0.5f)), Vector3.UnitX, new Vector3(1, 0.75f, 0.75f));

            WorldPrimitive skew = Box(new Vector3(2, 1.2f, 0.3f), About(Vector3.UnitX, 30), new Vector3(1, 0.6f, 0.9f));
            AreNear(PrimitiveMath.ContactPoint(_cube, skew, Vector3.UnitX), PrimitiveMath.ContactPoint(skew, _cube, -Vector3.UnitX), 1e-4f, "either way round");
        }

        /// <summary>Asserts the point both ways round, as the pair search may meet the two primitives in either order.</summary>
        private static void AssertContactPoint(WorldPrimitive a, WorldPrimitive b, Vector3 normal, Vector3 expected)
        {
            AreNear(expected, PrimitiveMath.ContactPoint(a, b, normal), 1e-4f, "A first");
            AreNear(expected, PrimitiveMath.ContactPoint(b, a, -normal), 1e-4f, "B first");
        }

        /// <summary>A rotation that turns the corner (−1, −1, −1) of a box to point along −X.</summary>
        private static Matrix4x4 CornerFirst()
        {
            Vector3 x = Vector3.Normalize(Vector3.One), y = Vector3.Normalize(new Vector3(-1, 1, 0)), z = Vector3.Cross(x, y);
            return new Matrix4x4(x.X, y.X, z.X, 0, x.Y, y.Y, z.Y, 0, x.Z, y.Z, z.Z, 0, 0, 0, 0, 1);
        }
    }
}
