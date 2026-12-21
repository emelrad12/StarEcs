using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// A columnar component's columns: one array per field, grown, reset and released with the archetype, held by one <see cref="ColumnSet"/> (columnar
/// components spec C2, R1, R2, R13), each starting at its placement target (revision 2, R9–R12, R15).
/// </summary>
[TestClass]
public class ColumnarStorageTest
{
    [TestMethod]
    public void Spawn_FirstEntity_AllocatesEveryColumnAtTheMinimumCapacityInNameOrder()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<FirstWorld>();
        global::StarEcs.Ecs.Spawn<FirstWorld, ColumnarShip>().Commit();

        var columns = ComponentColumns<FirstWorld, ColumnarShip, ColumnarBody>.Columns;

        CollectionAssert.AreEqual(new[] { typeof(byte[]), typeof(float[]), typeof(string[]), typeof(ColumnarPair[]), typeof(double[]), typeof(double[]) },
            Enumerable.Range(0, columns.Count).Select(column => columns.GetArray(column).GetType()).ToArray());
        Assert.AreEqual(StorageArrays.MinimumCapacity, columns.Capacity);
        Columns.AssertEachFits(columns);
    }

    [TestMethod]
    public void Spawn_PastTheCapacity_GrowsEveryColumnKeepingValuesAndTheSameColumnSet()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<GrowthWorld>();
        var first = global::StarEcs.Ecs.Spawn<GrowthWorld, ColumnarShip>().Commit();
        first.Set(new ColumnarBody { X = 1.5, Name = "first", Pair = new ColumnarPair { A = 3 } });
        var columns = ComponentColumns<GrowthWorld, ColumnarShip, ColumnarBody>.Columns;

        for (var index = 1; index <= StorageArrays.MinimumCapacity; index++)
        {
            global::StarEcs.Ecs.Spawn<GrowthWorld, ColumnarShip>().Commit();
        }

        Assert.AreSame(columns, ComponentColumns<GrowthWorld, ColumnarShip, ColumnarBody>.Columns);
        Assert.AreEqual(2 * StorageArrays.MinimumCapacity, columns.Capacity);
        Columns.AssertEachFits(columns);
        var value = first.Read<ColumnarBody>();
        Assert.AreEqual(1.5, value.X);
        Assert.AreEqual("first", value.Name);
        Assert.AreEqual(3, value.Pair.A);
    }

    [TestMethod]
    public void Destroy_Entity_ResetsItsElementInEveryColumn()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ResetWorld>();
        var ship = global::StarEcs.Ecs.Spawn<ResetWorld, ColumnarShip>().Commit();
        ship.Set(new ColumnarBody { X = 1, Y = 2, Mass = 3, Name = "gone", Flags = 4, Pair = new ColumnarPair { A = 5, B = 6 } });

        global::StarEcs.Ecs.Destroy(ship);
        var reused = global::StarEcs.Ecs.Spawn<ResetWorld, ColumnarShip>().Commit();

        Assert.AreEqual(ship.Slot, reused.Slot);
        Assert.AreEqual(default, reused.Read<ColumnarBody>());
    }

    [TestMethod]
    public void Dispose_World_ReleasesTheColumnsAndDetachesTheArchetype()
    {
        var world = global::StarEcs.Ecs.CreateWorld<DisposeWorld>();
        global::StarEcs.Ecs.Spawn<DisposeWorld, ColumnarShip>().Commit();
        var archetypeId = ArchetypeId<ColumnarShip>.Get();
        var columns = ComponentColumns<DisposeWorld, ColumnarShip, ColumnarBody>.Columns;

        world.Dispose();

        Assert.AreEqual(0, columns.Capacity);
        Assert.IsTrue(Enumerable.Range(0, columns.Count).All(column => columns.GetArray(column).Length == 0));
        Assert.AreSame(ColumnSet.Empty, ComponentColumns<DisposeWorld, ColumnarShip, ColumnarBody>.Columns);
        Assert.IsNull(ArchetypeTable<DisposeWorld, ColumnarBody, ColumnSet>.Find(archetypeId));
    }

    [TestMethod]
    public void Spawn_FirstEntity_StartsEachPlacedColumnAtItsTarget()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PlacedWorld>();
        global::StarEcs.Ecs.Spawn<PlacedWorld, ColumnarShip>().Commit();
        global::StarEcs.Ecs.Spawn<PlacedWorld, PlacedShip>().Commit();

        // Name is managed and Triple is 12 bytes, so neither is placed exactly.
        Columns.AssertAtTargets(ComponentColumns<PlacedWorld, ColumnarShip, ColumnarBody>.Columns, [0, 640, null, 2048, 2688, 3392]);
        Columns.AssertAtTargets(ComponentColumns<PlacedWorld, PlacedShip, PlacedSingle>.Columns, [0]);
        Columns.AssertAtTargets(ComponentColumns<PlacedWorld, PlacedShip, PlacedNine>.Columns, [0, 448, 896, 1344, 1792, 2240, 2688, 3136, 3584]);
        Columns.AssertAtTargets(ComponentColumns<PlacedWorld, PlacedShip, PlacedOdd>.Columns, [null, 2048]);
    }

    [TestMethod]
    public void Spawn_PastTheCapacity_KeepsEachPlacedColumnAtItsTarget()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PlacedGrowthWorld>();
        for (var index = 0; index <= StorageArrays.MinimumCapacity; index++)
        {
            global::StarEcs.Ecs.Spawn<PlacedGrowthWorld, PlacedShip>().Commit();
        }

        var nine = ComponentColumns<PlacedGrowthWorld, PlacedShip, PlacedNine>.Columns;
        Assert.AreEqual(2 * StorageArrays.MinimumCapacity, nine.Capacity);
        Columns.AssertAtTargets(nine, [0, 448, 896, 1344, 1792, 2240, 2688, 3136, 3584]);
        Columns.AssertAtTargets(ComponentColumns<PlacedGrowthWorld, PlacedShip, PlacedSingle>.Columns, [0]);
        Columns.AssertAtTargets(ComponentColumns<PlacedGrowthWorld, PlacedShip, PlacedOdd>.Columns, [null, 2048]);
    }

    [TestMethod]
    public void Spawn_FirstEntity_GivesEachPlacedColumnOnePageOfSlack()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<SlackWorld>();
        global::StarEcs.Ecs.Spawn<SlackWorld, ColumnarShip>().Commit();

        var columns = ComponentColumns<SlackWorld, ColumnarShip, ColumnarBody>.Columns;

        // Flags, Mass, Name, Pair, X, Y: 4096 bytes of slack in elements of 1, 4, 8, 8 and 8 bytes; Name is managed and has none.
        var capacity = StorageArrays.MinimumCapacity;
        CollectionAssert.AreEqual(new[] { capacity + 4096, capacity + 1024, capacity, capacity + 512, capacity + 512, capacity + 512 },
            Enumerable.Range(0, columns.Count).Select(column => columns.GetArray(column).Length).ToArray());
    }

    [TestMethod]
    public void Spawn_ManagedColumn_StartsAtElementZeroWithoutSlack()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ManagedWorld>();
        global::StarEcs.Ecs.Spawn<ManagedWorld, ColumnarShip>().Commit();

        var columns = ComponentColumns<ManagedWorld, ColumnarShip, ColumnarBody>.Columns;

        Assert.AreEqual(0, columns.GetStart(2));
        Assert.HasCount(columns.Capacity, (string?[])columns.GetArray(2));
    }

    [TestMethod]
    public void Spawn_TwelveByteColumn_StartsLessThanOneElementAfterItsTarget()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<OddWorld>();
        global::StarEcs.Ecs.Spawn<OddWorld, PlacedShip>().Commit();

        var odd = ComponentColumns<OddWorld, PlacedShip, PlacedOdd>.Columns;

        // Triple is column 0 of 2, so its target is 0.
        Assert.IsLessThan(12L, Columns.PageOffset(odd, 0));
    }

    [TestMethod]
    public void Set_EverySlot_LeavesTheSlackDefault()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<SlackSetWorld>();
        for (var index = 0; index < StorageArrays.MinimumCapacity; index++)
        {
            global::StarEcs.Ecs.Spawn<SlackSetWorld, ColumnarShip>().Commit().Set(new ColumnarBody
            {
                X = 1, Y = 2, Mass = 3, Name = "set", Flags = 4, Pair = new ColumnarPair { A = 5, B = 6 },
            });
        }

        var columns = ComponentColumns<SlackSetWorld, ColumnarShip, ColumnarBody>.Columns;

        Columns.AssertSlackDefault(ComponentColumns<SlackSetWorld, ColumnarShip, ColumnarBody>.Columns);
    }

    [TestMethod]
    public void VectorizedQuery_EverySlot_LeavesTheSlackDefault()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<SlackVectorWorld>();
        for (var index = 0; index < StorageArrays.MinimumCapacity; index++)
        {
            ColumnarBody.Of(global::StarEcs.Ecs.Spawn<SlackVectorWorld, ColumnarShip>().Commit()).Y = index + 1;
        }

        ColumnarQueries.AdvanceQuery<SlackVectorWorld>().Complete();

        Columns.AssertSlackDefault(ComponentColumns<SlackVectorWorld, ColumnarShip, ColumnarBody>.Columns);
    }

    private readonly struct FirstWorld : IWorld;

    private readonly struct GrowthWorld : IWorld;

    private readonly struct ResetWorld : IWorld;

    private readonly struct DisposeWorld : IWorld;

    private readonly struct PlacedWorld : IWorld;

    private readonly struct PlacedGrowthWorld : IWorld;

    private readonly struct SlackWorld : IWorld;

    private readonly struct ManagedWorld : IWorld;

    private readonly struct OddWorld : IWorld;

    private readonly struct SlackSetWorld : IWorld;

    private readonly struct SlackVectorWorld : IWorld;
}

