using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

public partial class ShapeMathTest
{
    /// <summary>
    /// Shapes of many pieces, whose searches visit only the pieces near the other shape, against a search of every piece: the hit is the same to the bit, and so
    /// is the distance.
    /// </summary>
    [TestClass]
    public class ManyPieces : ShapeMathTest
    {
        private static readonly Vector3[] Corners = TestHulls.BoxCorners(new Vector3(1, 0.7f, 0.4f));

        /// <summary>A shape of <paramref name="count"/> pieces of every kind, spread through a ball of <paramref name="spread"/> metres.</summary>
        private ShapeData Heap(Random random, int count, float spread, float size) => Shape(
        [
            .. Enumerable.Range(0, count).Select(index =>
            {
                Vector3 at = TestHulls.Direction(random) * spread * (float)random.NextDouble();
                Quaternion turn = TestHulls.Turn(random);
                return (index % 5) switch
                {
                    0 => Primitive.Sphere(at, size),
                    1 => Primitive.Capsule(at, turn, 2 * size, size * 0.4f),
                    2 => Primitive.Box(at, turn, new Vector3(size, 2 * size, 0.3f * size)),
                    _ => Primitive.Hull(Corners.Select(corner => at + Vector3.Transform(corner * size * 1.5f, turn)).ToArray()),
                };
            }),
        ]);

        private ShapeData Tube() => Shape(TestHulls.Tube(walls: 12, lengths: 6, inner: 20, outer: 22, halfLength: 60));

        private ShapeData Kind(string kind, Random random) => kind switch
        {
            "one" => Heap(random, 1, 0, 3),
            "eight" => Heap(random, 8, 12, 2),
            "nine" => Heap(random, 9, 12, 2),
            "sixty" => Heap(random, 60, 25, 2),
            _ => Tube(),
        };

        [TestMethod]
        [DataRow("one", "nine")]
        [DataRow("one", "tube")]
        [DataRow("eight", "tube")]
        [DataRow("eight", "sixty")]
        [DataRow("nine", "nine")]
        [DataRow("sixty", "tube")]
        [DataRow("sixty", "sixty")]
        public void SweepShapes_RandomPlacement_GivesTheHitOfASearchOfEveryPair(string first, string second)
        {
            var random = new Random(12);
            int overlaps = 0, hits = 0, misses = 0;
            float reach = second == "tube" ? 150 : 50;
            for (int round = 0; round < 60; round++)
            {
                ShapeData a = Kind(round % 2 == 0 ? first : second, random), b = Kind(round % 2 == 0 ? second : first, random);
                Quaternion turnA = TestHulls.Turn(random), turnB = TestHulls.Turn(random);
                Vector3 offset = TestHulls.Direction(random) * (reach * (float)random.NextDouble());
                Vector3 motion = (TestHulls.Direction(random) - Vector3.Normalize(offset)) * (reach * (float)random.NextDouble());

                bool expected = SweepEveryPair(a, turnA, b, turnB, offset, motion, out SweepHit wanted);
                bool found = ShapeMath.SweepShapes(_shapes.Table, a, turnA, b, turnB, offset, motion, out SweepHit hit);

                Assert.AreEqual(expected, found, $"round {round}");
                if (!found) misses++;
                else if (hit.Time == 0) overlaps++;
                else hits++;
                if (found) Assert.AreEqual(wanted, hit, $"round {round}: time {hit.Time} for {wanted.Time}, depth {hit.Depth} for {wanted.Depth}");
            }

            Assert.IsTrue(overlaps > 3 && hits > 3 && misses > 3, $"{overlaps} overlaps, {hits} hits in motion and {misses} misses");
        }

