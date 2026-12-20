using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>Where a columnar component's columns start (columnar components spec revision 2, R9–R11, R16).</summary>
[TestClass]
public class ColumnPlacementTest
{
    [TestClass]
    public class GetTarget
    {
        [TestMethod]
        [DataRow(0, 1, 0, DisplayName = "only column")]
        [DataRow(1, 2, 2048, DisplayName = "second of two")]
        [DataRow(1, 6, 640, DisplayName = "second of six")]
        [DataRow(2, 6, 1344, DisplayName = "third of six")]
        [DataRow(5, 6, 3392, DisplayName = "last of six")]
        [DataRow(1, 9, 448, DisplayName = "second of nine")]
        [DataRow(8, 9, 3584, DisplayName = "last of nine")]
        [DataRow(63, 64, 4032, DisplayName = "last of sixty-four")]
        public void GetTarget_ColumnOfACount_ReturnsItsEvenShareOfThePageOnACacheLine(int column, int columnCount, int expected)
        {
            Assert.AreEqual(expected, ColumnPlacement.GetTarget(column, columnCount));
        }
    }

    [TestClass]
    public class GetSlack
    {
        [TestMethod]
        [DataRow(1, 4096)]
        [DataRow(8, 512)]
        [DataRow(12, 342, DisplayName = "size not dividing the page rounds up")]
        [DataRow(4096, 1)]
        [DataRow(5000, 1, DisplayName = "element larger than the page")]
        public void GetSlack_ElementSize_ReturnsTheElementsCoveringOnePage(int elementSize, int expected)
        {
            Assert.AreEqual(expected, ColumnPlacement.GetSlack(elementSize));
        }
    }

    [TestClass]
    public class GetStart
    {
        [TestMethod]
        [DataRow(0x10000L, 8, 0, 0, DisplayName = "already at the target")]
        [DataRow(0x10008L, 8, 0, 511, DisplayName = "one element past the target")]
        [DataRow(0x10010L, 8, 640, 78)]
        [DataRow(0x10018L, 1, 3392, 3368, DisplayName = "bytes")]
        [DataRow(0x10FF8L, 4, 0, 2, DisplayName = "across a page")]
        [DataRow(0x10008L, 2, 4032, 2012)]
        public void GetStart_ReachableTarget_ReturnsTheElementAtTheTarget(long address, int elementSize, int target, int expected)
        {
            Assert.AreEqual(expected, ColumnPlacement.GetStart((nint)address, elementSize, target));
        }

        [TestMethod]
        [DataRow(0x10008L, 16, 0, 0, DisplayName = "16-byte elements, 8 bytes after")]
        [DataRow(0x10008L, 12, 0, 341, DisplayName = "12-byte elements, 4 bytes after")]
        [DataRow(0x10000L, 12, 2048, 171, DisplayName = "12-byte elements, 4 bytes after the middle")]
        public void GetStart_UnreachableTarget_ReturnsTheNearestElementAfterIt(long address, int elementSize, int target, int expected)
        {
            Assert.AreEqual(expected, ColumnPlacement.GetStart((nint)address, elementSize, target));
        }
    }
}
