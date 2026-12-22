using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace StarEcs;

/// <summary>How a component's fields are stored in each archetype (columnar components spec D1).</summary>
public enum ComponentLayout
{
    /// <summary>One array of whole structs per archetype: the default.</summary>
    Structs,

    /// <summary>
    /// One array per field, a column (D2). The struct must be <c>partial</c> and have only public, mutable instance fields (D10); the StarEcs generator adds
    /// its <c>Ref</c>, <c>ReadOnlyRef</c>, <c>Columns</c> and <c>ReadOnlyColumns</c> views and its <c>Of</c> methods (D3).
    /// </summary>
    Columns,
}

/// <summary>
/// What the StarEcs generator adds to a columnar component: the gather and scatter of a whole value that <see cref="IEntity.Read{TComponent}"/> and
/// <see cref="IEntity.Set{TComponent}"/> use. Implemented only by generated code.
/// </summary>
/// <typeparam name="TSelf">The component.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IColumnarComponent<TSelf> where TSelf : struct, IColumnarComponent<TSelf>
{
    /// <summary>The slot's fields gathered into a value.</summary>
    static abstract TSelf Load(ColumnSlot slot);

    /// <summary>Scatters <paramref name="value"/>'s fields into the slot's columns.</summary>
    static abstract void Store(ColumnSlot slot, in TSelf value);
}

/// <summary>
/// What the StarEcs generator adds to a columnar component's per-entity views, so the runtime can create the <c>Ref</c> that a columnar destructor takes and
/// the <c>ReadOnlyRef</c> that a columnar spawn hook takes. Implemented only by generated code.
/// </summary>
/// <typeparam name="TSelf">The generated view itself.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IColumnarView<TSelf> where TSelf : IColumnarView<TSelf>, allows ref struct
{
    /// <summary>The view over the slot.</summary>
    static abstract TSelf Create(ColumnSlot slot);
}