file static class Columns
{
    /// <summary>Every element outside each column's live capacity stays <c>default</c>.</summary>
    public static void AssertSlackDefault(ColumnSet columns)
    {
        for (var column = 0; column < columns.Count; column++)
        {
            var array = columns.GetArray(column);
            var type = array.GetType().GetElementType()!;
            var empty = type.IsValueType ? Activator.CreateInstance(type) : null;
            var start = columns.GetStart(column);
            for (var element = 0; element < array.Length; element++)
            {
                if (element < start || element >= start + columns.Capacity)
                {
                    Assert.AreEqual(empty, array.GetValue(element), $"column {column}, element {element}");
                }
            }
        }
    }
    /// <summary>Every column holds the capacity from its start (R14).</summary>
    public static void AssertEachFits(ColumnSet columns)
    {
        for (var column = 0; column < columns.Count; column++)
        {
            Assert.IsLessThanOrEqualTo(columns.GetArray(column).Length, columns.GetStart(column) + columns.Capacity, $"column {column}");
        }
    }

    /// <summary>Every column with a target starts at an address whose offset in its 4 KiB page is that target (R9, R10); a null target is not checked.</summary>
    public static void AssertAtTargets(ColumnSet columns, int?[] targets)
    {
        Assert.AreEqual(targets.Length, columns.Count);
        for (var column = 0; column < targets.Length; column++)
        {
            if (targets[column] is { } target)
            {
                Assert.AreEqual(target, PageOffset(columns, column), $"column {column}");
            }
        }
    }

    /// <summary>The offset in its 4 KiB page of the column's first element, which is pinned, so its address stays.</summary>
    public static long PageOffset(ColumnSet columns, int column) => (long)Marshal.UnsafeAddrOfPinnedArrayElement(columns.GetArray(column), columns.GetStart(column)) & 4095;
}
