using System.Collections.Concurrent;
using System.Runtime.Intrinsics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Queries pass a columnar component as its views: <c>Ref</c> and <c>ReadOnlyRef</c> per entity, <c>Columns</c> and <c>ReadOnlyColumns</c> per vector piece.
/// Every ship's <c>ColumnarPlain.Value</c> and <c>Pair.A</c> are its index, and its slot too, as no slot is reused, so the values a query writes or reads
/// show which entities it reached.
/// </summary>
[TestClass]
public class ColumnarQueryTest
{
    private const int ShipCount = 600;

    [TestMethod]
    public void Query_RefView_ReachesEachLiveEntitysOwnSlotAndSkipsDestroyedOnes()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<RefWorld>();
        var ships = SpawnShips<RefWorld>(out var destroyed);

        ColumnarQueries.CopyPlainQuery<RefWorld>(0.5).Complete();

        for (var index = 0; index < ships.Length; index++)
        {
            Assert.AreEqual(destroyed.Contains(index) ? 0 : index + 0.5, ViewSlot(ships[index]).X, $"ship {index}");
            Assert.AreEqual(destroyed.Contains(index) ? null : "seen", ViewSlot(ships[index]).Name, $"ship {index}");
        }
    }

    [TestMethod]
    public void Query_ArgumentFreeReadOnlyRefView_ReadsEveryLiveEntity()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ReadWorld>();
        var ships = SpawnShips<ReadWorld>(out var destroyed);
        foreach (var ship in ships.Where((_, index) => !destroyed.Contains(index)))
        {
            ColumnarBody.Of(ship).Mass = ColumnarBody.Of(ship).Pair.A;
        }

        var masses = new ConcurrentBag<float>();
        ColumnarQueries.CollectMassesQuery<ReadWorld>(masses).Complete();

        Assert.AreSequenceEqual(Enumerable.Range(0, ShipCount).Where(index => !destroyed.Contains(index)).Select(static index => (float)index).ToArray(), masses.ToArray(), SequenceOrder.InAnyOrder);
    }

    [TestMethod]
    public void Query_ColumnsView_StoresOnlyTheMatchedLanesOfEachPiece()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<VectorWorld>();
        var ships = SpawnShips<VectorWorld>(out var destroyed);
        foreach (var ship in ships.Where((_, index) => !destroyed.Contains(index)))
        {
            ColumnarBody.Of(ship).Y = ColumnarBody.Of(ship).Pair.A;
        }

        ColumnarQueries.AdvanceQuery<VectorWorld>().Complete();

        var columns = ComponentColumns<VectorWorld, ColumnarShip, ColumnarBody>.Columns;
        var flags = ((byte[])columns.GetArray(0)).AsSpan(columns.GetStart(0), columns.Capacity);
        var xs = ((double[])columns.GetArray(4)).AsSpan(columns.GetStart(4), columns.Capacity);
        for (var slot = 0; slot < columns.Capacity; slot++)
        {
            var live = slot < ShipCount && !destroyed.Contains(slot);
            Assert.AreEqual(live ? slot * 2.0 : 0, xs[slot], $"slot {slot}");
            Assert.AreEqual(live ? (byte)1 : (byte)0, flags[slot], $"slot {slot}");
        }
    }

    [TestMethod]
    public void Query_RefViewWithATagFilter_WritesOnlyTheTaggedEntities()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<TagWorld>();
        var ships = SpawnShips<TagWorld>(out var destroyed);
        var docked = Dock(ships, destroyed);

        ColumnarQueries.FlagDockedQuery<TagWorld>().Complete();

        for (var index = 0; index < ships.Length; index++)
        {
            Assert.AreEqual(docked.Contains(index) ? (byte)5 : (byte)0, ViewSlot(ships[index]).Flags, $"ship {index}");
        }
    }

    [TestMethod]
    public void Query_ArgumentFreeReadOnlyColumnsWithATagFilter_LinesEachSelectedLaneUpWithItsEntity()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<VectorTagWorld>();
        var ships = SpawnShips<VectorTagWorld>(out var destroyed);
        var docked = Dock(ships, destroyed);

        var seen = new ConcurrentBag<(int Pair, int Slot)>();
        ColumnarQueries.CollectUndockedQuery<VectorTagWorld>(seen).Complete();

        Assert.AreSequenceEqual(Enumerable.Range(0, ShipCount).Where(index => !destroyed.Contains(index) && !docked.Contains(index)).ToArray(), seen.Select(static entry => entry.Pair).ToArray(),
            SequenceOrder.InAnyOrder);
        Assert.IsTrue(seen.All(static entry => entry.Pair == entry.Slot));
    }

    /// <summary>Docks every fifth live ship.</summary>
    private static HashSet<int> Dock<TWorld>(Entity<TWorld, ColumnarShip>[] ships, HashSet<int> destroyed) where TWorld : struct, IWorld
    {
        HashSet<int> docked = [.. Enumerable.Range(0, ShipCount).Where(index => index % 5 == 1 && !destroyed.Contains(index))];
        foreach (var index in docked)
        {
            ships[index].SetTag<ColumnarDocked>();
        }

        return docked;
    }

    /// <summary>The columns at the ship's slot, also after it was destroyed, to show what a query left in a vacant slot.</summary>
    private static ColumnarBody.Ref ViewSlot<TWorld>(Entity<TWorld, ColumnarShip> ship) where TWorld : struct, IWorld =>
        View<ColumnarBody.Ref>(new ColumnSlot(ComponentColumns<TWorld, ColumnarShip, ColumnarBody>.Columns, ship.Slot, 1));

    private static TView View<TView>(ColumnSlot slot) where TView : IColumnarView<TView>, allows ref struct => TView.Create(slot);

    /// <summary>Spawns the ships with <c>Pair.A</c> set to each one's index, then destroys every seventh, whose slots stay reset and are not reused.</summary>
    private static Entity<TWorld, ColumnarShip>[] SpawnShips<TWorld>(out HashSet<int> destroyed) where TWorld : struct, IWorld
    {
        var ships = new Entity<TWorld, ColumnarShip>[ShipCount];
        for (var index = 0; index < ships.Length; index++)
        {
            ships[index] = global::StarEcs.Ecs.Spawn<TWorld, ColumnarShip>().Commit();
            ColumnarBody.Of(ships[index]).Pair.A = index;
            ships[index].Get<ColumnarPlain>().Value = index;
        }

        destroyed = [.. Enumerable.Range(0, ShipCount).Where(static index => index % 7 == 3)];
        foreach (var index in destroyed)
        {
            global::StarEcs.Ecs.Destroy(ships[index]);
        }

        return ships;
    }

    private readonly struct RefWorld : IWorld;

    private readonly struct ReadWorld : IWorld;

    private readonly struct VectorWorld : IWorld;

    private readonly struct TagWorld : IWorld;

    private readonly struct VectorTagWorld : IWorld;
}