/// <summary>
/// A columnar component's columns for one archetype in one world (columnar components spec C2, R13): each column's array, the element at which the column
/// starts in it, and the capacity, which every column holds from its start. The object stays the same while the world lives; growth publishes new arrays and
/// starts into it, and disposal releases them. Part of the generator contract: generated code only passes it to <see cref="GeneratedColumns"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ColumnSet
{
    /// <summary>The columns of no archetype: what a component's columns are before its world creates them and after it is disposed.</summary>
    internal static readonly ColumnSet Empty = new([]);

    private readonly Array[] _empty;
    private readonly Array[] _arrays;
    private readonly int[] _starts;
    private readonly nint[] _bases;
    private int _capacity;

    /// <summary>Columns of capacity 0, one per array of <paramref name="empty"/>, which are empty arrays of each column's type.</summary>
    internal ColumnSet(Array[] empty)
    {
        _empty = empty;
        _arrays = [.. empty];
        _starts = new int[empty.Length];
        _bases = new nint[empty.Length];
    }

    internal int Count => _arrays.Length;

    /// <summary>The slots every column holds from its start.</summary>
    internal int Capacity
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _capacity;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Array GetArray(int column) => _arrays[column];

    /// <summary>The element of column <paramref name="column"/>'s array that holds slot 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int GetStart(int column) => _starts[column];

    /// <summary>The pinned address of slot 0 for column <paramref name="column"/>, or 0 for a managed column.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal nint GetBase(int column) => _bases[column];

    /// <summary>
    /// Replaces every column with <paramref name="columns"/>. Each array must hold the capacity from its start, which the unchecked references of
    /// <see cref="ColumnSlot"/> and <see cref="ColumnPiece"/> rely on (R14).
    /// </summary>
    internal void Publish(ColumnArrays columns)
    {
        if (columns.Capacity < 0) throw new InvalidOperationException($"Column capacity {columns.Capacity} cannot be negative.");
        if (columns.Arrays.Length != _arrays.Length || columns.Starts.Length != _starts.Length || columns.Bases.Length != _bases.Length)
            throw new InvalidOperationException($"Expected {_arrays.Length} columns, got {columns.Arrays.Length} arrays, {columns.Starts.Length} starts and {columns.Bases.Length} bases.");

        for (var column = 0; column < _arrays.Length; column++)
            if (columns.Starts[column] < 0 || (long)columns.Starts[column] + columns.Capacity > columns.Arrays[column].Length)
                throw new InvalidOperationException($"Column {column} does not hold {columns.Capacity} slots from element {columns.Starts[column]}.");

        for (var column = 0; column < _arrays.Length; column++)
        {
            _arrays[column] = columns.Arrays[column];
            _starts[column] = columns.Starts[column];
            _bases[column] = columns.Bases[column];
        }

        _capacity = columns.Capacity;
    }

    /// <summary>Sets the slot's element of every column to its default.</summary>
    internal void Reset(int slot)
    {
        for (var column = 0; column < _arrays.Length; column++) Array.Clear(_arrays[column], _starts[column] + slot, 1);
    }

    /// <summary>Releases the arrays: every access afterwards throws, as the capacity is 0.</summary>
    internal void Release()
    {
        _capacity = 0;
        for (var column = 0; column < _arrays.Length; column++)
        {
            _arrays[column] = _empty[column];
            _starts[column] = 0;
            _bases[column] = 0;
        }
    }

    /// <summary>Returns a reference to slot <paramref name="slot"/> in <paramref name="column"/> after the caller has checked the slot range.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref T GetRef<T>(int column, int slot)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Unsafe.As<T[]>(_arrays[column])), (nint)_starts[column] + slot);

        unsafe { return ref Unsafe.Add(ref Unsafe.AsRef<T>((void*)_bases[column]), slot); }
    }

    /// <summary>Throws when <paramref name="count"/> slots from <paramref name="slot"/> are not all inside the capacity.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CheckSlots(int slot, int count)
    {
        // In 64 bits a negative slot or count is past every capacity.
        if ((ulong)(uint)slot + (uint)count > (uint)_capacity) ThrowOutside(slot, count, _capacity);
    }

    [DoesNotReturn]
    private static void ThrowOutside(int slot, int count, int capacity) => throw new ArgumentOutOfRangeException(nameof(slot), slot,
        $"{count} slots from slot {slot} do not lie inside the columns' capacity of {capacity}.");
}

/// <summary>
/// A columnar component's grown columns, which <see cref="ColumnSet.Publish"/> takes: each column's array, start, and pinned slot-0 address (0 for a managed
/// column), and their capacity.
/// </summary>
internal sealed record ColumnArrays(Array[] Arrays, int[] Starts, nint[] Bases, int Capacity);

/// <summary>
/// Slots of a columnar component's columns, from which a generated <c>Ref</c> view takes a reference into each column (columnar components spec C3, R3):
/// <c>count</c> slots from <c>slot</c>, checked once to lie inside the columns' capacity (R14). Part of the generator contract: only StarEcs and generated code
/// create one, and generated code reads each column as its own field's type.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly ref struct ColumnSlot
{
    private readonly ColumnSet _columns;
    private readonly int _slot;

    internal ColumnSlot(ColumnSet columns, int slot, int count)
    {
        columns.CheckSlots(slot, count);
        _columns = columns;
        _slot = slot;
    }

    /// <summary>The first slot's element of column <paramref name="column"/>; every column holds every slot, so a view may reach the later ones.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T Get<T>(int column) => ref _columns.GetRef<T>(column, _slot);

    /// <summary>Reads column <paramref name="column"/> at the slot without taking a managed reference for a pinned column.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T Read<T>(int column)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            return Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Unsafe.As<T[]>(_columns.GetArray(column))), (nint)_columns.GetStart(column) + _slot);

        unsafe { return Unsafe.Read<T>((byte*)_columns.GetBase(column) + (nint)_slot * Unsafe.SizeOf<T>()); }
    }
}