        [TestMethod]
        public void SweepShapes_LargePiecesNearlyTouching_GivesTheHitOfASearchOfEveryPair()
        {
            // Surfaces count as touching within a thousandth of the smaller piece's size, which for pieces of hundreds of metres is far more than for small ones.
            foreach (float half in new[] { 5f, 50f, 200f, 2000f })
            {
                Primitive[] Pieces(int side) =>
                [
                    TestHulls.BoxHull(new Vector3(0, side * half / 4, 0), new Vector3(half, half / 4, half)),
                    .. Enumerable.Range(0, 11).Select(index => Primitive.Sphere(new Vector3((index - 5) * half / 6, side * half * 0.45f, 0), half / 50)),
                ];
                ShapeData below = Shape(Pieces(-1)), above = Shape([.. Pieces(1), .. Pieces(1)]);
                float tolerance = MathF.Max(0.01f, 0.001f * half * MathF.Sqrt(2 + 1 / 16f));
                foreach (float gap in new[] { 0.2f, 0.6f, 0.95f })
                foreach (bool isBelowFirst in new[] { true, false })
                {
                    string what = $"pieces of {half} m, {gap * tolerance} m apart, the lower one {(isBelowFirst ? "first" : "second")}";
                    (ShapeData a, ShapeData b) = isBelowFirst ? (below, above) : (above, below);
                    Vector3 offset = new(0, isBelowFirst ? gap * tolerance : -gap * tolerance, 0), motion = offset * -0.01f;

                    Assert.IsTrue(SweepEveryPair(a, Quaternion.Identity, b, Quaternion.Identity, offset, motion, out SweepHit wanted), $"{what}: every pair");
                    Assert.IsTrue(ShapeMath.SweepShapes(_shapes.Table, a, Quaternion.Identity, b, Quaternion.Identity, offset, motion, out SweepHit hit), what);
                    Assert.AreEqual(wanted, hit, what);
                }
            }
        }

        [TestMethod]
        public void SweepShapes_ShapeInsideAConcaveOne_PassesThroughItsMiddle()
        {
            ShapeData tube = Tube(), craft = Shape(Primitive.Hull(TestHulls.Prism(6, 8, 6)));

            Assert.IsFalse(ShapeMath.SweepShapes(_shapes.Table, tube, Quaternion.Identity, craft, Quaternion.Identity, new Vector3(0, 0, -100), new Vector3(0, 0, 200), out _), "along the axis");
            Assert.IsFalse(ShapeMath.SweepShapes(_shapes.Table, tube, Quaternion.Identity, craft, Quaternion.Identity, Vector3.Zero, Vector3.Zero, out _), "at rest inside");
            Assert.IsTrue(ShapeMath.SweepShapes(_shapes.Table, tube, Quaternion.Identity, craft, Quaternion.Identity, Vector3.Zero, new Vector3(20, 0, 0), out SweepHit hit), "into the wall");
            // The craft's leading edge stands at x = 8 from y = −6 to 6, and its ends meet the two flat walls that slope away 15° from their corner at x = 20.
            Assert.AreEqual((20 - 6 * MathF.Tan(MathF.PI / 12) - 8) / 20, hit.Time, 1e-3f);
        }

        [TestMethod]
        public void SweepBall_RandomPath_GivesTheHitOfASearchOfEveryPiece()
        {
            var random = new Random(13);
            ShapeData[] shapes = [Tube(), Kind("sixty", random), Kind("nine", random)];
            int hits = 0;
            for (int round = 0; round < 3000; round++)
            {
                ShapeData shape = shapes[round % shapes.Length];
                Quaternion turn = TestHulls.Turn(random);
                Vector3 offset = TestHulls.Direction(random) * (100 * (float)random.NextDouble());
                Vector3 motion = round % 50 == 0 ? Vector3.Zero : round % 7 == 0 ? new Vector3(0, -150, 0) : TestHulls.Direction(random) * 150;
                float radius = round % 3 == 0 ? 0 : 2 * (float)random.NextDouble(), latest = round % 5 == 0 ? 0.3f : 1;

                SweepHit wanted = default;
                int wantedPiece = -1;
                ReadOnlySpan<PrimitiveData> pieces = _shapes.Table.PrimitivesOf(shape);
                for (int piece = 0; piece < pieces.Length; piece++)
                {
                    if (!PrimitiveMath.Sweep(WorldPrimitive.Ball(Vector3.Zero, radius), WorldPrimitive.Place(pieces[piece], offset, turn), motion, latest, out SweepHit candidate)) continue;
                    if (wantedPiece < 0 || HitOrder.IsBetter(candidate, piece, wanted, wantedPiece)) (wanted, wantedPiece) = (candidate, piece);
                }

                bool found = ShapeMath.SweepBall(_shapes.Table, radius, shape, turn, offset, motion, latest, out SweepHit hit);

                Assert.AreEqual(wantedPiece >= 0, found, $"round {round}");
                if (!found) continue;
                Assert.AreEqual(wanted, hit, $"round {round}: time {hit.Time} for {wanted.Time}");
                hits++;
            }

            Assert.IsGreaterThan(500, hits);
        }

