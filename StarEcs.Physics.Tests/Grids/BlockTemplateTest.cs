namespace StarEcs.Physics.Tests.Grids;

[TestClass]
public class BlockTemplateTest
{
    // A 2×1 plate at (0, 0), a 1×1 block at (−1, 0) and a 3×3 block at (0, 1): the occupied bounds span x −1…2 and y 0…3.
    private static readonly GridBlock Plate = new(0, 0, 2, 1);
    private static readonly GridBlock Single = new(-1, 0, 1, 1);
    private static readonly GridBlock Square = new(0, 1, 3, 3);

    // Adds the sample blocks to an empty template, which gives them ids 0, 1 and 2.
    private static BlockTemplate CreateSample()
    {
        BlockTemplate template = new();
        template.Add(Plate);
        template.Add(Single);
        template.Add(Square);
        return template;
    }

    private static void AssertBounds(BlockTemplate template, int minX, int minY, int maxX, int maxY)
    {
        Assert.AreEqual(minX, template.MinX, nameof(BlockTemplate.MinX));
        Assert.AreEqual(minY, template.MinY, nameof(BlockTemplate.MinY));
        Assert.AreEqual(maxX, template.MaxX, nameof(BlockTemplate.MaxX));
        Assert.AreEqual(maxY, template.MaxY, nameof(BlockTemplate.MaxY));
    }

    [TestClass]
    public class Constructor
    {
        [TestMethod]
        public void Constructor_New_IsEmpty()
        {
            BlockTemplate template = new();

            Assert.AreEqual(0, template.Count);
            Assert.AreEqual(0, template.Capacity);
            AssertBounds(template, 0, 0, -1, -1);
            Assert.AreEqual(-1, template.GetCell(0, 0));
        }
    }

    [TestClass]
    public class Add
    {
        private readonly BlockTemplate _template = new();

        [TestMethod]
        public void Add_IntoEmptyTemplate_ReturnsIdsInAscendingOrder()
        {
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, new[] { _template.Add(Plate), _template.Add(Single), _template.Add(Square) });
            Assert.AreEqual(3, _template.Count);
            Assert.AreEqual(Plate, _template.GetBlock(0));
            Assert.AreEqual(Single, _template.GetBlock(1));
            Assert.AreEqual(Square, _template.GetBlock(2));
        }

        [TestMethod]
        public void Add_ManyBlocks_GrowsAndKeepsIdsDense()
        {
            int[] ids = [.. Enumerable.Range(0, 100).Select(i => _template.Add(new GridBlock(i, 0, 1, 1)))];

            CollectionAssert.AreEqual(Enumerable.Range(0, 100).ToArray(), ids);
            Assert.AreEqual(100, _template.Count);
            Assert.IsGreaterThanOrEqualTo(100, _template.Capacity);
        }

        [TestMethod]
        public void Add_AfterRemove_ReusesTheMostRecentlyFreedId()
        {
            BlockTemplate template = CreateSample();
            template.Remove(0);
            template.Remove(2);

            Assert.AreEqual(2, template.Add(new GridBlock(5, 5, 1, 1)));
            Assert.AreEqual(0, template.Add(new GridBlock(6, 5, 1, 1)));
            Assert.AreEqual(3, template.Add(new GridBlock(7, 5, 1, 1)));
        }

        [TestMethod]
        public void Add_FirstBlock_BoundsAreItsFootprint()
        {
            _template.Add(new GridBlock(100, -50, 2, 3));

            AssertBounds(_template, 100, -50, 101, -48);
        }

        [TestMethod]
        public void Add_SeveralBlocks_BoundsAreTheSmallestHoldingThemAll() => AssertBounds(CreateSample(), -1, 0, 2, 3);

        [TestMethod]
        [DataRow(-5, 0, -5, 0, 2, 3)]
        [DataRow(10, 0, -1, 0, 10, 3)]
        [DataRow(0, -5, -1, -5, 2, 3)]
        [DataRow(0, 10, -1, 0, 2, 10)]
        public void Add_OutsideTheBounds_ExtendsThemAndKeepsExistingCells(int x, int y, int minX, int minY, int maxX, int maxY)
        {
            BlockTemplate template = CreateSample();

            int id = template.Add(new GridBlock(x, y, 1, 1));

            AssertBounds(template, minX, minY, maxX, maxY);
            Assert.AreEqual(id, template.GetCell(x, y));
            Assert.AreEqual(0, template.GetCell(1, 0));
            Assert.AreEqual(1, template.GetCell(-1, 0));
            Assert.AreEqual(2, template.GetCell(2, 3));
            Assert.AreEqual(-1, template.GetCell(2, 0));
        }

