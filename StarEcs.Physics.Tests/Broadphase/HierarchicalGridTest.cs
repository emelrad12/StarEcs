using System.Numerics;

namespace StarEcs.Physics.Tests.Broadphase;

[TestClass]
public sealed class HierarchicalGridTest
{
    private static Aabb Box(float minX, float minY, float maxX, float maxY) => new(new(minX, minY), new(maxX, maxY));

    private static HierarchicalGrid Built(float baseCellSize, params Aabb[] bounds)
    {
        HierarchicalGrid grid = new(baseCellSize);
        grid.Build(bounds);
        return grid;
    }

    private static List<ProxyPair> AllPairs(HierarchicalGrid grid)
    {
        AcceptAll rule = default;
        List<ProxyPair> pairs = [];
        grid.FindAllPairs(ref rule, pairs);
        return pairs;
    }

    private static Aabb[] RandomScene(int seed, int count)
    {
        Random random = new(seed);
        var bounds = new Aabb[count];
        for (var index = 0; index < count; index++)
        {
            // Sizes span three orders of magnitude, like fighters next to stations.
            var size = MathF.Pow(10, -1.3f + 3 * random.NextSingle());
            Vector2 min = new(-100 + 200 * random.NextSingle(), -100 + 200 * random.NextSingle());
            bounds[index] = new(min, min + new Vector2(size, size * (0.5f + random.NextSingle())));
        }

        return bounds;
    }

    private static bool SegmentTouches(Aabb box, Vector2 start, Vector2 end)
    {
        // Independent oracle: sample-free slab test written per axis.
        var low = 0f;
        var high = 1f;
        for (var axis = 0; axis < 2; axis++)
        {
            var origin = axis == 0 ? start.X : start.Y;
            var delta = axis == 0 ? end.X - start.X : end.Y - start.Y;
            var min = axis == 0 ? box.Min.X : box.Min.Y;
            var max = axis == 0 ? box.Max.X : box.Max.Y;
            if (delta == 0)
            {
                if (origin < min || origin > max)
                {
                    return false;
                }

                continue;
            }

            var t1 = (min - origin) / delta;
            var t2 = (max - origin) / delta;
            low = MathF.Max(low, MathF.Min(t1, t2));
            high = MathF.Min(high, MathF.Max(t1, t2));
        }

        return low <= high;
    }

    private struct AcceptAll : IProxyPairRule
    {
        public bool Accepts(int first, int second) => true;
    }

    private struct RejectFirstWithThird : IProxyPairRule
    {
        public bool Accepts(int first, int second) => !(first == 0 && second == 2);
    }

    [TestClass]
    public sealed class FindPairs
    {
        [TestMethod]
        public void FindPairs_EmptyGrid_ReturnsNoPairs() => Assert.IsEmpty(AllPairs(Built(1)));

        [TestMethod]
        public void FindPairs_TwoOverlappingProxies_ReturnsOnePair() =>
            CollectionAssert.AreEqual(new[] { new ProxyPair(0, 1) }, AllPairs(Built(1, Box(0, 0, 0.5f, 0.5f), Box(0.4f, 0.4f, 0.8f, 0.8f))));

        [TestMethod]
        public void FindPairs_ProxiesSharingSeveralCells_ReturnEachPairOnce() =>
            CollectionAssert.AreEqual(new[] { new ProxyPair(0, 1) }, AllPairs(Built(1, Box(0.5f, 0.5f, 1.4f, 1.4f), Box(0.6f, 0.6f, 1.5f, 1.5f))));

        [TestMethod]
        public void FindPairs_SmallAndHugeProxyOnDifferentLevels_ReturnsPairOnce()
        {
            // The small proxy sits on a coarse-cell boundary inside the huge one.
            HierarchicalGrid grid = Built(1, Box(-60, -60, 60, 60), Box(63.9f, -0.05f, 64.05f, 0.05f), Box(-0.05f, -0.05f, 0.05f, 0.05f));

            CollectionAssert.AreEqual(new[] { new ProxyPair(0, 2) }, AllPairs(grid));
        }

        [TestMethod]
        public void FindPairs_WidelySeparatedProxies_ReturnsNoPairs() =>
            Assert.IsEmpty(AllPairs(Built(1, Box(0, 0, 1, 1), Box(50, 50, 51, 51), Box(-500, 3, -499, 4), Box(1.2f, 0, 2, 1))));

        [TestMethod]
        public void FindPairs_NegativeCoordinates_FindsPairs() =>
            CollectionAssert.AreEqual(new[] { new ProxyPair(0, 1) }, AllPairs(Built(1, Box(-10.6f, -3.3f, -10.4f, -3.1f), Box(-10.5f, -3.2f, -10.3f, -3.0f))));

        [TestMethod]
        public void FindPairs_RandomScene_MatchesBruteForceReference()
        {
            Aabb[] bounds = RandomScene(42, 500);
            HashSet<ProxyPair> expected = [];
            for (var first = 0; first < bounds.Length; first++)
            {
                for (var second = first + 1; second < bounds.Length; second++)
                {
                    if (bounds[first].Overlaps(bounds[second]))
                    {
                        expected.Add(new(first, second));
                    }
                }
            }

            List<ProxyPair> pairs = AllPairs(Built(2, bounds));

            Assert.HasCount(expected.Count, pairs, "A pair was reported more than once or missed.");
            CollectionAssert.AreEquivalent(expected.ToList(), pairs);
        }