        [TestMethod]
        public void Find_PointOnARandomPath_HitsTheSurfaceWhereABallWithoutARadiusDoes()
        {
            var random = new Random(15);
            ShapeData[] shapes = [Tube(), Kind("sixty", random), Kind("nine", random)];
            int hits = 0, inside = 0;
            for (int round = 0; round < 3000; round++)
            {
                int kind = round % shapes.Length;
                ShapeData shape = shapes[kind];
                int id = Array.IndexOf(_shapes.Table.Shapes, shape);
                Quaternion turn = TestHulls.Turn(random);
                Vector3 from = TestHulls.Direction(random) * (100 * (float)random.NextDouble()), motion = round % 50 == 0 ? Vector3.Zero : TestHulls.Direction(random) * 150;
                float latest = round % 5 == 0 ? 0.3f : 1;

                bool expected = ShapeMath.SweepBall(_shapes.Table, 0, shape, turn, -from, -motion, latest, out SweepHit ball);
                bool found = HullCast.Find(_shapes.Table, id, turn, from, motion, latest, out SweepHit hit, out double time);

                Assert.AreEqual(expected, found, $"round {round}");
                if (!found) continue;
                hits++;
                Assert.AreEqual(ball.Depth, hit.Depth, 1e-3f, $"round {round}: depth");
                if (hit.Depth > 0)
                {
                    inside++;
                    continue;
                }

                // A ball is stopped up to a centimetre before the surface, so never later than a point.
                Assert.IsGreaterThanOrEqualTo(ball.Time * 150 - 1e-3, time * 150, $"round {round}: no sooner than the ball");
                Assert.AreEqual(0f, ShapeMath.DistanceToOrigin(_shapes.Table, shape, turn, -(from + motion * (float)time)), 0.0101f, $"round {round}: on the surface");
            }

            Assert.IsGreaterThan(300, hits);
            Assert.IsGreaterThan(50, inside);
        }

        [TestMethod]
        public void DistanceToOrigin_RandomPlacement_GivesTheNearestPieceWithinReach()
        {
            var random = new Random(14);
            ShapeData[] shapes = [Tube(), Kind("sixty", random), Kind("nine", random)];
            int within = 0, beyond = 0;
            for (int round = 0; round < 3000; round++)
            {
                ShapeData shape = shapes[round % shapes.Length];
                Quaternion turn = TestHulls.Turn(random);
                Vector3 offset = TestHulls.Direction(random) * (100 * (float)random.NextDouble());
                float reach = 40 * (float)random.NextDouble(), nearest = float.PositiveInfinity;
                foreach (PrimitiveData piece in _shapes.Table.PrimitivesOf(shape))
                    nearest = MathF.Min(nearest, PrimitiveMath.DistanceToPoint(Vector3.Zero, WorldPrimitive.Place(piece, offset, turn)));

                Assert.AreEqual(nearest, ShapeMath.DistanceToOrigin(_shapes.Table, shape, turn, offset), $"round {round}: without a limit");
                float distance = ShapeMath.DistanceToOrigin(_shapes.Table, shape, turn, offset, reach);
                if (nearest <= reach)
                {
                    within++;
                    Assert.AreEqual(nearest, distance, $"round {round}: within {reach}");
                }
                else
                {
                    beyond++;
                    Assert.IsGreaterThan(reach, distance, $"round {round}: beyond {reach}");
                }
            }

            Assert.IsTrue(within > 300 && beyond > 300, $"{within} within reach, {beyond} beyond");
        }

        private bool SweepEveryPair(ShapeData shapeA, Quaternion turnA, ShapeData shapeB, Quaternion turnB, Vector3 offset, Vector3 motion, out SweepHit hit)
        {
            hit = default;
            int best = -1;
            ReadOnlySpan<PrimitiveData> piecesA = _shapes.Table.PrimitivesOf(shapeA), piecesB = _shapes.Table.PrimitivesOf(shapeB);
            for (int a = 0; a < piecesA.Length; a++)
            for (int b = 0; b < piecesB.Length; b++)
            {
                WorldPrimitive placedA = WorldPrimitive.Place(piecesA[a], Vector3.Zero, turnA), placedB = WorldPrimitive.Place(piecesB[b], offset, turnB);
                if (!PrimitiveMath.Sweep(placedA, placedB, motion, 1, out SweepHit candidate)) continue;
                int pair = a * piecesB.Length + b;
                if (best < 0 || HitOrder.IsBetter(candidate, pair, hit, best)) (hit, best) = (candidate, pair);
            }

            return best >= 0;
        }
    }
}
