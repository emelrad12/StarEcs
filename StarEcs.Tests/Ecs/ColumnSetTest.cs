using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// A <see cref="ColumnSet"/> reached through <see cref="ColumnSlot"/> and <see cref="ColumnPiece"/> (columnar components spec R13, R14): each column starts
/// at its start element, and a slot range is checked once against the capacity rather than against the arrays, which may hold slack past it.
/// </summary>
[TestClass]
public class ColumnSetTest
{
    [TestClass]
    public class CreateSlot
    {
        private readonly double[] _first;
        private readonly ColumnSet _set;

        public CreateSlot() => _set = Sets.Create(out _first);

        [TestMethod]
        public void CreateSlot_SlotsInsideTheCapacity_ReferenceEachColumnFromItsStart()
        {
            var slot = GeneratedColumns.CreateSlot(_set, 1, 3);

            Assert.AreEqual(11, slot.Get<double>(0));
            Assert.AreEqual(21, slot.Get<int>(1));
            slot.Get<double>(0) = -1;
            CollectionAssert.AreEqual(new double[] { 0, 0, 10, -1, 12, 13, 0, 0 }, _first);
        }

        [TestMethod]
        [DataRow(3, 2, DisplayName = "past the capacity, inside the first column's slack")]
        [DataRow(4, 1, DisplayName = "at the capacity")]
        [DataRow(-1, 1, DisplayName = "negative slot")]
        [DataRow(0, 5, DisplayName = "more slots than the capacity")]
        public void CreateSlot_RangePastTheCapacity_ThrowsArgumentOutOfRange(int slot, int count)
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = GeneratedColumns.CreateSlot(_set, slot, count); });
        }

        [TestMethod]
        public void CreateSlot_ReleasedColumns_ThrowsArgumentOutOfRange()
        {
            _set.Release();

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = GeneratedColumns.CreateSlot(_set, 0, 1); });
        }
    }

    [TestClass]
    public class CreatePiece
    {
        private readonly ColumnSet _set = Sets.Create(out _);

        [TestMethod]
        public void CreatePiece_PieceInsideTheCapacity_StartsEachColumnAtItsStart()
        {
            var piece = GeneratedColumns.CreatePiece(_set, new QueryBatch([ulong.MaxValue], 0, 4, isFull: true));

            Assert.AreEqual(10, piece.Start<double>(0));
            Assert.AreEqual(20, piece.Start<int>(1));
        }

        [TestMethod]
        public void CreatePiece_PiecePastTheCapacityInsideTheSlack_ThrowsArgumentOutOfRange()
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = GeneratedColumns.CreatePiece(_set, new QueryBatch([ulong.MaxValue], 2, 4, isFull: true)); });
        }
    }

    [TestClass]
    public class Publish
    {
        [TestMethod]
        public void Publish_ColumnShorterThanItsStartPlusTheCapacity_ThrowsInvalidOperation()
        {
            var set = new ColumnSet([Array.Empty<double>()]);

            Assert.ThrowsExactly<InvalidOperationException>(() => set.Publish(new ColumnArrays([new double[5]], [2], [0], 4)));
        }

        [TestMethod]
        public void Publish_NegativeCapacity_ThrowsInvalidOperation()
        {
            var set = new ColumnSet([Array.Empty<double>()]);

            Assert.ThrowsExactly<InvalidOperationException>(() => set.Publish(new ColumnArrays([Array.Empty<double>()], [0], [0], -1)));
        }

        [TestMethod]
        [DataRow(0, 1, 1, DisplayName = "mismatched arrays")]
        [DataRow(1, 0, 1, DisplayName = "mismatched starts")]
        [DataRow(1, 1, 0, DisplayName = "mismatched bases")]
        public void Publish_MismatchedColumnCounts_ThrowsInvalidOperation(int arrayCount, int startCount, int baseCount)
        {
            var set = new ColumnSet([Array.Empty<double>()]);
            var arrays = new Array[arrayCount];
            Array.Fill(arrays, new double[4]);

            Assert.ThrowsExactly<InvalidOperationException>(() => set.Publish(new ColumnArrays(arrays, new int[startCount], new nint[baseCount], 4)));
        }
    }
}

/// <summary>Two columns of capacity 4: a <c>double</c> column starting at element 2 of 8, so it has slack on both sides, and an <c>int</c> column of exactly 4.</summary>
file static class Sets
{
    public static ColumnSet Create(out double[] first)
    {
        first = GC.AllocateArray<double>(8, pinned: true);
        new double[] { 0, 0, 10, 11, 12, 13, 0, 0 }.CopyTo(first, 0);
        int[] second = GC.AllocateArray<int>(4, pinned: true);
        new[] { 20, 21, 22, 23 }.CopyTo(second, 0);
        var set = new ColumnSet([Array.Empty<double>(), Array.Empty<int>()]);
        set.Publish(new ColumnArrays([first, second], [2, 0], [Marshal.UnsafeAddrOfPinnedArrayElement(first, 2), Marshal.UnsafeAddrOfPinnedArrayElement(second, 0)], 4));
        return set;
    }
}
