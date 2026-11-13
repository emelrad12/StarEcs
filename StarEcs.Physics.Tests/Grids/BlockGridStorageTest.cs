namespace StarEcs.Physics.Tests.Grids;

[TestClass]
public class BlockGridStorageTest
{
    // A 2×1 plate at (0, 0), a 1×1 block at (−1, 0) and a 3×3 block at (0, 1), filling bounds x −1…2 and y 0…3 apart from cells (2, 0) and (−1, 1…3).
    private static readonly GridBlock Plate = new(0, 0, 2, 1);
    private static readonly GridBlock Single = new(-1, 0, 1, 1);
    private static readonly GridBlock Square = new(0, 1, 3, 3);

    // Storage over the sample's bounds with four slots, holding the sample blocks under ids 0, 1 and 2; slot 3 is free.
    private static BlockGridStorage CreateSample()
    {
        BlockGridStorage storage = new(-1, 0, 2, 3, 4);
        storage.Add(Plate);
        storage.Add(Single);
        storage.Add(Square);
        return storage;
    }

    [TestClass]
    public class Constructor
    {
        [TestMethod]
        public void Constructor_Bounds_AreKept()
        {
            BlockGridStorage storage = new(-3, 5, 7, 9, 2);

            Assert.AreEqual(-3, storage.MinX);
            Assert.AreEqual(5, storage.MinY);
            Assert.AreEqual(7, storage.MaxX);
            Assert.AreEqual(9, storage.MaxY);
            Assert.AreEqual(2, storage.Capacity);
        }

        [TestMethod]
        public void Constructor_New_EveryCellIsEmptyAndEverySlotFree()
        {
            BlockGridStorage storage = new(0, 0, 1, 1, 2);

            for (int x = 0; x <= 1; x++)
            {
                for (int y = 0; y <= 1; y++)
                {
                    Assert.AreEqual(-1, storage.GetCell(x, y), $"cell ({x}, {y})");
                }
            }

            Assert.AreEqual(default, storage.GetBlock(0));
            Assert.AreEqual(default, storage.GetBlock(1));
        }

        [TestMethod]
        public void Constructor_SingleCellBounds_Accepted() => Assert.AreEqual(0, new BlockGridStorage(4, 4, 4, 4, 1).Add(new GridBlock(4, 4, 1, 1)));

        [TestMethod]
        public void Constructor_FullRange_Accepted()
        {
            BlockGridStorage storage = new(BlockGridStorage.MinCell, BlockGridStorage.MinCell, BlockGridStorage.MaxCell, BlockGridStorage.MaxCell, 2);

            Assert.AreEqual(0, storage.Add(new GridBlock(BlockGridStorage.MinCell, BlockGridStorage.MinCell, 1, 1)));
            Assert.AreEqual(1, storage.Add(new GridBlock(BlockGridStorage.MaxCell, BlockGridStorage.MaxCell, 1, 1)));
        }

        [TestMethod]
        [DataRow(BlockGridStorage.MinCell - 1, 0, 0, 0)]
        [DataRow(0, BlockGridStorage.MinCell - 1, 0, 0)]
        [DataRow(0, 0, BlockGridStorage.MaxCell + 1, 0)]
        [DataRow(0, 0, 0, BlockGridStorage.MaxCell + 1)]
        [DataRow(1, 0, 0, 0)]
        [DataRow(0, 1, 0, 0)]
        public void Constructor_InvalidBounds_Throws(int minX, int minY, int maxX, int maxY) =>
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new BlockGridStorage(minX, minY, maxX, maxY, 1));

