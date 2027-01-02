using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>What a primitive says of itself.</summary>
public class PrimitiveTest
{
    [TestClass]
    public class FindHullFaces
    {
        private static Vector3[] Corners(Vector3 least, Vector3 most) =>
            [.. Enumerable.Range(0, 8).Select(corner => new Vector3((corner & 1) == 0 ? least.X : most.X, (corner & 2) == 0 ? least.Y : most.Y, (corner & 4) == 0 ? least.Z : most.Z))];

        [TestMethod]
        public void FindHullFaces_CornersOfABoxAndAPointInside_GivesItsSixSidesInTheFrameOfTheBody()
        {
            var least = new Vector3(10, -4, 1);
            var most = new Vector3(14, 6, 3);

            Vector3[][] faces = Primitive.Hull((Vector3[])[.. Corners(least, most), new Vector3(12, 0, 2)]).FindHullFaces();

            Assert.HasCount(6, faces);
            Assert.AreSequenceEqual(Corners(least, most).OrderBy(Key).ToArray(), faces.SelectMany(face => face).Distinct().OrderBy(Key).ToArray());
            foreach (Vector3[] face in faces) Assert.HasCount(4, face);

            static (float, float, float) Key(Vector3 corner) => (corner.X, corner.Y, corner.Z);
        }

        [TestMethod]
        public void FindHullFaces_AnyHull_GoesRoundEachFaceCounterClockwiseAsSeenFromOutside()
        {
            Vector3[] points = [new(20, 0, 0), new(26, 0, 0), new(20, 8, 0), new(21, 1, 5)];

            Vector3[][] faces = Primitive.Hull(points).FindHullFaces();

            Assert.HasCount(4, faces);
            Vector3 middle = points.Aggregate(Vector3.Add) / points.Length;
            foreach (Vector3[] face in faces) Assert.IsGreaterThan(0f, Vector3.Dot(Vector3.Cross(face[1] - face[0], face[2] - face[0]), face[0] - middle));
        }

        [TestMethod]
        public void FindHullFaces_AnotherKind_Throws() =>
            Assert.ThrowsExactly<InvalidOperationException>(() => Primitive.Box(Vector3.Zero, Quaternion.Identity, Vector3.One).FindHullFaces());

        [TestMethod]
        [DataRow(3, 1f, DisplayName = "Too few points")]
        [DataRow(65, 1f, DisplayName = "Too many points")]
        [DataRow(8, 0f, DisplayName = "All in one plane")]
        [DataRow(8, float.NaN, DisplayName = "Not finite")]
        public void FindHullFaces_PointsThatARegistryRefuses_Throws(int count, float height)
        {
            Vector3[] points = [.. Enumerable.Range(0, count).Select(index => new Vector3(MathF.Cos(index), MathF.Sin(index), index % 2 * height))];

            Assert.ThrowsExactly<ArgumentException>(() => new ShapeRegistry().Register(new ShapeDefinition(new[] { Primitive.Hull(points) }, 0, 0)));
            Assert.ThrowsExactly<InvalidOperationException>(() => Primitive.Hull(points).FindHullFaces());
        }
    }
}
