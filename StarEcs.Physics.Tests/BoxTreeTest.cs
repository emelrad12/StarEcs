using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>The body index, checked against brute force on random scenes.</summary>
public class BoxTreeTest
{
    /// <summary>Item counts around the padding and level boundaries of a four-wide tree.</summary>
    private static readonly int[] Counts = [1, 2, 3, 4, 5, 7, 8, 15, 16, 17, 63, 64, 65, 255, 256, 257, 1000, 4097];

    private static readonly Bounds Everything = Cube(0, 0, 0, 1e9);

    private readonly BoxTree _tree = new();

    private static Bounds Cube(double x, double y, double z, double half) => new(new Double3(x - half, y - half, z - half), new Double3(x + half, y + half, z + half));

    /// <summary>A scene of boxes; <see cref="Build"/> puts it in the tree.</summary>
    private sealed class Scene(int count)
    {
        public readonly Bounds[] Boxes = new Bounds[count];
        public int Count => Boxes.Length;

        public void Set(int item, double x, double y, double z, double half) => Boxes[item] = Cube(x, y, z, half);

        public Double3 Centre(int item) => (Boxes[item].Min + Boxes[item].Max) * 0.5;

        /// <summary>
        /// Boxes with centres spread over <paramref name="spread"/> around <paramref name="centre"/> and sizes from <paramref name="smallest"/> to
        /// <paramref name="largest"/>, evenly in log scale.
        /// </summary>
        public static Scene Random(int count, int seed, double spread, double smallest = 1, double largest = 1, double centre = 0)
        {
            var random = new Random(seed);
            var scene = new Scene(count);
            for (int item = 0; item < count; item++)
            {
                double half = smallest * Math.Pow(largest / smallest, random.NextDouble());
                scene.Set(item, centre + (random.NextDouble() - 0.5) * spread, centre + (random.NextDouble() - 0.5) * spread, centre + (random.NextDouble() - 0.5) * spread, half);
            }

            return scene;
        }
    }

    private void Build(Scene scene) => _tree.Build(scene.Boxes);

    private int[] QueryBox(Bounds query)
    {
        var visitor = new CollectBoxes([]);
        _tree.QueryBox(query, ref visitor);
        return [.. visitor.Items.Order()];
    }

    private static int[] BruteBox(Scene scene, Bounds query) => [.. Enumerable.Range(0, scene.Count).Where(item => Overlap(scene.Boxes[item], query))];

    private static bool Overlap(Bounds a, Bounds b) =>
        a.Min.X <= b.Max.X && a.Max.X >= b.Min.X && a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;

    private int[] QueryRay(double ox, double oy, double oz, double dx, double dy, double dz, double radius, double latest = 1)
    {
        var visitor = new CollectRays([]);
        _tree.QueryRay(ox, oy, oz, dx, dy, dz, radius, latest, ref visitor);
        return [.. visitor.Items.Order()];
    }

    /// <summary>Whether the segment from the origin along the direction, up to <paramref name="latest"/>, passes through the box grown by the radius.</summary>
    private static bool Reaches(Scene scene, int item, double ox, double oy, double oz, double dx, double dy, double dz, double radius, double latest)
    {
        double enter = 0, leave = latest;
        (Double3 min, Double3 max) = scene.Boxes[item];
        return Slab(min.X - radius, max.X + radius, ox, dx, ref enter, ref leave) && Slab(min.Y - radius, max.Y + radius, oy, dy, ref enter, ref leave)
            && Slab(min.Z - radius, max.Z + radius, oz, dz, ref enter, ref leave);
    }

    private static bool Slab(double min, double max, double origin, double direction, ref double enter, ref double leave)
    {
        if (direction == 0) return origin >= min && origin <= max;
        double first = (min - origin) / direction, second = (max - origin) / direction;
        enter = Math.Max(enter, Math.Min(first, second));
        leave = Math.Min(leave, Math.Max(first, second));
        return enter <= leave;
    }

    private static int[] BruteRay(Scene scene, double ox, double oy, double oz, double dx, double dy, double dz, double radius, double latest = 1) =>
        [.. Enumerable.Range(0, scene.Count).Where(item => Reaches(scene, item, ox, oy, oz, dx, dy, dz, radius, latest))];

    private struct CollectBoxes(List<int> items) : IBoxVisitor
    {
        public readonly List<int> Items = items;

        public readonly void Visit(int item) => Items.Add(item);
    }

    private struct CollectRays(List<int> items) : IRayVisitor
    {
        public readonly List<int> Items = items;

