using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// The walk a vectorized query calls per range (batched queries spec C3, C4): the same aligned 256-slot blocks as <see cref="GeneratedQuery.WalkSlots"/>, split
/// into pieces of the query's vector size. Each piece with a match is delivered once, in ascending order, with its own mask; empty pieces are skipped.
/// </summary>
public partial class GeneratedQueryTest
{
    [TestClass]
    public class WalkBatches
    {
        private const int Words = 8;

        [TestMethod]
        [DataRow(256, 0, 512)]
        [DataRow(128, 0, 512)]
        [DataRow(128, 256, 512)]
        [DataRow(64, 64, 448)]
        [DataRow(8, 8, 504)]
        [DataRow(8, 248, 264)]
        [DataRow(1, 0, 512)]
        [DataRow(1, 255, 257)]
        public void WalkBatches_AnyVectorSizeAndRange_DeliversEachPieceWithAMatchOnceWithItsBits(int vectorSize, int start, int end)
        {
            ulong[] alive = SparseWords(1);

            var pieces = Walk(alive, [], vectorSize, start, end);

            var expected = Enumerable.Range(start / vectorSize, (end - start) / vectorSize)
                .Select(piece => piece * vectorSize)
                .Select(first => (First: first, Slots: SetSlots(alive, first, first + vectorSize)))
                .Where(piece => piece.Slots.Length != 0)
                .ToArray();
            CollectionAssert.AreEqual(expected.Select(static piece => piece.First).ToArray(), pieces.Select(static piece => piece.First).ToArray());
            for (var index = 0; index < pieces.Count; index++)
            {
                Assert.AreEqual(vectorSize, pieces[index].Length);
                CollectionAssert.AreEqual(expected[index].Slots, pieces[index].Slots, $"piece at {pieces[index].First}");
                Assert.AreEqual(expected[index].Slots.Length == vectorSize, pieces[index].IsFull, $"piece at {pieces[index].First}");
            }
        }

        [TestMethod]
        public void WalkBatches_ExcludedWords_RemoveTheirBitsFromEveryPiece()
        {
            ulong[] alive = SparseWords(1);
            ulong[] excluded = SparseWords(2);

            var pieces = Walk(alive, [excluded], 64, 0, Words * 64);

            int[] expected = [.. Enumerable.Range(0, Words * 64).Where(slot => (alive[slot >> 6] & ~excluded[slot >> 6] & (1UL << slot)) != 0)];
            CollectionAssert.AreEqual(expected, pieces.SelectMany(static piece => piece.Slots).ToArray());
        }

        [TestMethod]
        public void WalkBatches_FullBlock_IsOneFullPieceOf256()
        {
            var alive = new ulong[Words];
            alive[4] = alive[5] = alive[6] = alive[7] = ulong.MaxValue;

            var pieces = Walk(alive, [], 256, 0, Words * 64);

            Assert.HasCount(1, pieces);
            Assert.AreEqual(256, pieces[0].First);
            Assert.IsTrue(pieces[0].IsFull);
        }

        [TestMethod]
        [DataRow(3)]
        [DataRow(0)]
        [DataRow(512)]
        public void WalkBatches_VectorSizeNotAPowerOfTwoFrom1To256_ThrowsArgumentOutOfRange(int vectorSize) =>
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Walk(SparseWords(1), [], vectorSize, 0, 256));

        /// <summary>The walk for a visitor of the given vector size, which is a constant of the visitor type.</summary>
        private static List<Piece> Walk(ulong[] alive, ulong[][] excluded, int vectorSize, int start, int end) => vectorSize switch
        {
            0 => Walk<Size0>(alive, excluded, start, end),
            1 => Walk<Size1>(alive, excluded, start, end),
            3 => Walk<Size3>(alive, excluded, start, end),
            8 => Walk<Size8>(alive, excluded, start, end),
            64 => Walk<Size64>(alive, excluded, start, end),
            128 => Walk<Size128>(alive, excluded, start, end),
            256 => Walk<Size256>(alive, excluded, start, end),
            512 => Walk<Size512>(alive, excluded, start, end),
            _ => throw new ArgumentOutOfRangeException(nameof(vectorSize), vectorSize, "No test visitor has this size."),
        };

        private static List<Piece> Walk<TSize>(ulong[] alive, ulong[][] excluded, int start, int end) where TSize : struct, IVectorSize
        {
            var visitor = new Recorder<TSize>([]);
            global::StarEcs.GeneratedQuery.WalkBatches(ref visitor, alive, [], excluded, start, end);
            return visitor.Pieces;
        }

        /// <summary>Random words with some all-zero and all-one words, so empty and full pieces occur at every vector size.</summary>
        private static ulong[] SparseWords(int seed)
        {
            var random = new Random(seed);
            var words = new ulong[Words];
            for (var word = 0; word < Words; word++)
            {
                words[word] = (word % 4) switch
                {
                    0 => 0,
                    1 => ulong.MaxValue,
                    _ => (ulong)random.NextInt64() & (ulong)random.NextInt64(),
                };
            }

            return words;
        }

        private static int[] SetSlots(ulong[] words, int start, int end) =>
            [.. Enumerable.Range(start, end - start).Where(slot => (words[slot >> 6] & (1UL << slot)) != 0)];

        private sealed record Piece(int First, int Length, bool IsFull, int[] Slots);

        private readonly struct Recorder<TSize>(List<Piece> pieces) : global::StarEcs.IBatchVisitor where TSize : struct, IVectorSize
        {
            public static int VectorSize => TSize.Value;

            internal List<Piece> Pieces { get; } = pieces;

            public void Visit(QueryBatch batch)
            {
                var mask = batch.Mask;
                var slots = new List<int>();
                for (var index = 0; index < batch.Length; index++)
                {
                    if ((mask[index >> 6] & (1UL << index)) != 0)
                    {
                        slots.Add(batch.FirstSlot + index);
                    }
                }

                Pieces.Add(new(batch.FirstSlot, batch.Length, batch.IsFull, [.. slots]));
            }
        }

        /// <summary>A test visitor's vector size, as a type, since the walk reads it from the visitor type.</summary>
        private interface IVectorSize
        {
            static abstract int Value { get; }
        }

        private readonly struct Size0 : IVectorSize { public static int Value => 0; }

        private readonly struct Size1 : IVectorSize { public static int Value => 1; }

        private readonly struct Size3 : IVectorSize { public static int Value => 3; }

        private readonly struct Size8 : IVectorSize { public static int Value => 8; }

        private readonly struct Size64 : IVectorSize { public static int Value => 64; }

        private readonly struct Size128 : IVectorSize { public static int Value => 128; }

        private readonly struct Size256 : IVectorSize { public static int Value => 256; }

        private readonly struct Size512 : IVectorSize { public static int Value => 512; }
    }
}
