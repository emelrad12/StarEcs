using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

/// <summary>What registration works out from a hull's points.</summary>
public class HullDataTest
{
    /// <summary>
    /// A closed convex solid: Euler's formula holds, every face lies on its plane with nothing beyond it, every point given is held, and the corners reach as far as
    /// the points do.
    /// </summary>
    private static void AssertSound(HullData hull, IReadOnlyList<Vector3> points, float slack, string what)
    {
        Assert.AreEqual(2, hull.CornerCount - hull.EdgeCount + hull.FaceCount, $"{what}: {hull.CornerCount} corners, {hull.EdgeCount} edges, {hull.FaceCount} faces");
        int sides = 0;
        for (int index = 0; index < hull.FaceCount; index++)
        {
            (Vector3 normal, float offset) = hull.Face(index);
            ReadOnlySpan<byte> loop = hull.FaceCorners(index);
            Assert.AreEqual(1f, normal.Length(), 1e-5f, $"{what}: face {index}'s normal");
            Assert.IsGreaterThanOrEqualTo(3, loop.Length, $"{what}: face {index}");
            sides += loop.Length;
            Vector3 area = Vector3.Zero;
            for (int corner = 0; corner < loop.Length; corner++)
            {
                Vector3 at = hull.Corner(loop[corner]);
                Assert.AreEqual(offset, Vector3.Dot(normal, at), slack, $"{what}: corner {corner} of face {index} lies on it");
                area += Vector3.Cross(at, hull.Corner(loop[(corner + 1) % loop.Length]));
            }

            Assert.IsGreaterThan(0f, Vector3.Dot(area, normal), $"{what}: face {index}'s corners go around it with its normal outward");
            foreach (Vector3 point in points) Assert.IsLessThanOrEqualTo(offset + slack, Vector3.Dot(normal, point - hull.Centre), $"{what}: {point} is not beyond face {index}");
        }

        Assert.AreEqual(2 * hull.EdgeCount, sides, $"{what}: every edge has two faces");
        foreach (Vector3 point in points) Assert.IsLessThanOrEqualTo(hull.BoundRadius * 1.00001f, Vector3.Distance(hull.Centre, point), $"{what}: the bound holds {point}");
        AssertReaches(hull, points, slack, what);
    }

    /// <summary>
    /// That no end of the solid is missing. Planes that hold every point do not show it: where two faces run out to a point, the solid can end short of it with
    /// the same planes. So the corners themselves must reach as far as the points do, along the line from every point to every other.
    /// </summary>
    private static void AssertReaches(HullData hull, IReadOnlyList<Vector3> points, float slack, string what)
    {
        Vector3[] corners = [.. Enumerable.Range(0, hull.CornerCount).Select(hull.Corner)], around = [.. points.Select(point => point - hull.Centre)];
        foreach (Vector3 to in around)
        foreach (Vector3 from in around)
        {
            if (to == from) continue;
            Vector3 along = Vector3.Normalize(to - from);
            float most = Vector3.Dot(to, along), reached = float.NegativeInfinity;
            foreach (Vector3 corner in corners) reached = MathF.Max(reached, Vector3.Dot(corner, along));
            Assert.IsLessThanOrEqualTo(reached + slack, most, $"{what}: the corners reach {to} along {along}");
        }
    }

    [TestClass]
    public class Around : HullDataTest
    {
        [TestMethod]
        public void Around_CornersOfABox_GivesSixFacesAndTwelveEdges()
        {
            Vector3[] points = TestHulls.BoxCorners(new Vector3(10, 20, 30), About(Vector3.UnitZ, 30), new Vector3(1, 2, 3));

            HullData hull = HullData.Around(points)!;

            AssertSound(hull, points, 1e-4f, "box");
            Assert.AreEqual((8, 6, 12), (hull.CornerCount, hull.FaceCount, hull.EdgeCount));
            AreNear(new Vector3(10, 20, 30), hull.Centre, 1e-5f, "centre");
            Assert.AreEqual(MathF.Sqrt(14), hull.BoundRadius, 1e-4f);
        }

        [TestMethod]
        public void Around_Tetrahedron_KeepsItsFourFaces()
        {
            Vector3[] points = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];

            HullData hull = HullData.Around(points)!;

            AssertSound(hull, points, 1e-6f, "tetrahedron");
            Assert.AreEqual((4, 4, 6), (hull.CornerCount, hull.FaceCount, hull.EdgeCount));
        }