/// <summary>The queries <see cref="ColumnarQueryTest"/> runs.</summary>
internal static partial class ColumnarQueries
{
    [Query(typeof(ColumnarShip))]
    private static void CopyPlain<TWorld>(Entity<TWorld, ColumnarShip> ship, ColumnarBody.Ref body, in ColumnarPlain plain, double offset) where TWorld : struct, IWorld
    {
        body.X = plain.Value + offset;
        body.Name = ColumnarBody.Of(ship).Pair.A == plain.Value ? "seen" : "wrong slot";
    }

    [Query]
    private static void CollectMasses<TWorld>(ColumnarBody.ReadOnlyRef body, ConcurrentBag<float> masses) where TWorld : struct, IWorld => masses.Add(body.Mass);

    [Query(typeof(ColumnarShip)), IfTag(typeof(ColumnarDocked))]
    private static void FlagDocked<TWorld>(ColumnarBody.Ref body) where TWorld : struct, IWorld => body.Flags = 5;

    /// <summary>Records each selected lane's <c>Pair.A</c>, its ship's index, with the lane's slot.</summary>
    [VectorizedQuery(VectorSize = 8), IfNotTag(typeof(ColumnarDocked))]
    private static void CollectUndocked<TWorld>(QueryBatch<TWorld> batch, ColumnarBody.ReadOnlyColumns bodies, ConcurrentBag<(int Pair, int Slot)> seen) where TWorld : struct, IWorld
    {
        for (var index = 0; index < batch.Length; index++)
        {
            if (batch.IsSelected(index))
            {
                seen.Add((bodies.Pair.Span[index].A, batch.GetEntity(index).Slot));
            }
        }
    }

    /// <summary>Doubles Y into X four doubles at a time, and sets Flags thirty-two bytes at a time, with masked stores over pieces of 32.</summary>
    [VectorizedQuery(typeof(ColumnarShip), VectorSize = 32)]
    private static void Advance<TWorld>(QueryBatch batch, ColumnarBody.Columns bodies) where TWorld : struct, IWorld
    {
        for (var index = 0; index < batch.Length; index += Vector256<double>.Count)
        {
            bodies.X.Store(index, bodies.Y.Load(index) * 2);
        }

        bodies.Flags.Store(0, Vector256.Create((byte)1));
    }
}