        [TestMethod]
        public void Add_BuildingOutwardInEveryDirection_KeepsEveryCell()
        {
            List<(int X, int Y, int Id)> added = [];
            for (int step = 0; step < 200; step++)
            {
                foreach ((int x, int y) in new[] { (step, 0), (-step - 1, 1), (0, step + 2), (1, -step - 1) })
                {
                    added.Add((x, y, _template.Add(new GridBlock(x, y, 1, 1))));
                }
            }

            foreach ((int x, int y, int id) in added)
            {
                Assert.AreEqual(id, _template.GetCell(x, y), $"cell ({x}, {y})");
            }

            AssertBounds(_template, -200, -200, 199, 201);
        }

        [TestMethod]
        [DataRow(0, 1)]
        [DataRow(1, 0)]
        [DataRow(-1, 1)]
        [DataRow(1, -1)]
        public void Add_SizeBelowOne_Throws(int width, int height) => Assert.ThrowsExactly<ArgumentException>(() => _template.Add(new GridBlock(0, 0, width, height)));

        [TestMethod]
        [DataRow(BlockGridStorage.MinCell - 1, 0, 1, 1)]
        [DataRow(0, BlockGridStorage.MinCell - 1, 1, 1)]
        [DataRow(BlockGridStorage.MaxCell, 0, 2, 1)]
        [DataRow(0, BlockGridStorage.MaxCell, 1, 2)]
        [DataRow(0, 0, int.MaxValue, 1)]
        public void Add_CellOutsideRange_Throws(int x, int y, int width, int height) => Assert.ThrowsExactly<ArgumentException>(() => _template.Add(new GridBlock(x, y, width, height)));

        [TestMethod]
        public void Add_BlocksAtBothRangeEnds_Accepted()
        {
            int low = _template.Add(new GridBlock(BlockGridStorage.MinCell, BlockGridStorage.MinCell, 1, 1));
            int high = _template.Add(new GridBlock(BlockGridStorage.MaxCell, BlockGridStorage.MaxCell, 1, 1));

            AssertBounds(_template, BlockGridStorage.MinCell, BlockGridStorage.MinCell, BlockGridStorage.MaxCell, BlockGridStorage.MaxCell);
            Assert.AreEqual(low, _template.GetCell(BlockGridStorage.MinCell, BlockGridStorage.MinCell));
            Assert.AreEqual(high, _template.GetCell(BlockGridStorage.MaxCell, BlockGridStorage.MaxCell));
        }

        [TestMethod]
        public void Add_OverlappingAnExistingBlock_Throws()
        {
            _template.Add(new GridBlock(0, 0, 2, 2));

            Assert.ThrowsExactly<ArgumentException>(() => _template.Add(new GridBlock(1, 1, 1, 1)));
        }