        public readonly double Visit(int item, double latest)
        {
            Items.Add(item);
            return latest;
        }
    }

    [TestClass]
    public class QueryBoxes : BoxTreeTest
    {
        [TestMethod]
        public void QueryBox_EmptyTree_VisitsNothing()
        {
            _tree.Build([]);

            Assert.IsEmpty(QueryBox(Everything));
        }

        [TestMethod]
        public void QueryBox_RandomScenesOfEveryCount_VisitsExactlyTheOverlappingItemsOnce()
        {
            foreach (int count in Counts)
            {
                Scene scene = Scene.Random(count, count, 100, 0.5, 3);
                Build(scene);
                var random = new Random(count + 1);
                for (int query = 0; query < 50; query++)
                {
                    double x = (random.NextDouble() - 0.5) * 120, y = (random.NextDouble() - 0.5) * 120, z = (random.NextDouble() - 0.5) * 120, half = random.NextDouble() * 20;
                    Assert.AreSequenceEqual(BruteBox(scene, Cube(x, y, z, half)), QueryBox(Cube(x, y, z, half)), $"{count} items, query {query}");
                }
            }
        }

        [TestMethod]
        public void QueryBox_EverythingQueried_VisitsEveryItemOnce()
        {
            foreach (int count in Counts)
            {
                Build(Scene.Random(count, count, 100));

                Assert.AreSequenceEqual(Enumerable.Range(0, count).ToArray(), QueryBox(Everything), $"{count} items");
            }
        }

        [TestMethod]
        public void QueryBox_SizesFromTenthOfAMetreToHundredKilometresFarFromTheOrigin_MatchesBruteForce()
        {
            Scene scene = Scene.Random(3000, 7, 2e7, 0.05, 5e4, centre: 3e12);
            Build(scene);
            var random = new Random(8);
            for (int query = 0; query < 200; query++)
            {
                (double x, double y, double z) = scene.Centre(random.Next(scene.Count));
                double half = Math.Pow(10, random.NextDouble() * 6 - 1);
                Assert.AreSequenceEqual(BruteBox(scene, Cube(x, y, z, half)), QueryBox(Cube(x, y, z, half)), $"query {query}");
            }
        }

        [TestMethod]
        public void QueryBox_ManyBoxesAtOnePoint_VisitsAllOfThem()
        {
            var scene = new Scene(300);
            for (int item = 0; item < scene.Count; item++) scene.Set(item, 5, 5, 5, 1);
            Build(scene);

            Assert.HasCount(300, QueryBox(Cube(5, 5, 5, 0)));
            Assert.IsEmpty(QueryBox(Cube(7.5, 7.5, 7.5, 0.5)));
        }

        [TestMethod]
        public void QueryBox_TouchingFaces_CountAsOverlapping()
        {
            var scene = new Scene(1);
            scene.Set(0, 0, 0, 0, 1);
            Build(scene);

            Assert.HasCount(1, QueryBox(new Bounds(new Double3(1, -5, -5), new Double3(2, 5, 5))));
        }

        [TestMethod]
        public void QueryBox_SmallerSceneAfterALargerOne_SeesOnlyTheNewScene()
        {
            Build(Scene.Random(1000, 1, 100));
            Scene small = Scene.Random(5, 2, 100);
            Build(small);

            Assert.AreSequenceEqual(Enumerable.Range(0, 5).ToArray(), QueryBox(Everything));
        }

        [TestMethod]
        public void Extend_GrownItem_IsFoundWhereItGrewTo()
        {
            foreach (int count in Counts)
            {
                Scene scene = Scene.Random(count, count, 100);
                Build(scene);
                int item = count / 2;

                _tree.Extend(item, Cube(500.5, 500.5, 500.5, 0.5));

                Assert.AreSequenceEqual(new[] { item }, QueryBox(Cube(500.5, 500.5, 500.5, 1.5)), $"{count} items");
                Assert.Contains(item, QueryBox(scene.Boxes[item]));
            }
        }
    }

