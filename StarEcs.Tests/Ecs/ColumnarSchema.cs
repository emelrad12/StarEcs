namespace StarEcs.Tests.Ecs;

/// <summary>
/// A columnar component with one field of each column kind (columnar components spec D8, D11, D12): numeric lanes of 1, 4 and 8 bytes, a managed reference
/// and a nested struct, which is one column. Its columns in ordinal name order are Flags, Mass, Name, Pair, X, Y (R2).
/// </summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct ColumnarBody
{
    public double X;
    public double Y;
    public float Mass;
    public string? Name;
    public byte Flags;
    public ColumnarPair Pair;
}

public struct ColumnarPair
{
    public int A;
    public int B;
}

[Component]
public struct ColumnarPlain
{
    public int Value;
}

[WithComponent(typeof(ColumnarBody), typeof(ColumnarPlain))]
public struct ColumnarShip : IArchetype;

[Tag, PartOf(typeof(ColumnarShip))]
public struct ColumnarDocked;

[WithComponent(typeof(ColumnarPlain))]
public struct ColumnarRock : IArchetype;

/// <summary>What <see cref="ColumnarDestructor"/> does: the destroyed entity's <c>Value</c> as its view read it, the entity, and the context.</summary>
public delegate void ColumnarDestroyAction<TWorld>(int value, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld;

public struct ColumnarDestructibleArchetype : IArchetype;

/// <summary>A columnar component with a destructor (columnar components spec C8). Its behavior is a managed column, so the fixture keeps no static state.</summary>
[Component(Layout = ComponentLayout.Columns), PartOf(typeof(ColumnarDestructibleArchetype))]
public partial struct ColumnarDestructor : IColumnarDestructor<ColumnarDestructor.Ref>
{
    public Delegate? Behavior;
    public int Value;

    public static void OnDestroy<TWorld>(Ref component, Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld =>
        ((ColumnarDestroyAction<TWorld>?)component.Behavior)?.Invoke(component.Value, entity, context);
}

/// <summary>
/// An archetype of three columnar components whose columns test placement (columnar components spec revision 2, R9–R11): one column, nine columns of the
/// D8 types <see cref="ColumnarBody"/> lacks, and a 12-byte struct column beside an <c>int</c> column.
/// </summary>
[WithComponent(typeof(PlacedSingle), typeof(PlacedNine), typeof(PlacedOdd))]
public struct PlacedShip : IArchetype;

[Component(Layout = ComponentLayout.Columns)]
public partial struct PlacedSingle
{
    public double Value;
}

/// <summary>Nine columns, in ordinal name order A to I.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct PlacedNine
{
    public sbyte A;
    public short B;
    public ushort C;
    public int D;
    public uint E;
    public long F;
    public ulong G;
    public nint H;
    public nuint I;
}

/// <summary>Its columns in ordinal name order are Triple, then Value.</summary>
[Component(Layout = ComponentLayout.Columns)]
public partial struct PlacedOdd
{
    public PlacedTriple Triple;
    public int Value;
}

/// <summary>Twelve bytes, a size that does not divide a 4 KiB page.</summary>
public struct PlacedTriple
{
    public int A;
    public int B;
    public int C;
}