        [TestMethod]
        public void Around_PointsInsideOnFacesOnEdgesAndTwice_ChangeNothing()
        {
            Vector3[] corners = TestHulls.BoxCorners(new Vector3(2));
            Vector3[] more = [.. corners, Vector3.Zero, new(1, 0.5f, 0.3f), new(2, 0.5f, 0.3f), new(-2, 0, 0), new(2, 2, 1), new(0, -2, -2), corners[3], corners[7]];

            HullData expected = HullData.Around(corners)!, hull = HullData.Around(more)!;

            AssertSound(hull, more, 1e-5f, "box with more points");
            Assert.AreEqual((8, 6, 12), (hull.CornerCount, hull.FaceCount, hull.EdgeCount));
            Assert.AreEqual(expected.Centre, hull.Centre);
            Assert.AreEqual(expected.BoundRadius, hull.BoundRadius);
        }

        [TestMethod]
        public void Around_GridOfPointsOverABox_MergesEachSideIntoOneFace()
        {
            Vector3[] points = [.. from x in Enumerable.Range(0, 4) from y in Enumerable.Range(0, 4) from z in Enumerable.Range(0, 4) select new Vector3(x, y * 0.1f, z * 3.3f)];

            HullData hull = HullData.Around(points)!;

            AssertSound(hull, points, 1e-5f, "grid");
            Assert.AreEqual((8, 6, 12), (hull.CornerCount, hull.FaceCount, hull.EdgeCount));
        }

        [TestMethod]
        public void Around_LongPrism_GivesEndFacesWithEveryCorner()
        {
            Vector3[] points = TestHulls.Prism(32, 5, 200);

            HullData hull = HullData.Around(points)!;

            AssertSound(hull, points, 1e-3f, "prism");
            Assert.AreEqual((64, 34, 96), (hull.CornerCount, hull.FaceCount, hull.EdgeCount));
            Assert.AreEqual(32, Enumerable.Range(0, hull.FaceCount).Max(face => hull.FaceCorners(face).Length));
        }

        [TestMethod]
        public void Around_RandomPoints_GivesASoundSolid()
        {
            var random = new Random(5);
            for (int round = 0; round < 400; round++)
            {
                // Solids from a pebble to a kilometre, round to nearly flat, and up to a kilometre from the body's origin.
                float size = 0.01f * MathF.Pow(1e5f, (float)random.NextDouble());
                var shape = new Vector3(size, size * (0.02f + 0.98f * (float)random.NextDouble()), size * (0.02f + 0.98f * (float)random.NextDouble()));
                Quaternion turn = TestHulls.Turn(random);
                Vector3 centre = TestHulls.Direction(random) * (size * 3 * (float)random.NextDouble());
                Vector3[] points = [.. TestHulls.Cloud(random, random.Next(6, 65), shape, onSurface: round % 2 == 0).Select(point => centre + Vector3.Transform(point, turn))];

                HullData? hull = HullData.Around(points);

                Assert.IsNotNull(hull, $"round {round}");
                AssertSound(hull, points, 1e-4f * size, $"round {round}, {points.Length} points of size {size}");
            }
        }