    [TestClass]
    public class QueryRays : BoxTreeTest
    {
        [TestMethod]
        public void QueryRay_RandomScenesOfEveryCount_VisitsExactlyTheReachedItemsOnce()
        {
            foreach (int count in Counts)
            {
                Scene scene = Scene.Random(count, count, 100, 0.5, 3);
                Build(scene);
                var random = new Random(count + 2);
                for (int query = 0; query < 50; query++)
                {
                    double ox = (random.NextDouble() - 0.5) * 150, oy = (random.NextDouble() - 0.5) * 150, oz = (random.NextDouble() - 0.5) * 150;
                    double dx = (random.NextDouble() - 0.5) * 200, dy = (random.NextDouble() - 0.5) * 200, dz = (random.NextDouble() - 0.5) * 200;
                    double radius = query % 2 == 0 ? 0 : random.NextDouble() * 3;
                    Assert.AreSequenceEqual(BruteRay(scene, ox, oy, oz, dx, dy, dz, radius), QueryRay(ox, oy, oz, dx, dy, dz, radius), $"{count} items, ray {query}");
                }
            }
        }

        [TestMethod]
        public void QueryRay_AxisAlignedRays_MatchBruteForce()
        {
            Scene scene = Scene.Random(500, 3, 100, 0.5, 3);
            Build(scene);
            var random = new Random(4);
            for (int query = 0; query < 300; query++)
            {
                double ox = (random.NextDouble() - 0.5) * 150, oy = (random.NextDouble() - 0.5) * 150, oz = (random.NextDouble() - 0.5) * 150;
                double length = (random.NextDouble() - 0.5) * 400;
                (double dx, double dy, double dz) = (query % 3) switch { 0 => (length, 0.0, 0.0), 1 => (0.0, length, 0.0), _ => (0.0, 0.0, length) };
                Assert.AreSequenceEqual(BruteRay(scene, ox, oy, oz, dx, dy, dz, 0), QueryRay(ox, oy, oz, dx, dy, dz, 0), $"ray {query}");
            }
        }

        [TestMethod]
        public void QueryRay_AxisAlignedRayAlongABoxFace_ReachesTheBox()
        {
            // The ray runs along X in the plane of the box's face y = 1, so its Y slab has zero width and its origin lies on the plane.
            var scene = new Scene(1);
            scene.Set(0, 10, 0, 0, 1);
            Build(scene);

            Assert.AreSequenceEqual([0], QueryRay(0, 1, 0, 20, 0, 0, 0));
            Assert.AreSequenceEqual([0], QueryRay(0, -1, 1, 20, 0, 0, 0));
        }

        [TestMethod]
        public void QueryRay_EachAxisDirectionWithSignedZerosAlongEveryFace_ReachesEveryBox()
        {
            // A direction such as -UnitX is (-1, -0, -0): the zero components carry the sign, and a ray in a face plane must reach the box either way. The
            // boxes line up along the ray's axis and share the other two ranges, so the internal nodes above them lie on the same face planes.
            foreach (int count in new[] { 1, 64 })
            for (int axis = 0; axis < 3; axis++)
            foreach (double sign in new[] { 1.0, -1.0 })
            for (int face = 0; face < 4; face++)
            {
                var scene = new Scene(count);
                for (int item = 0; item < count; item++)
                {
                    double[] centre = [0, 0, 0];
                    centre[axis] = 10 * item;
                    scene.Set(item, centre[0], centre[1], centre[2], 1);
                }

                Build(scene);
                double[] origin = [0, 0, 0], direction = [0, 0, 0];
                origin[axis] = -sign * 1000;
                origin[(axis + 1 + face / 2) % 3] = face % 2 == 0 ? 1 : -1;
                for (int component = 0; component < 3; component++) direction[component] = sign * (component == axis ? 3000 : 0);

                int[] reached = QueryRay(origin[0], origin[1], origin[2], direction[0], direction[1], direction[2], 0);
                            Assert.AreSequenceEqual(Enumerable.Range(0, count).ToArray(), reached, $"{count} boxes, axis {axis}, sign {sign}, face {face}");
            }
        }

        [TestMethod]
        public void QueryRay_ZeroLength_ReachesOnlyBoxesAroundTheOrigin()
        {
            Scene scene = Scene.Random(200, 5, 50, 0.5, 3);
            Build(scene);

            Assert.AreSequenceEqual(BruteRay(scene, 1, 2, 3, 0, 0, 0, 0.5), QueryRay(1, 2, 3, 0, 0, 0, 0.5));
        }

        [TestMethod]
        public void QueryRay_LatestBelowOne_StopsThere()
        {
            Scene scene = Scene.Random(500, 6, 100, 0.5, 3);
            Build(scene);

            Assert.AreSequenceEqual(BruteRay(scene, -60, 0, 0, 120, 0.1, 0.2, 1, 0.4), QueryRay(-60, 0, 0, 120, 0.1, 0.2, 1, 0.4));
        }

