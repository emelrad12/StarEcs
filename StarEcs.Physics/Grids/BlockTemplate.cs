namespace StarEcs.Physics;

/// <summary>
/// An editable grid layout, the source a <see cref="BlockGridStorage"/> is later sized and filled from. It has the storage's shape, a slot array of blocks
/// and a cell array of block ids or −1, with free ids on a stack, but both arrays grow: <see cref="Add"/> calls <see cref="Grow"/> when no id is free,
/// and resizes the cell array, with spare room, when a block lands outside it. The occupied bounds always describe the blocks currently in the template;
/// the allocated cell array never shrinks, as only the template being edited is alive at a time.
/// </summary>
public sealed class BlockTemplate
{
    private const int InitialCapacity = 4;

    private readonly Stack<int> _freeIds = new();
    private GridBlock[] _blocks = [];
    private int[] _cells = [];

    /// <summary>The lowest occupied cell on the x axis. 0 while the template is empty.</summary>
    public int MinX => throw new NotImplementedException();

    /// <summary>The lowest occupied cell on the y axis. 0 while the template is empty.</summary>
    public int MinY => throw new NotImplementedException();

    /// <summary>The highest occupied cell on the x axis. −1 while the template is empty, so the bounds hold no cell.</summary>
    public int MaxX => throw new NotImplementedException();

    /// <summary>The highest occupied cell on the y axis. −1 while the template is empty, so the bounds hold no cell.</summary>
    public int MaxY => throw new NotImplementedException();

    /// <summary>The number of blocks in the template.</summary>
    public int Count => throw new NotImplementedException();

    /// <summary>The number of slots, free ones included.</summary>
    public int Capacity => throw new NotImplementedException();

    /// <summary>
    /// Stores <paramref name="block"/> under an id popped from the free stack, calling <see cref="Grow"/> first when the stack is empty, writes the id into
    /// every cell it covers, extends the occupied bounds to hold it, and returns the id. A block outside the allocated cell array resizes it with spare
    /// room. Throws <see cref="ArgumentException"/>, changing nothing, when the block's size is below 1, a covered cell lies outside
    /// <see cref="BlockGridStorage.MinCell"/>…<see cref="BlockGridStorage.MaxCell"/>, or a covered cell is already occupied.
    /// </summary>
    public int Add(GridBlock block) => throw new NotImplementedException();

    /// <summary>
    /// Removes the block <paramref name="id"/>: its slot becomes default, every cell it covered becomes −1, the id is pushed onto the free stack, and the
    /// occupied bounds shrink to the remaining blocks. An id outside the slot array throws <see cref="ArgumentOutOfRangeException"/>, and a free id throws
    /// <see cref="ArgumentException"/>.
    /// </summary>
    public void Remove(int id) => throw new NotImplementedException();

    /// <summary>The block stored under <paramref name="id"/>, which is default for a free slot. An id outside the slot array throws.</summary>
    public GridBlock GetBlock(int id) => throw new NotImplementedException();

    /// <summary>The id of the block covering cell (<paramref name="x"/>, <paramref name="y"/>), or −1 for an empty cell.</summary>
    public int GetCell(int x, int y) => throw new NotImplementedException();

    /// <summary>
    /// Doubles the slot array, starting from <see cref="InitialCapacity"/>, and pushes the new ids onto the free stack so that the lowest new id is popped
    /// first. Called by <see cref="Add"/> when the stack is empty.
    /// </summary>
    private void Grow() => throw new NotImplementedException();
}
