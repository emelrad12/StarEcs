using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>A columnar component's destructor gets its own view of the destroyed entity's slot, and runs as a component destructor does (columnar components spec C8).</summary>
[TestClass]
public class ColumnarDestructorTest
{
    [TestMethod]
    public void Destroy_EntityWithAColumnarDestructor_PassesItsOwnSlotWhileItIsAlive()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<SlotWorld>();
        var calls = new List<(int Value, Entity<SlotWorld> Entity, bool Alive, int ReadThroughOf)>();
        ColumnarDestroyAction<SlotWorld> record = (value, entity, _) => calls.Add((value, entity, entity.IsAlive, ColumnarDestructor.Of(entity).Value));
        Spawn(record, 1);
        var target = Spawn(record, 2);

        global::StarEcs.Ecs.Destroy(target);

        Assert.HasCount(1, calls);
        Assert.AreEqual((2, (Entity<SlotWorld>)target, true, 2), calls[0]);
        Assert.IsFalse(target.IsAlive);
    }

    [TestMethod]
    public void Destroy_ColumnarDestructorQueuingAnotherEntity_DestroysBothInTheSameCall()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<QueueWorld>();
        var destroyed = new List<int>();
        var other = Spawn<QueueWorld>((value, _, _) => destroyed.Add(value), 7);
        var first = Spawn<QueueWorld>((value, _, context) =>
        {
            destroyed.Add(value);
            context.Destroy(other);
        }, 3);

        global::StarEcs.Ecs.Destroy(first);

        CollectionAssert.AreEqual(new[] { 3, 7 }, destroyed);
        Assert.IsFalse(other.IsAlive);
    }

    [TestMethod]
    public void Replay_BufferedDestroyOfAnEntityWithAColumnarDestructor_RunsItOnReplay()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ReplayWorld>();
        var destroyed = new List<int>();
        var entity = Spawn<ReplayWorld>((value, _, _) => destroyed.Add(value), 6);

        global::StarEcs.Ecs.DestroyBuffered(entity);
        var ranBeforeReplay = destroyed.Count;
        global::StarEcs.Ecs.Replay<ReplayWorld>();

        Assert.AreEqual(0, ranBeforeReplay);
        CollectionAssert.AreEqual(new[] { 6 }, destroyed);
        Assert.IsFalse(entity.IsAlive);
    }

    [TestMethod]
    public void Destroy_ColumnarDestructorWritingThroughOf_WritesTheLiveEntitysColumns()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<WriteWorld>();
        var seenAfterWrite = 0;
        var entity = Spawn<WriteWorld>((_, destroyed, _) =>
        {
            ColumnarDestructor.Of(destroyed).Value = 42;
            seenAfterWrite = ColumnarDestructor.Of(destroyed).Value;
        }, 1);

        global::StarEcs.Ecs.Destroy(entity);

        Assert.AreEqual(42, seenAfterWrite);
    }

    [TestMethod]
    public void Dispose_WorldWithColumnarDestructors_RunsEachOnce()
    {
        var world = global::StarEcs.Ecs.CreateWorld<DisposeWorld>();
        var destroyed = new List<int>();
        Spawn<DisposeWorld>((value, _, _) => destroyed.Add(value), 4);
        Spawn<DisposeWorld>((value, _, _) => destroyed.Add(value), 5);

        world.Dispose();

        CollectionAssert.AreEquivalent(new[] { 4, 5 }, destroyed);
    }

    private static Entity<TWorld, ColumnarDestructibleArchetype> Spawn<TWorld>(ColumnarDestroyAction<TWorld> behavior, int value) where TWorld : struct, IWorld
    {
        var entity = global::StarEcs.Ecs.Spawn<TWorld, ColumnarDestructibleArchetype>().Commit();
        entity.Set(new ColumnarDestructor { Behavior = behavior, Value = value });
        return entity;
    }

    private readonly struct SlotWorld : IWorld;

    private readonly struct QueueWorld : IWorld;

    private readonly struct DisposeWorld : IWorld;

    private readonly struct ReplayWorld : IWorld;

    private readonly struct WriteWorld : IWorld;
}