/// <summary>
/// One vector piece of a columnar component's columns, from which a generated <c>Columns</c> view takes each column's start and the piece's
/// <see cref="PieceLanes"/> (columnar components spec C4). The piece is checked once to lie inside the columns' capacity (R14). Part of the generator contract,
/// as <see cref="ColumnSlot"/> is.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly ref struct ColumnPiece
{
    private readonly ColumnSet _columns;
    private readonly QueryBatch _batch;

    internal ColumnPiece(ColumnSet columns, QueryBatch batch)
    {
        columns.CheckSlots(batch.FirstSlot, batch.Length);
        _columns = columns;
        _batch = batch;
    }

    /// <summary>The piece's length and matched lanes, which every column of the view shares.</summary>
    public PieceLanes Lanes
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => new(_batch.Mask, _batch.Length, _batch.IsFull);
    }

    /// <summary>The piece's first element of column <paramref name="column"/>, which holds the whole piece.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T Start<T>(int column) => ref _columns.GetRef<T>(column, _batch.FirstSlot);
}

/// <summary>
/// A vector piece's length and the bits of its matched entities, held once by a generated <c>Columns</c> view for all its columns (columnar components
/// spec C4). Part of the generator contract, as <see cref="ColumnSlot"/> is.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly ref struct PieceLanes
{
    // A null reference when the whole piece matched, so a full piece's stores test one register and read no mask (D7).
    private readonly ref readonly ulong _mask;
    private readonly int _length;

    internal PieceLanes(ReadOnlySpan<ulong> mask, int length, bool isFull)
    {
        _mask = ref isFull ? ref Unsafe.NullRef<ulong>() : ref MemoryMarshal.GetReference(mask);
        _length = length;
    }

    /// <summary>The column whose piece starts at <paramref name="start"/>, which <see cref="ColumnPiece.Start{T}"/> checked.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Column<T> Over<T>(ref T start) => new(ref start, this);

    /// <summary>The read-only column whose piece starts at <paramref name="start"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlyColumn<T> OverReadOnly<T>(ref readonly T start) => new(in start, _length);

    internal int Length => _length;

    internal bool IsFull => Unsafe.IsNullRef(in _mask);

    /// <summary>The piece's bits from <paramref name="index"/>, for a partial piece; <paramref name="index"/> lies inside the piece.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ulong BitsFrom(int index) => Unsafe.Add(ref Unsafe.AsRef(in _mask), index >> 6) >> (index & 63);
}

/// <summary>
/// One field's elements for one vector piece of a vectorized query (columnar components spec C4): <see cref="Span"/> covers every entity of the piece,
/// matched or not. <see cref="Load"/> and <see cref="Store"/> move whole <c>Vector256&lt;T&gt;</c> lanes for every type <c>Vector256</c> supports (D8).
/// </summary>
/// <remarks>
/// <see cref="Store"/> writes only the lanes whose entity matched unless the whole piece matched (D7), keeping the batched queries spec's masked-write
/// contract (C7) for you; <see cref="StoreUnmasked"/> writes every lane, and writing through <see cref="Span"/> is bound by that contract as before.
/// </remarks>
public readonly ref struct Column<T>
{
    private readonly ref T _start;
    private readonly PieceLanes _lanes;

    internal Column(ref T start, PieceLanes lanes)
    {
        _start = ref start;
        _lanes = lanes;
    }

    /// <summary>The piece's elements: the query's <c>VectorSize</c> of them, from the piece's first slot.</summary>
    public Span<T> Span => MemoryMarshal.CreateSpan(ref _start, _lanes.Length);

    /// <summary>
    /// The <c>Vector256&lt;T&gt;.Count</c> elements from <paramref name="index"/>, which must be a multiple of the lane count with the whole vector inside the
    /// piece (R8). A type <c>Vector256</c> does not support throws <see cref="NotSupportedException"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<T> Load(int index)
    {
        ColumnLanes.Check<T>(index, _lanes.Length);
        return Vector256.LoadUnsafe(ref _start, (nuint)index);
    }

    /// <summary>
    /// Writes <paramref name="value"/> to the elements from <paramref name="index"/>, keeping the old element in every lane whose entity did not match unless
    /// the whole piece matched (D7). Checked as <see cref="Load"/> is.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Store(int index, Vector256<T> value)
    {
        ColumnLanes.Check<T>(index, _lanes.Length);
        if (!_lanes.IsFull)
            value = Vector256.ConditionalSelect(LaneMasks.Create<T>(_lanes.BitsFrom(index)), value, Vector256.LoadUnsafe(ref _start, (nuint)index));

        value.StoreUnsafe(ref _start, (nuint)index);
    }

    /// <summary>Writes every lane of <paramref name="value"/>, for a caller that knows every lane's entity matched. Checked as <see cref="Load"/> is.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void StoreUnmasked(int index, Vector256<T> value)
    {
        ColumnLanes.Check<T>(index, _lanes.Length);
        value.StoreUnsafe(ref _start, (nuint)index);
    }
}

