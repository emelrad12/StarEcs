namespace StarEcs.Physics;

/// <summary>
/// Placeholder for a stored block until block types exist: only its footprint, a <see cref="Width"/>×<see cref="Height"/> rectangle of cells whose lowest
/// cell is (<see cref="X"/>, <see cref="Y"/>). A default block, with zero size, marks a free slot.
/// </summary>
public readonly record struct GridBlock(int X, int Y, int Width, int Height);

/// <summary>
/// A grid's block storage. Blocks are kept in a slot array, and the grid is a dense array of cells over fixed bounds, each holding the id of the block
/// covering it or −1. The bounds and the slot count are set at construction and never change; sizing them is the template's job. Free ids are kept on a
/// stack: <see cref="Add"/> pops one and <see cref="Remove"/> pushes it back.
/// </summary>
public sealed class BlockGridStorage
{
    /// <summary>The lowest and highest cell index the bounds may reach on each axis.</summary>
    public const int MinCell = -2048;

    public const int MaxCell = 2048;

    private readonly Stack<int> _freeIds;
    private readonly GridBlock[] _blocks;
    private readonly int[] _cells;
    private readonly int _width;
    private readonly int _height;

    /// <summary>
    /// Creates empty storage over the cells (<paramref name="minX"/>, <paramref name="minY"/>)…(<paramref name="maxX"/>, <paramref name="maxY"/>),
    /// inclusive, with <paramref name="capacity"/> slots whose ids are handed out lowest first. Throws <see cref="ArgumentOutOfRangeException"/> when a
    /// bound lies outside <see cref="MinCell"/>…<see cref="MaxCell"/>, a minimum exceeds its maximum, or the capacity is below 1.
    /// </summary>
    public BlockGridStorage(int minX, int minY, int maxX, int maxY, int capacity)
    {
        ValidateAxis(minX, maxX, nameof(minX), nameof(maxX));
        ValidateAxis(minY, maxY, nameof(minY), nameof(maxY));
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);

        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
        _width = maxX - minX + 1;
        _height = maxY - minY + 1;
        _cells = new int[_width * _height];
        Array.Fill(_cells, -1);
        _blocks = new GridBlock[capacity];
        _freeIds = new Stack<int>(capacity);
        for (int id = capacity - 1; id >= 0; id--)
        {
            _freeIds.Push(id);
        }
    }

    /// <summary>The lowest cell of the bounds on the x axis.</summary>
    public int MinX { get; }

    /// <summary>The lowest cell of the bounds on the y axis.</summary>
    public int MinY { get; }

    /// <summary>The highest cell of the bounds on the x axis.</summary>
    public int MaxX { get; }

    /// <summary>The highest cell of the bounds on the y axis.</summary>
    public int MaxY { get; }

    /// <summary>The number of slots, free ones included.</summary>
    public int Capacity => _blocks.Length;

    /// <summary>
    /// Stores <paramref name="block"/> under an id popped from the free stack, writes the id into every cell it covers, and returns the id. Throws
    /// <see cref="ArgumentException"/>, changing nothing, when the block's size is below 1, it reaches outside the bounds, or a covered cell is already
    /// occupied, and <see cref="InvalidOperationException"/> when no id is free.
    /// </summary>
    public int Add(GridBlock block)
    {
        if (block.Width < 1 || block.Height < 1)
        {
            throw new ArgumentException($"Block {block} must be at least 1×1.", nameof(block));
        }

        if (block.X < MinX || block.Y < MinY || (long)block.X + block.Width - 1 > MaxX || (long)block.Y + block.Height - 1 > MaxY)
        {
            throw new ArgumentException($"Block {block} reaches outside the bounds ({MinX}, {MinY})…({MaxX}, {MaxY}).", nameof(block));
        }

        for (int y = block.Y; y < block.Y + block.Height; y++)
        {
            for (int x = block.X; x < block.X + block.Width; x++)
            {
                int occupant = GetCell(x, y);
                if (occupant != -1)
                {
                    throw new ArgumentException($"Block {block} overlaps block {occupant} at cell ({x}, {y}).", nameof(block));
                }
            }
        }

        if (!_freeIds.TryPop(out int id))
        {
            throw new InvalidOperationException($"All {Capacity} block slots are in use.");
        }

        _blocks[id] = block;
        FillCells(block, id);
        return id;
    }

    /// <summary>
    /// Removes the block <paramref name="id"/>: its slot becomes default, every cell it covered becomes −1, and the id is pushed onto the free stack. An id
    /// outside the slot array throws <see cref="ArgumentOutOfRangeException"/>, and a free id throws <see cref="ArgumentException"/>.
    /// </summary>
    public void Remove(int id)
    {
        GridBlock block = GetBlock(id);
        if (block == default)
        {
            throw new ArgumentException($"Id {id} is free.", nameof(id));
        }

        FillCells(block, -1);
        _blocks[id] = default;
        _freeIds.Push(id);
    }

    /// <summary>The block stored under <paramref name="id"/>, which is default for a free slot. An id outside the slot array throws.</summary>
    public GridBlock GetBlock(int id)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)id, (uint)_blocks.Length, nameof(id));
        return _blocks[id];
    }

    /// <summary>The id of the block covering cell (<paramref name="x"/>, <paramref name="y"/>), or −1 for an empty cell or one outside the bounds.</summary>
    public int GetCell(int x, int y)
    {
        long column = (long)x - MinX;
        long row = (long)y - MinY;
        return (ulong)column < (ulong)_width && (ulong)row < (ulong)_height ? _cells[row * _width + column] : -1;
    }

    private static void ValidateAxis(int min, int max, string minName, string maxName)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(min, MinCell, minName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(max, MaxCell, maxName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(min, max, minName);
    }

    // Writes the value into every cell the block covers; the block lies inside the bounds.
    private void FillCells(GridBlock block, int value)
    {
        for (int row = block.Y - MinY; row < block.Y - MinY + block.Height; row++)
        {
            _cells.AsSpan(row * _width + block.X - MinX, block.Width).Fill(value);
        }
    }
}