        [TestMethod]
        [DataRow(0)]
        [DataRow(-1)]
        public void Constructor_CapacityBelowOne_Throws(int capacity) => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new BlockGridStorage(0, 0, 0, 0, capacity));
    }

    [TestClass]
    public class Add
    {
        private readonly BlockGridStorage _storage = new(-1, 0, 2, 3, 4);

        [TestMethod]
        public void Add_IntoNewStorage_ReturnsIdsInAscendingOrder()
        {
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, new[] { _storage.Add(Plate), _storage.Add(Single), _storage.Add(Square) });
            Assert.AreEqual(Plate, _storage.GetBlock(0));
            Assert.AreEqual(Single, _storage.GetBlock(1));
            Assert.AreEqual(Square, _storage.GetBlock(2));
        }

        [TestMethod]
        public void Add_AfterRemove_ReusesTheMostRecentlyFreedId()
        {
            BlockGridStorage storage = CreateSample();
            storage.Remove(0);
            storage.Remove(2);

            Assert.AreEqual(2, storage.Add(new GridBlock(1, 2, 1, 1)));
            Assert.AreEqual(0, storage.Add(new GridBlock(0, 0, 1, 1)));
            Assert.AreEqual(3, storage.Add(new GridBlock(1, 0, 1, 1)));
        }

        [TestMethod]
        public void Add_EverySlotInUse_Throws()
        {
            BlockGridStorage storage = CreateSample();
            storage.Add(new GridBlock(2, 0, 1, 1));

            Assert.ThrowsExactly<InvalidOperationException>(() => storage.Add(new GridBlock(-1, 1, 1, 1)));
            Assert.AreEqual(-1, storage.GetCell(-1, 1));
        }

        [TestMethod]
        [DataRow(0, 1)]
        [DataRow(1, 0)]
        [DataRow(-1, 1)]
        [DataRow(1, -1)]
        public void Add_SizeBelowOne_Throws(int width, int height) => Assert.ThrowsExactly<ArgumentException>(() => _storage.Add(new GridBlock(0, 0, width, height)));

        [TestMethod]
        [DataRow(-2, 0, 1, 1)]
        [DataRow(0, -1, 1, 1)]
        [DataRow(2, 0, 2, 1)]
        [DataRow(0, 3, 1, 2)]
        [DataRow(0, 0, int.MaxValue, 1)]
        public void Add_OutsideTheBounds_Throws(int x, int y, int width, int height) => Assert.ThrowsExactly<ArgumentException>(() => _storage.Add(new GridBlock(x, y, width, height)));

        [TestMethod]
        public void Add_FillingTheBounds_Accepted()
        {
            Assert.AreEqual(0, _storage.Add(new GridBlock(-1, 0, 4, 4)));
            Assert.AreEqual(0, _storage.GetCell(-1, 0));
            Assert.AreEqual(0, _storage.GetCell(2, 3));
        }

        [TestMethod]
        public void Add_OverlappingAnExistingBlock_Throws()
        {
            _storage.Add(new GridBlock(0, 0, 2, 2));

            Assert.ThrowsExactly<ArgumentException>(() => _storage.Add(new GridBlock(1, 1, 1, 1)));
        }

        [TestMethod]
        public void Add_Rejected_ChangesNothing()
        {
            BlockGridStorage storage = CreateSample();
            storage.Remove(0);

            // Covers the free cells (0, 0) and (1, 0) as well as (2, 0), but also (−1, 0), which the single block holds.
            Assert.ThrowsExactly<ArgumentException>(() => storage.Add(new GridBlock(-1, 0, 4, 1)));

            Assert.AreEqual(-1, storage.GetCell(0, 0));
            Assert.AreEqual(1, storage.GetCell(-1, 0));
            Assert.AreEqual(0, storage.Add(new GridBlock(0, 0, 1, 1)));
        }
    }

    [TestClass]
    public class GetCell
    {
        private readonly BlockGridStorage _storage = CreateSample();

        [TestMethod]
        public void GetCell_EveryCellOfAMultiCellBlock_ReturnsItsId()
        {
            for (int x = 0; x < 3; x++)
            {
                for (int y = 1; y < 4; y++)
                {
                    Assert.AreEqual(2, _storage.GetCell(x, y), $"cell ({x}, {y})");
                }
            }
        }

        [TestMethod]
        [DataRow(0, 0, 0)]
        [DataRow(1, 0, 0)]
        [DataRow(-1, 0, 1)]
        public void GetCell_CoveredCell_ReturnsItsBlockId(int x, int y, int expected) => Assert.AreEqual(expected, _storage.GetCell(x, y));

        [TestMethod]
        [DataRow(2, 0)]
        [DataRow(-1, 1)]
        [DataRow(-1, 3)]
        public void GetCell_EmptyCellInsideTheBounds_ReturnsMinusOne(int x, int y) => Assert.AreEqual(-1, _storage.GetCell(x, y));

        [TestMethod]
        [DataRow(-2, 0)]
        [DataRow(3, 0)]
        [DataRow(0, -1)]
        [DataRow(0, 4)]
        [DataRow(int.MinValue, int.MaxValue)]
        public void GetCell_OutsideTheBounds_ReturnsMinusOne(int x, int y) => Assert.AreEqual(-1, _storage.GetCell(x, y));
    }

    [TestClass]
    public class GetBlock
    {
        [TestMethod]
        [DataRow(-1)]
        [DataRow(4)]
        public void GetBlock_IdOutsideSlotArray_Throws(int id) => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => CreateSample().GetBlock(id));
    }

    [TestClass]
    public class Remove
    {
        private readonly BlockGridStorage _storage = CreateSample();

        [TestMethod]
        public void Remove_Block_SetsItsSlotToDefault()
        {
            _storage.Remove(2);

            Assert.AreEqual(default, _storage.GetBlock(2));
        }

        [TestMethod]
        public void Remove_Block_SetsEveryCellItCoveredToMinusOne()
        {
            _storage.Remove(2);

            for (int x = 0; x < 3; x++)
            {
                for (int y = 1; y < 4; y++)
                {
                    Assert.AreEqual(-1, _storage.GetCell(x, y), $"cell ({x}, {y})");
                }
            }
        }

        [TestMethod]
        public void Remove_Block_LeavesOtherBlocksUnchanged()
        {
            _storage.Remove(0);

            Assert.AreEqual(Single, _storage.GetBlock(1));
            Assert.AreEqual(Square, _storage.GetBlock(2));
            Assert.AreEqual(1, _storage.GetCell(-1, 0));
            Assert.AreEqual(2, _storage.GetCell(0, 1));
        }

        [TestMethod]
        public void Remove_Block_FreesItsCellsForANewBlock()
        {
            _storage.Remove(2);

            Assert.AreEqual(2, _storage.Add(new GridBlock(1, 2, 1, 1)));
            Assert.AreEqual(2, _storage.GetCell(1, 2));
        }

        [TestMethod]
        public void Remove_FreeId_Throws()
        {
            _storage.Remove(1);

            Assert.ThrowsExactly<ArgumentException>(() => _storage.Remove(1));
        }

        [TestMethod]
        public void Remove_NeverUsedId_Throws() => Assert.ThrowsExactly<ArgumentException>(() => _storage.Remove(3));

        [TestMethod]
        [DataRow(-1)]
        [DataRow(4)]
        public void Remove_IdOutsideSlotArray_Throws(int id) => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _storage.Remove(id));
    }
}