        [TestMethod]
        public void Add_Rejected_ChangesNothing()
        {
            BlockTemplate template = CreateSample();
            template.Remove(0);

            // Reaches past the bounds on the left and overlaps the single block at (−1, 0).
            Assert.ThrowsExactly<ArgumentException>(() => template.Add(new GridBlock(-3, 0, 4, 1)));

            Assert.AreEqual(2, template.Count);
            AssertBounds(template, -1, 0, 2, 3);
            Assert.AreEqual(-1, template.GetCell(-3, 0));
            Assert.AreEqual(1, template.GetCell(-1, 0));
            Assert.AreEqual(0, template.Add(new GridBlock(0, 0, 1, 1)));
        }
    }

    [TestClass]
    public class GetCell
    {
        private readonly BlockTemplate _template = CreateSample();

        [TestMethod]
        public void GetCell_EveryCellOfAMultiCellBlock_ReturnsItsId()
        {
            for (int x = 0; x < 3; x++)
            {
                for (int y = 1; y < 4; y++)
                {
                    Assert.AreEqual(2, _template.GetCell(x, y), $"cell ({x}, {y})");
                }
            }
        }

        [TestMethod]
        [DataRow(0, 0, 0)]
        [DataRow(1, 0, 0)]
        [DataRow(-1, 0, 1)]
        public void GetCell_CoveredCell_ReturnsItsBlockId(int x, int y, int expected) => Assert.AreEqual(expected, _template.GetCell(x, y));

        [TestMethod]
        [DataRow(2, 0)]
        [DataRow(-1, 1)]
        [DataRow(-1, 3)]
        public void GetCell_EmptyCellInsideTheBounds_ReturnsMinusOne(int x, int y) => Assert.AreEqual(-1, _template.GetCell(x, y));

        [TestMethod]
        [DataRow(-2, 0)]
        [DataRow(3, 0)]
        [DataRow(0, -1)]
        [DataRow(0, 4)]
        [DataRow(BlockGridStorage.MaxCell, BlockGridStorage.MinCell)]
        [DataRow(int.MinValue, int.MaxValue)]
        public void GetCell_OutsideTheBounds_ReturnsMinusOne(int x, int y) => Assert.AreEqual(-1, _template.GetCell(x, y));
    }

    [TestClass]
    public class GetBlock
    {
        [TestMethod]
        [DataRow(-1)]
        [DataRow(int.MaxValue)]
        public void GetBlock_IdOutsideSlotArray_Throws(int id) => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => CreateSample().GetBlock(id));
    }

    [TestClass]
    public class Remove
    {
        private readonly BlockTemplate _template = CreateSample();

        [TestMethod]
        public void Remove_Block_SetsItsSlotToDefaultAndLowersTheCount()
        {
            _template.Remove(2);

            Assert.AreEqual(default, _template.GetBlock(2));
            Assert.AreEqual(2, _template.Count);
        }

        [TestMethod]
        public void Remove_Block_SetsEveryCellItCoveredToMinusOne()
        {
            _template.Remove(2);

            for (int x = 0; x < 3; x++)
            {
                for (int y = 1; y < 4; y++)
                {
                    Assert.AreEqual(-1, _template.GetCell(x, y), $"cell ({x}, {y})");
                }
            }
        }

        [TestMethod]
        public void Remove_Block_LeavesOtherBlocksUnchanged()
        {
            _template.Remove(0);

            Assert.AreEqual(Single, _template.GetBlock(1));
            Assert.AreEqual(Square, _template.GetBlock(2));
            Assert.AreEqual(1, _template.GetCell(-1, 0));
            Assert.AreEqual(2, _template.GetCell(0, 1));
        }

        [TestMethod]
        [DataRow(1, 0, 0, 2, 3)]
        [DataRow(2, -1, 0, 1, 0)]
        public void Remove_BlockOnTheEdge_ShrinksTheBoundsToTheRemainingBlocks(int id, int minX, int minY, int maxX, int maxY)
        {
            _template.Remove(id);

            AssertBounds(_template, minX, minY, maxX, maxY);
        }

        [TestMethod]
        public void Remove_BlockNotDefiningAnEdge_KeepsTheBounds()
        {
            _template.Remove(0);

            AssertBounds(_template, -1, 0, 2, 3);
        }

        [TestMethod]
        public void Remove_LastBlock_LeavesTheTemplateEmpty()
        {
            _template.Remove(0);
            _template.Remove(1);
            _template.Remove(2);

            Assert.AreEqual(0, _template.Count);
            AssertBounds(_template, 0, 0, -1, -1);
        }

        [TestMethod]
        public void Remove_ThenAddInsideTheOldBounds_ExtendsTheShrunkBoundsAgain()
        {
            _template.Remove(2);

            int id = _template.Add(new GridBlock(2, 3, 1, 1));

            AssertBounds(_template, -1, 0, 2, 3);
            Assert.AreEqual(id, _template.GetCell(2, 3));
        }

        [TestMethod]
        public void Remove_Block_FreesItsCellsForANewBlock()
        {
            _template.Remove(2);

            Assert.AreEqual(2, _template.Add(new GridBlock(1, 2, 1, 1)));
            Assert.AreEqual(2, _template.GetCell(1, 2));
        }

        [TestMethod]
        public void Remove_FreeId_Throws()
        {
            _template.Remove(1);

            Assert.ThrowsExactly<ArgumentException>(() => _template.Remove(1));
        }

        [TestMethod]
        public void Remove_NeverUsedId_Throws() => Assert.ThrowsExactly<ArgumentException>(() => _template.Remove(3));

        [TestMethod]
        [DataRow(-1)]
        [DataRow(int.MaxValue)]
        public void Remove_IdOutsideSlotArray_Throws(int id) => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _template.Remove(id));
    }
}