/// <summary>One field's elements for one vector piece, read-only: <see cref="Column{T}"/> without writes.</summary>
public readonly ref struct ReadOnlyColumn<T>
{
    private readonly ref readonly T _start;
    private readonly int _length;

    internal ReadOnlyColumn(ref readonly T start, int length)
    {
        _start = ref start;
        _length = length;
    }

    /// <inheritdoc cref="Column{T}.Span"/>
    public ReadOnlySpan<T> Span => MemoryMarshal.CreateReadOnlySpan(in _start, _length);

    /// <inheritdoc cref="Column{T}.Load"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<T> Load(int index)
    {
        ColumnLanes.Check<T>(index, _length);
        return Vector256.LoadUnsafe(in _start, (nuint)index);
    }
}

/// <summary>The index rule of <see cref="Column{T}"/> and <see cref="ReadOnlyColumn{T}"/> (R8), with its throw kept out of line so the checks inline.</summary>
internal static class ColumnLanes
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Check<T>(int index, int length)
    {
        // Reading the lane count throws NotSupportedException for a type Vector256 does not support. Signed int avoids uint-to-ulong widening and movsxd in
        // counted loops while staying faster than combining the two branches with bitwise OR on Zen 5.
        var lanes = Vector256<T>.Count;
        if (index < 0 || index > length - lanes || (index & (lanes - 1)) != 0) ThrowBadIndex(index, lanes, length);
    }

    [DoesNotReturn]
    private static void ThrowBadIndex(int index, int lanes, int length) => throw new ArgumentOutOfRangeException(nameof(index), index,
        $"A column vector starts at a multiple of {lanes} and lies inside the piece of {length}.");
}

