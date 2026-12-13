using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// The runtime walk every generated query calls per range (entity tags spec C20, P15): it combines alive, required and excluded words 256 slots at a time,
/// handles the words at range edges one by one, and visits each remaining set bit once, in ascending slot order.
/// </summary>
public partial class GeneratedQueryTest
{
    [TestClass]
    public class WalkWords
    {
        private const int Words = 8;

        [TestMethod]
        [DataRow(0, 8, DisplayName = "whole blocks")]
        [DataRow(1, 8, DisplayName = "head of three words")]
        [DataRow(0, 7, DisplayName = "tail of three words")]
        [DataRow(3, 5, DisplayName = "across one block edge")]
        [DataRow(2, 6, DisplayName = "head and tail")]
        [DataRow(5, 7, DisplayName = "inside one block")]
        [DataRow(4, 8, DisplayName = "second block only")]
        [DataRow(7, 8, DisplayName = "last word only")]
        [DataRow(3, 3, DisplayName = "empty range")]
        public void WalkWords_AnyWordRange_VisitsEachSetBitInItOnceInOrder(int start, int end)
        {
            ulong[] alive = RandomWords(1);

            int[] visited = Walk(alive, [], [], start, end);

            CollectionAssert.AreEqual(SetSlots(alive, start, end), visited);
        }

        [TestMethod]
        [DataRow(0, 8)]
        [DataRow(1, 7)]
        public void WalkWords_RequiredAndExcludedWords_VisitsOnlyAliveRequiredAndNotExcludedBits(int start, int end)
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
        public void WalkWords_FullWord_VisitsAll64Slots()
        {
            var alive = new ulong[Words];
            alive[5] = ulong.MaxValue;

            int[] visited = Walk(alive, [], [], 0, Words);

            CollectionAssert.AreEqual(Enumerable.Range(5 * 64, 64).ToArray(), visited);
        }

        [TestMethod]
        public void WalkWords_ZeroWordsExcluded_VisitsEveryAliveBit()
        {
            ulong[] alive = RandomWords(1);

            int[] visited = Walk(alive, [], [new ulong[Words]], 0, Words);

            CollectionAssert.AreEqual(SetSlots(alive, 0, Words), visited);
        }

        [TestMethod]
        [DataRow(0, 12, DisplayName = "range past the alive words")]
        [DataRow(0, 8, DisplayName = "a shorter filter array")]
        public void WalkWords_ArraysNotCoveringTheRange_Throws(int start, int end)
        {
            ulong[] alive = RandomWords(1);
            ulong[] filter = end > Words ? RandomWords(2) : new ulong[4];

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Walk(alive, [filter], [], start, end));
        }

        private static int[] Walk(ulong[] alive, ulong[][] required, ulong[][] excluded, int start, int end)
        {
            var visitor = new Recorder([]);
            global::StarEcs.GeneratedQuery.WalkWords(ref visitor, alive, required, excluded, start, end);
            return [.. visitor.Slots];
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
            [.. Enumerable.Range(start * 64, (end - start) * 64).Where(slot => (words[slot >> 6] & (1UL << slot)) != 0)];

        private readonly struct Recorder(List<int> slots) : global::StarEcs.ISlotVisitor
        {
            internal List<int> Slots { get; } = slots;

            public void Visit(int slot) => Slots.Add(slot);
        }
    }
}