        [TestMethod]
        public void FindPairs_RejectedByPairRule_IsSkipped()
        {
            HierarchicalGrid grid = Built(1, Box(0, 0, 1, 1), Box(0.5f, 0, 1.5f, 1), Box(0.8f, 0, 1.8f, 1));
            RejectFirstWithThird rule = default;
            List<ProxyPair> pairs = [];

            grid.FindAllPairs(ref rule, pairs);

            CollectionAssert.AreEquivalent(new[] { new ProxyPair(0, 1), new ProxyPair(1, 2) }, pairs);
        }
    }

    [TestClass]
    public sealed class Build
    {
        [TestMethod]
        public void Build_EveryProxy_LivesOnLevelSpanningAtMostTwoByTwoCells()
        {
            Aabb[] bounds = RandomScene(7, 300);
            HierarchicalGrid grid = Built(0.5f, bounds);

            for (var proxy = 0; proxy < bounds.Length; proxy++)
            {
                var cellSize = grid.CellSize(grid.GetLevel(proxy));
                Assert.IsLessThanOrEqualTo(2, (int)MathF.Floor(bounds[proxy].Max.X / cellSize) - (int)MathF.Floor(bounds[proxy].Min.X / cellSize) + 1);
                Assert.IsLessThanOrEqualTo(2, (int)MathF.Floor(bounds[proxy].Max.Y / cellSize) - (int)MathF.Floor(bounds[proxy].Min.Y / cellSize) + 1);
                if (grid.GetLevel(proxy) > 0)
                {
                    var extent = MathF.Max(bounds[proxy].Max.X - bounds[proxy].Min.X, bounds[proxy].Max.Y - bounds[proxy].Min.Y);
                    Assert.IsGreaterThan(grid.CellSize(grid.GetLevel(proxy) - 1), extent, "The proxy would have fitted one level finer.");
                }
            }
        }

        [TestMethod]
        public void Build_Rebuilt_ForgetsPreviousProxies()
        {
            HierarchicalGrid grid = Built(1, Box(0, 0, 1, 1), Box(0.5f, 0.5f, 1.5f, 1.5f));

            grid.Build([Box(10, 10, 11, 11)]);

            Assert.IsEmpty(AllPairs(grid));
            Assert.AreEqual(1, grid.ProxyCount);
        }
    }

    [TestClass]
    public sealed class QueryAabb
    {
        [TestMethod]
        public void QueryAabb_MixedScene_ReturnsExactlyOverlappingProxies()
        {
            Aabb[] bounds = RandomScene(99, 400);
            HierarchicalGrid grid = Built(2, bounds);
            Aabb[] queries = [Box(-5, -5, 5, 5), Box(40, -80, 41, -79), Box(-1000, -1000, 1000, 1000), Box(-100, 0, 100, 0.01f)];

            foreach (var query in queries)
            {
                List<int> results = [];
                grid.QueryAabb(query, results);

                int[] expected = Enumerable.Range(0, bounds.Length).Where(proxy => bounds[proxy].Overlaps(query)).ToArray();
                Assert.HasCount(expected.Length, results, "A proxy was reported more than once or missed.");
                CollectionAssert.AreEquivalent(expected, results);
            }
        }

        [TestMethod]
        public void QueryAabb_MultiCellProxy_IsReportedOnce()
        {
            HierarchicalGrid grid = Built(1, Box(0.5f, 0.5f, 1.4f, 1.4f));
            List<int> results = [];

            grid.QueryAabb(Box(0, 0, 2, 2), results);

            CollectionAssert.AreEqual(new[] { 0 }, results);
        }
    }

    [TestClass]
    public sealed class QuerySegment
    {
        [TestMethod]
        public void QuerySegment_LongSegment_ReturnsProxiesItsPathTouches()
        {
            Aabb[] bounds = RandomScene(5, 400);
            HierarchicalGrid grid = Built(2, bounds);
            (Vector2 Start, Vector2 End)[] segments = [(new(-120, -90), new(130, 110)), (new(0, 0), new(0.5f, 0.2f)), (new(-100, 3), new(100, 3)), (new(17, -150), new(17, 150))];

            foreach (var (start, end) in segments)
            {
                List<int> results = [];
                grid.QuerySegment(start, end, results);

                int[] expected = Enumerable.Range(0, bounds.Length).Where(proxy => SegmentTouches(bounds[proxy], start, end)).ToArray();
                Assert.HasCount(expected.Length, results, "A proxy was reported more than once or missed.");
                CollectionAssert.AreEquivalent(expected, results);
            }
        }

        [TestMethod]
        public void QuerySegment_ZeroLength_ReturnsProxiesAtThePoint()
        {
            HierarchicalGrid grid = Built(1, Box(0, 0, 1, 1), Box(2, 2, 3, 3), Box(-5, -5, 5, 5));
            List<int> results = [];

            grid.QuerySegment(new(0.5f, 0.5f), new(0.5f, 0.5f), results);

            CollectionAssert.AreEquivalent(new[] { 0, 2 }, results);
        }

        [TestMethod]
        public void QuerySegment_MultiCellProxy_IsReportedOnce()
        {
            HierarchicalGrid grid = Built(1, Box(0.5f, 0.5f, 1.4f, 1.4f));
            List<int> results = [];

            grid.QuerySegment(new(0, 0.6f), new(3, 1.3f), results);

            CollectionAssert.AreEqual(new[] { 0 }, results);
        }
    }
}
