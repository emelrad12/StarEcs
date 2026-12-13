using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// The runtime walk every generated query calls per range (batched queries spec C3, D2): it combines alive, required and excluded words in aligned 256-slot
/// blocks, clips the blocks at the range's edges, and visits each remaining set bit once, in ascending slot order. Ranges are whole batches, so they start
/// and end on multiples of the query's batch size.
/// </summary>
public partial class GeneratedQueryTest
{
    [TestClass]
    public class WalkSlots
    {
        private const int Words = 8;

        [TestMethod]
        [DataRow(0, 512, DisplayName = "two whole blocks, batch 256")]
        [DataRow(256, 512, DisplayName = "second block only, batch 256")]
        [DataRow(64, 448, DisplayName = "head and tail words, batch 64")]
        [DataRow(128, 192, DisplayName = "one word inside a block, batch 64")]
        [DataRow(8, 40, DisplayName = "inside one word, batch 8")]
        [DataRow(248, 264, DisplayName = "across a block edge, batch 8")]
        [DataRow(1, 2, DisplayName = "one slot, batch 1")]
        [DataRow(255, 257, DisplayName = "two slots across a block edge, batch 1")]
        [DataRow(511, 512, DisplayName = "last slot, batch 1")]
        [DataRow(96, 96, DisplayName = "empty range")]
        public void WalkSlots_AnySlotRange_VisitsEachSetBitInItOnceInOrder(int start, int end)
        {
            ulong[] alive = RandomWords(1);

            int[] visited = Walk(alive, [], [], start, end);

            CollectionAssert.AreEqual(SetSlots(alive, start, end), visited);
        }

        [TestMethod]
        [DataRow(0, 512)]
        [DataRow(8, 504)]
        public void WalkSlots_RequiredAndExcludedWords_VisitsOnlyAliveRequiredAndNotExcludedBits(int start, int end)
        {
            ulong[] alive = RandomWords(1);
            ulong[] first = RandomWords(2);
            ulong[] second = RandomWords(3);
            ulong[] excluded = RandomWords(4);
            var expected = new ulong[Words];
            for (var word = 0; word < Words; word++)
            {
                expected[word] = alive[word] & first[word] & second[word] & ~excluded[word];
            }

            int[] visited = Walk(alive, [first, second], [excluded], start, end);

            CollectionAssert.AreEqual(SetSlots(expected, start, end), visited);
        }

        [TestMethod]
        public void WalkSlots_FullWord_VisitsAll64Slots()
        {
            var alive = new ulong[Words];
            alive[5] = ulong.MaxValue;

            int[] visited = Walk(alive, [], [], 0, Words * 64);

            CollectionAssert.AreEqual(Enumerable.Range(5 * 64, 64).ToArray(), visited);
        }

        [TestMethod]
        public void WalkSlots_ZeroWordsExcluded_VisitsEveryAliveBit()
        {
            ulong[] alive = RandomWords(1);

            int[] visited = Walk(alive, [], [new ulong[Words]], 0, Words * 64);

            CollectionAssert.AreEqual(SetSlots(alive, 0, Words * 64), visited);
        }

        [TestMethod]
        [DataRow(0, 768, DisplayName = "range past the alive words")]
        [DataRow(0, 512, DisplayName = "a shorter filter array")]
        [DataRow(64, 32, DisplayName = "end before start")]
        [DataRow(-8, 32, DisplayName = "negative start")]
        public void WalkSlots_InvalidRangeOrArraysNotCoveringIt_Throws(int start, int end)
        {
            ulong[] alive = RandomWords(1);
            ulong[] filter = end > Words * 64 ? RandomWords(2) : new ulong[4];

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Walk(alive, [filter], [], start, end));
        }

        [TestMethod]
        [DataRow(0, 512, DisplayName = "two whole blocks")]
        [DataRow(64, 448, DisplayName = "head and tail words")]
        [DataRow(8, 40, DisplayName = "inside one word")]
        [DataRow(248, 264, DisplayName = "across a block edge")]
        public void WalkSlots_AnySlotRange_PassesEachNonEmptyWordOnceAlignedWithOnlyItsInRangeBits(int start, int end)
        {
            ulong[] alive = RandomWords(3);

            var words = WalkWords(alive, [], [], start, end);

            var expected = Enumerable.Range(0, Words)
                .Select(word => (First: word << 6, Bits: alive[word] & RangeBits(word << 6, start, end)))
                .Where(static word => word.Bits != 0)
                .ToArray();
            CollectionAssert.AreEqual(expected, words.ToArray());
        }

        private static int[] Walk(ulong[] alive, ulong[][] required, ulong[][] excluded, int start, int end) =>
            [.. WalkWords(alive, required, excluded, start, end).SelectMany(static word => Enumerable.Range(0, 64)
                .Where(bit => (word.Bits & (1UL << bit)) != 0)
                .Select(bit => word.First + bit))];

        private static List<(int First, ulong Bits)> WalkWords(ulong[] alive, ulong[][] required, ulong[][] excluded, int start, int end)
        {
            var visitor = new Recorder([]);
            global::StarEcs.GeneratedQuery.WalkSlots(ref visitor, alive, required, excluded, start, end);
            return visitor.Words;
        }

        /// <summary>The bits of the word starting at <paramref name="first"/> that lie in the slot range.</summary>
        private static ulong RangeBits(int first, int start, int end)
        {
            var bits = 0UL;
            for (var bit = 0; bit < 64; bit++)
            {
                if (first + bit >= start && first + bit < end) bits |= 1UL << bit;
            }

            return bits;
        }

        private static ulong[] RandomWords(int seed)
        {
            var random = new Random(seed);
            var words = new ulong[Words];
            for (var word = 0; word < Words; word++)
            {
                words[word] = (ulong)random.NextInt64() ^ ((ulong)random.Next() << 40);
            }

            return words;
        }

        private static int[] SetSlots(ulong[] words, int start, int end) =>
            [.. Enumerable.Range(start, end - start).Where(slot => (words[slot >> 6] & (1UL << slot)) != 0)];

        private readonly struct Recorder(List<(int First, ulong Bits)> words) : global::StarEcs.ISlotVisitor
        {
            internal List<(int First, ulong Bits)> Words { get; } = words;

            public void VisitWord(int first, ulong bits) => Words.Add((first, bits));
        }
    }
}