/// <summary>
/// What StarEcs and generated code use to reach a columnar component's columns (columnar components spec C5, C6). Part of the generator contract, as
/// <see cref="GeneratedQuery"/> is.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedColumns
{
    /// <summary>The archetype's columns of the component, for a query's range.</summary>
    public static ColumnSet GetColumns<TWorld, TArchetype, TComponent>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TComponent : struct =>
        ComponentColumns<TWorld, TArchetype, TComponent>.Columns;

    /// <summary>
    /// <paramref name="count"/> slots of the columns from <paramref name="slot"/>, for a per-entity query's <c>Ref</c> view of a word: the visitor creates the
    /// view once and offsets it to each slot.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ColumnSlot CreateSlot(ColumnSet columns, int slot, int count) => new(columns, slot, count);

    /// <summary>A piece of the columns, for a vectorized query's <c>Columns</c> view.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ColumnPiece CreatePiece(ColumnSet columns, QueryBatch batch) => new(columns, batch);

    /// <summary>
    /// The entity's slot. The archetype is unchecked like <c>Get&lt;TComponent&gt;()</c> on the typed handle, as the analyzer proves the membership (SECS005);
    /// the slot is checked against the columns' capacity.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ColumnSlot Locate<TWorld, TArchetype, TComponent>(Entity<TWorld, TArchetype> entity)
        where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TComponent : struct =>
        new(ComponentColumns<TWorld, TArchetype, TComponent>.Columns, entity.Slot, 1);

    /// <summary>The entity's slot, checked as <c>Get&lt;TComponent&gt;()</c> is on the world handle.</summary>
    public static ColumnSlot Locate<TWorld, TComponent>(Entity<TWorld> entity) where TWorld : struct, IWorld where TComponent : struct
    {
        EntityHandle.ThrowIfNone(entity.Generation);
        ColumnSet? columns = ArchetypeTable<TWorld, TComponent, ColumnSet>.Find(entity.ArchetypeId);
        if (columns is null)
        {
            WorldState<TWorld>.ThrowIfInactive();
            throw Columnar<TComponent>.Missing();
        }

        return new(columns, entity.Slot, 1);
    }

    /// <summary>The entity's slot, checked as <c>Get&lt;TComponent&gt;()</c> is on the plain handle.</summary>
    public static ColumnSlot Locate<TComponent>(Entity entity) where TComponent : struct
    {
        EntityHandle.ThrowIfNone(entity.Generation);
        ColumnSet? columns = ArchetypeTable<TComponent, ColumnSet>.Find(entity.WorldId, entity.ArchetypeId);
        if (columns is null)
        {
            WorldRuntime.Get(entity.WorldId).ThrowIfInactive();
            throw Columnar<TComponent>.Missing();
        }

        return new(columns, entity.Slot, 1);
    }
}

/// <summary>One columnar component's columns for one archetype in one world (columnar components spec C2): the object stays while the world lives.</summary>
internal static class ComponentColumns<TWorld, TArchetype, TComponent> where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TComponent : struct
{
    internal static ColumnSet Columns = ColumnSet.Empty;
}

/// <summary>What a component type's layout means to the handles, resolved once per type.</summary>
internal static class Columnar<TComponent> where TComponent : struct
{
    /// <summary>Whether the component is columnar. A static readonly value, so the struct-layout paths of the handles compile without the check.</summary>
    internal static readonly bool IsColumnar = ColumnarLayout.IsColumnar(typeof(TComponent));

    private static readonly ColumnarAccessor<TComponent>? Accessor = ColumnarLayout.HasViews(typeof(TComponent))
        ? (ColumnarAccessor<TComponent>)Activator.CreateInstance(typeof(GeneratedColumnarAccessor<>).MakeGenericType(typeof(TComponent)))!
        : null;

    /// <summary>The slot's whole value. The schema guarantees every columnar component of a world has its generated views (R7).</summary>
    internal static TComponent Load(ColumnSlot slot) => Accessor!.Load(slot);

    internal static void Store(ColumnSlot slot, in TComponent value) => Accessor!.Store(slot, value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static InvalidOperationException Missing() => new($"The entity's archetype has no {typeof(TComponent)} component.");

    /// <summary>The failure of <c>Get&lt;TComponent&gt;()</c> on a columnar component, which has no single element to return a reference to (D6, C7).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static InvalidOperationException NoReference() => new(
        $"{typeof(TComponent)} is a columnar component, which has no single element to return a reference to. Use Set, Read, or {typeof(TComponent).Name}.Of.");
}

/// <summary>A columnar component's generated gather and scatter, reached from code generic over the component (R6).</summary>
internal abstract class ColumnarAccessor<TComponent> where TComponent : struct
{
    internal abstract TComponent Load(ColumnSlot slot);

    internal abstract void Store(ColumnSlot slot, in TComponent value);
}