        [TestMethod]
        public void QueryRay_LongRaysFarFromTheOrigin_MatchBruteForce()
        {
            Scene scene = Scene.Random(2000, 9, 2e6, 0.05, 5e4, centre: -4e11);
            Build(scene);
            var random = new Random(10);
            for (int query = 0; query < 100; query++)
            {
                (double tx, double ty, double tz) = scene.Centre(random.Next(scene.Count));
                double ox = tx - 50_000, oy = ty + (random.NextDouble() - 0.5) * 100, oz = tz + (random.NextDouble() - 0.5) * 100;
                Assert.AreSequenceEqual(BruteRay(scene, ox, oy, oz, 100_000, 0, 0, 0.1), QueryRay(ox, oy, oz, 100_000, 0, 0, 0.1), $"ray {query}");
            }
        }

        [TestMethod]
        public void QueryRay_VisitorShortensTheSearch_StillFindsTheNearestItem()
        {
            Scene scene = Scene.Random(1000, 11, 100, 0.5, 3);
            Build(scene);
            var random = new Random(12);
            for (int query = 0; query < 100; query++)
            {
                double ox = (random.NextDouble() - 0.5) * 150, oy = (random.NextDouble() - 0.5) * 150, oz = (random.NextDouble() - 0.5) * 150;
                double dx = (random.NextDouble() - 0.5) * 200, dy = (random.NextDouble() - 0.5) * 200, dz = (random.NextDouble() - 0.5) * 200;
                var nearest = new Nearest(scene, ox, oy, oz, dx, dy, dz);
                _tree.QueryRay(ox, oy, oz, dx, dy, dz, 0, 1, ref nearest);

                double expected = Enumerable.Range(0, scene.Count).Select(item => nearest.Entry(item)).DefaultIfEmpty(double.PositiveInfinity).Min();
                Assert.AreEqual(expected, nearest.Time, $"ray {query}");
            }
        }

        [TestMethod]
        public void QueryRay_RowOfBoxesAlongTheRay_LooksAtNoneBehindTheFirstNode()
        {
            var scene = new Scene(500);
            for (int item = 0; item < scene.Count; item++) scene.Set(item, (item * 7919 % 500) * 10 + 10, 0, 0, 1);
            Build(scene);
            foreach (double way in new[] { 6000.0, -6000.0 })
            {
                var visited = new List<int>();
                var first = new FirstOnly(new Nearest(scene, way > 0 ? 0 : 6000, 0.1, 0.2, way, 0, 0), visited);

                _tree.QueryRay(way > 0 ? 0 : 6000, 0.1, 0.2, way, 0, 0, 0, 1, ref first);

                Assert.IsLessThanOrEqualTo(4, visited.Count, $"along {way}: the boxes looked at");
                Assert.Contains(way > 0 ? 10.0 : 5000.0, visited.Select(item => scene.Centre(item).X), $"along {way}: the first box");
            }
        }

        private struct FirstOnly(Nearest nearest, List<int> visited) : IRayVisitor
        {
            private Nearest _nearest = nearest;

            public double Visit(int item, double latest)
            {
                visited.Add(item);
                return _nearest.Visit(item, latest);
            }
        }

        [TestMethod]
        public void QueryRay_OriginOnFaceWithSubnormalDirection_FindsTheBox()
        {
            var scene = new Scene(1);
            scene.Set(0, 5, 5, 5, 5);
            Build(scene);

            Assert.AreSequenceEqual([0], QueryRay(0, 5, 5, -1e-320, 1, 0, 0));
            Assert.AreSequenceEqual([0], QueryRay(10, 5, 5, 1e-320, 1, 0, 0));
        }

        /// <summary>Keeps the earliest entry time of any reached box, and narrows the search to it, as a particle's ray cast does.</summary>
        private struct Nearest(Scene scene, double ox, double oy, double oz, double dx, double dy, double dz) : IRayVisitor
        {
            public double Time = double.PositiveInfinity;

            public readonly double Entry(int item)
            {
                double enter = 0, leave = 1;
                (Double3 min, Double3 max) = scene.Boxes[item];
                return Slab(min.X, max.X, ox, dx, ref enter, ref leave) && Slab(min.Y, max.Y, oy, dy, ref enter, ref leave) && Slab(min.Z, max.Z, oz, dz, ref enter, ref leave)
                    ? enter
                    : double.PositiveInfinity;
            }

            public double Visit(int item, double latest)
            {
                double entry = Entry(item);
                if (entry < Time) Time = entry;
                return Math.Min(latest, Time);
            }
        }
    }
}