        [TestMethod]
        public void Around_NearlyFlatSidesFromRounding_GivesASoundSolid()
        {
            // Points of a turned box's sides, each off its side by no more than a float's rounding: the sides must merge, not break up into slivers.
            var random = new Random(6);
            for (int round = 0; round < 200; round++)
            {
                Vector3 half = new Vector3(0.1f + 50 * (float)random.NextDouble(), 0.1f + 50 * (float)random.NextDouble(), 0.1f + (float)random.NextDouble());
                Quaternion turn = TestHulls.Turn(random);
                Vector3 centre = TestHulls.Direction(random) * 300;
                Vector3[] points =
                [
                    .. TestHulls.BoxCorners(centre, turn, half),
                    .. Enumerable.Range(0, 56).Select(_ =>
                    {
                        Vector3 on = new Vector3((float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1);
                        on = random.Next(3) switch { 0 => on with { X = MathF.Sign(on.X) }, 1 => on with { Y = MathF.Sign(on.Y) }, _ => on with { Z = MathF.Sign(on.Z) } };
                        return centre + Vector3.Transform(on * half, turn);
                    }),
                ];

                HullData? hull = HullData.Around(points);

                Assert.IsNotNull(hull, $"round {round}");
                AssertSound(hull, points, 0.003f, $"round {round}");
                Assert.AreEqual((8, 6), (hull.CornerCount, hull.FaceCount), $"round {round}");
            }
        }

        [TestMethod]
        public void Around_FinelyRoundedPrismSquashedAnyWay_GivesASoundSolid()
        {
            // Corners a hair apart on a curve bend away from their neighbours' plane by about what rounding does, so no limit tells flat from round everywhere.
            var random = new Random(15);
            for (int round = 0; round < 2000; round++)
            {
                float size = MathF.Pow(10, 5 * (float)random.NextDouble() - 2);
                Vector3 squash = new Vector3(1, MathF.Pow(10, -2.5f * (float)random.NextDouble()), MathF.Pow(10, -2.5f * (float)random.NextDouble())) * size;
                Quaternion turn = TestHulls.Turn(random);
                Vector3[] points =
                [
                    .. Enumerable.Range(0, random.Next(20, 65)).Select(index =>
                        Vector3.Transform(new Vector3(MathF.Cos(index * 0.7f), random.Next(2) * 2 - 1, MathF.Sin(index * 0.7f)) * squash, turn)),
                ];

                HullData? hull = HullData.Around(points);

                Assert.IsNotNull(hull, $"round {round}");
                AssertSound(hull, points, 1e-4f * size, $"round {round}, {points.Length} points of size {size}");
            }
        }

        [TestMethod]
        [DataRow("blade")]
        [DataRow("lens")]
        [DataRow("wedge")]
        [DataRow("drum")]
        [DataRow("cloud")]
        public void Around_ThinSolid_KeepsItsSharpEnds(string kind)
        {
            // Toward a sharp end the two broad sides come closer to each other than the slack a face allows, and are still two sides.
            var random = new Random(16);
            int solids = 0;
            for (int round = 0; round < 500; round++)
            {
                float size = MathF.Pow(10, 4 * (float)random.NextDouble() - 1), thickness = MathF.Pow(10, -5 + 3 * (float)random.NextDouble());
                Quaternion turn = TestHulls.Turn(random);
                Vector3[] points = [.. Thin(kind, random, random.Next(6, 50), thickness).Select(point => Vector3.Transform(point, turn) * size)];

                if (HullData.Around(points) is not { } hull) continue;
                solids++;
                AssertSound(hull, points, 1e-4f * size, $"round {round}, {points.Length} points of size {size}, {thickness} thick");
            }

            Assert.IsGreaterThan(250, solids, "most are thick enough to be solids");
        }

        /// <summary>Points of a thin solid about 1 m in radius, broad along X and Y.</summary>
        private static IEnumerable<Vector3> Thin(string kind, Random random, int count, float thickness)
        {
            for (int index = 0; index < count; index++)
            {
                float x = 2 * (float)random.NextDouble() - 1, y = 2 * (float)random.NextDouble() - 1, side = random.Next(2) * 2 - 1;
                float angle = MathF.Tau * (float)random.NextDouble(), radius = MathF.Sqrt((float)random.NextDouble()), width = 0.3f * (1 - MathF.Abs(x));
                yield return kind switch
                {
                    "blade" when index < 2 => new Vector3(2 * index - 1, 0, 0),
                    "blade" => new Vector3(x, random.Next(2) == 0 ? width : -width, side * width * thickness),
                    "lens" => new Vector3(radius * MathF.Cos(angle), radius * MathF.Sin(angle), side * (1 - radius * radius) * thickness),
                    "wedge" => new Vector3(x, y, side * (1 + x) * thickness / 2),
                    "drum" => new Vector3(MathF.Cos(angle), MathF.Sin(angle), side * thickness),
                    _ => new Vector3(x, y, (2 * (float)random.NextDouble() - 1) * thickness),
                };
            }
        }

        [TestMethod]
        [DataRow("all in one plane")]
        [DataRow("all on one line")]
        [DataRow("all at one point")]
        public void Around_PointsInOnePlane_GivesNull(string kind)
        {
            Vector3[] points = kind switch
            {
                "all in one plane" => [.. TestHulls.Prism(6, 3, 0).Select(point => Vector3.Transform(point, About(Vector3.UnitX, 25)) + new Vector3(5))],
                "all on one line" => [.. Enumerable.Range(0, 5).Select(index => new Vector3(1, 2, 3) * index)],
                _ => [.. Enumerable.Repeat(new Vector3(1, 2, 3), 5)],
            };

            Assert.IsNull(HullData.Around(points));
        }
    }

    [TestClass]
    public class Box : HullDataTest
    {
        [TestMethod]
        [DataRow(1f, 2f, 3f)]
        [DataRow(100f, 100f, 1e-4f)]
        [DataRow(1e-3f, 1e-3f, 1e-3f)]
        public void Box_AnyExtents_GivesTheBox(float x, float y, float z)
        {
            HullData box = HullData.Box(new Vector3(x, y, z));

            AssertSound(box, TestHulls.BoxCorners(new Vector3(x, y, z)), 1e-6f, "box");
            Assert.AreEqual((8, 6, 12), (box.CornerCount, box.FaceCount, box.EdgeCount));
            Assert.AreEqual(Vector3.Zero, box.Centre);
            Assert.AreEqual(new Vector3(x, y, z), box.HalfExtents);
        }
    }
}