internal sealed class GeneratedColumnarAccessor<TComponent> : ColumnarAccessor<TComponent> where TComponent : struct, IColumnarComponent<TComponent>
{
    internal override TComponent Load(ColumnSlot slot) => TComponent.Load(slot);

    internal override void Store(ColumnSlot slot, in TComponent value) => TComponent.Store(slot, value);
}

/// <summary>Reads a component type's layout and columns (columnar components spec C1, R2).</summary>
internal static class ColumnarLayout
{
    /// <summary>The names the generated members take, which a columnar component's fields may not use (R5).</summary>
    internal static readonly IReadOnlySet<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal) { "Ref", "ReadOnlyRef", "Columns", "ReadOnlyColumns", "Of", "Load", "Store" };

    internal static bool IsColumnar(Type component) => component.GetCustomAttribute<ComponentAttribute>(false)?.Layout == ComponentLayout.Columns;

    /// <summary>The component's instance fields in column order: the ordinal order of their names (R2).</summary>
    internal static FieldInfo[] GetFields(Type component) =>
        [.. component.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderBy(static field => field.Name, StringComparer.Ordinal)];

    /// <summary>Whether the generator added the component's views and its <see cref="IColumnarComponent{TSelf}"/> (R7).</summary>
    internal static bool HasViews(Type component) => ImplementsForItself(component, typeof(IColumnarComponent<>));

    /// <summary>The component's generated <c>Ref</c> view, or null when it has none.</summary>
    internal static Type? GetRefType(Type component) => GetView(component, "Ref");

    /// <summary>The component's generated <c>ReadOnlyRef</c> view, or null when it has none.</summary>
    internal static Type? GetReadOnlyRefType(Type component) => GetView(component, "ReadOnlyRef");

    private static Type? GetView(Type component, string name) =>
        component.GetNestedType(name, BindingFlags.Public) is { } view && ImplementsForItself(view, typeof(IColumnarView<>)) ? view : null;

    /// <summary>Whether the type implements the generic interface <paramref name="definition"/> with itself as the type argument.</summary>
    private static bool ImplementsForItself(Type type, Type definition) => type.GetInterfaces()
        .Any(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == definition && candidate.GenericTypeArguments[0] == type);

    /// <summary>The <c>TRef</c> of each <see cref="IColumnarDestructor{TRef}"/> the component implements.</summary>
    private static Type[] GetDestructorRefTypes(Type component) => [.. component.GetInterfaces()
        .Where(static candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition() == typeof(IColumnarDestructor<>))
        .Select(static candidate => candidate.GenericTypeArguments[0])];

    /// <summary>The <c>TRef</c> of the component's <see cref="IColumnarDestructor{TRef}"/>, or null when it has none; the schema allows only its own Ref (R4).</summary>
    internal static Type? GetDestructorRefType(Type component) => GetDestructorRefTypes(component).FirstOrDefault();

    /// <summary>Every columnar rule the component breaks (C1, D10, R4, R5, R7), or none.</summary>
    internal static IEnumerable<string> GetViolations(Type component)
    {
        FieldInfo[] fields = GetFields(component);
        if (fields.Length == 0) yield return "a columnar component needs at least one field";

        foreach (FieldInfo field in fields)
        {
            if (field.Name.StartsWith('<') && field.Name.EndsWith(">k__BackingField", StringComparison.Ordinal))
            {
                yield return $"auto-property {field.Name[1..field.Name.IndexOf('>')]} is not a column; a columnar component stores only public, mutable fields";
                continue;
            }

            if (!field.IsPublic) yield return $"field {field.Name} is not public";
            if (field.IsInitOnly) yield return $"field {field.Name} is readonly";
            if (field.IsDefined(typeof(FixedBufferAttribute), false)) yield return $"field {field.Name} is a fixed-size buffer, which cannot be a column";
            else if (field.FieldType.IsPointer || field.FieldType.IsFunctionPointer) yield return $"field {field.Name} is a pointer, which cannot be a column";
            if (ReservedNames.Contains(field.Name)) yield return $"field {field.Name} uses a name the generated views take";
        }

        foreach (FieldInfo field in component.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            if (ReservedNames.Contains(field.Name)) yield return $"field {field.Name} uses a name the generated views take";

        bool hasViews = HasViews(component);
        if (!hasViews) yield return "it lacks its generated views; declare it partial and build it with the StarEcs generator";

        // The generator emits Ref, ReadOnlyRef, Columns and ReadOnlyColumns as nested types, so a valid columnar component has them when it has its views;
        // when a user declared one of them, the generator skipped emitting views (R5). Of, Load and Store are never generated as nested types.
        foreach (Type nested in component.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            if (ReservedNames.Contains(nested.Name) && (!hasViews || nested.Name is "Of" or "Load" or "Store"))
                yield return $"nested type {nested.Name} uses a name the generated views take";

        if (!hasViews)
        {
            foreach (PropertyInfo property in component.GetProperties(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                if (ReservedNames.Contains(property.Name)) yield return $"property {property.Name} uses a name the generated views take";

            foreach (MethodInfo method in component.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                if (!method.IsSpecialName && ReservedNames.Contains(method.Name)) yield return $"method {method.Name} uses a name the generated views take";
        }

        if (typeof(IComponentDestructor).IsAssignableFrom(component))
            yield return $"a columnar component's destructor implements IColumnarDestructor<{component.Name}.Ref>, not IComponentDestructor";

        Type? refType = GetRefType(component);
        foreach (Type destructorRef in GetDestructorRefTypes(component).Where(destructorRef => destructorRef != refType))
            yield return $"its destructor implements IColumnarDestructor<{destructorRef.Name}>; a columnar component's destructor takes its own Ref";
    }
}

/// <summary>
/// Where a columnar component's columns start (columnar components spec revision 2): column k of n starts at an address whose offset in its 4 KiB page is
/// 64 × ⌊64k / n⌋ (R9), so the component's columns are spread evenly over the page on cache lines, and two of them never partly overlap in the low 12
/// address bits that a load is first checked against older stores by.
/// </summary>
internal static class ColumnPlacement
{
    private const int Page = 4096;
    private const int Line = 64;

    /// <summary>The offset in its page at which column <paramref name="column"/> of <paramref name="columnCount"/> starts (R9).</summary>
    internal static int GetTarget(int column, int columnCount) => Line * (Page / Line * column / columnCount);

    /// <summary>The elements a placed column's array holds past its capacity: enough to reach any offset in a page (R11).</summary>
    internal static int GetSlack(int elementSize) => (Page + elementSize - 1) / elementSize;

    /// <summary>
    /// The element of an array whose data starts at <paramref name="address"/> that lies at <paramref name="target"/> in its page or, when the element size
    /// cannot reach it, the nearest after it (R10). It is always below <see cref="GetSlack"/>.
    /// </summary>
    internal static int GetStart(nint address, int elementSize, int target)
    {
        int best = 0, bestDistance = Page;
        for (var element = 0; element < GetSlack(elementSize) && bestDistance != 0; element++)
        {
            var distance = (int)((address + (nint)element * elementSize - target) & (Page - 1));
            if (distance < bestDistance)
            {
                best = element;
                bestDistance = distance;
            }
        }

        return best;
    }
}

/// <summary>Allocates a column type's arrays (columnar components spec revision 2, R11, R12), created once per column when its storage is built.</summary>
internal abstract class ColumnAllocator
{
    internal static ColumnAllocator For(Type type) => (ColumnAllocator)Activator.CreateInstance(typeof(ColumnAllocator<>).MakeGenericType(type))!;

    /// <summary>An empty array of the column's type.</summary>
    internal abstract Array Empty { get; }

    /// <summary>
    /// An array holding <paramref name="capacity"/> elements from <paramref name="start"/>. A column of a type without managed references is pinned and
    /// starts at <paramref name="target"/> in its page (R10, R12), returning its slot-0 address in <paramref name="pinnedBase"/>; any other starts at
    /// element 0 with no slack and a base of 0.
    /// </summary>
    internal abstract Array Allocate(int capacity, int target, out int start, out nint pinnedBase);
}

internal sealed class ColumnAllocator<T> : ColumnAllocator
{
    internal override Array Empty => Array.Empty<T>();

    internal override Array Allocate(int capacity, int target, out int start, out nint pinnedBase)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            start = 0;
            pinnedBase = 0;
            return new T[capacity];
        }

        // Pinned, so the start and slot-0 address computed from the address stay right: the GC never moves the array.
        var size = Unsafe.SizeOf<T>();
        var array = GC.AllocateArray<T>(checked(capacity + ColumnPlacement.GetSlack(size)), pinned: true);
        var dataAddress = Marshal.UnsafeAddrOfPinnedArrayElement(array, 0);
        start = ColumnPlacement.GetStart(dataAddress, size, target);
        pinnedBase = dataAddress + (nint)start * size;
        return array;
    }
}

/// <summary>
/// A columnar component's columns for one archetype in one world (columnar components spec C2, R1, R13): one array per field in column order, grown, reset
/// and released with the archetype, each placed at its target (revision 2). The <see cref="ColumnSet"/> holding them stays the same while the world lives,
/// so growth only publishes into it.
/// </summary>
internal sealed class ColumnarComponentStorage<TWorld, TArchetype, TComponent> : ComponentStorage<TWorld>
    where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TComponent : struct
{
    private readonly int _worldId;
    private readonly int _archetypeId;
    private readonly ColumnAllocator[] _allocators;
    private readonly ColumnSet _columns;

    public ColumnarComponentStorage(int archetypeId, int archetypeCount)
    {
        _worldId = WorldId<TWorld>.Get();
        _archetypeId = archetypeId;
        _allocators = [.. ColumnarLayout.GetFields(typeof(TComponent)).Select(static field => ColumnAllocator.For(field.FieldType))];
        _columns = new ColumnSet([.. _allocators.Select(static allocator => allocator.Empty)]);
        ComponentColumns<TWorld, TArchetype, TComponent>.Columns = _columns;
        ArchetypeTable<TWorld, TComponent, ColumnSet>.Attach(archetypeId, archetypeCount, _columns);
        ArchetypeTable<TComponent, ColumnSet>.Attach(_worldId, archetypeId, ProgramState.Schema.Worlds.Count, archetypeCount, _columns);
    }

    /// <summary>
    /// Grows every column, each placed at its target (R15), and publishes them together, so a reader never sees the component's columns at two
    /// capacities.
    /// </summary>
    internal override void Grow(int capacity)
    {
        var arrays = new Array[_allocators.Length];
        var starts = new int[_allocators.Length];
        var bases = new nint[_allocators.Length];
        for (var column = 0; column < arrays.Length; column++)
        {
            arrays[column] = _allocators[column].Allocate(capacity, ColumnPlacement.GetTarget(column, arrays.Length), out starts[column], out bases[column]);
            Array.Copy(_columns.GetArray(column), _columns.GetStart(column), arrays[column], starts[column], _columns.Capacity);
        }

        _columns.Publish(new ColumnArrays(arrays, starts, bases, capacity));
    }

    internal override void Reset(int slot) => _columns.Reset(slot);

    /// <summary>Releases the columns when the world is disposed, and detaches the archetype from the component's tables.</summary>
    internal override void Clear()
    {
        _columns.Release();
        ComponentColumns<TWorld, TArchetype, TComponent>.Columns = ColumnSet.Empty;
        ArchetypeTable<TWorld, TComponent, ColumnSet>.Publish(_archetypeId, null);
        ArchetypeTable<TComponent, ColumnSet>.Publish(_worldId, _archetypeId, null);
    }
}
