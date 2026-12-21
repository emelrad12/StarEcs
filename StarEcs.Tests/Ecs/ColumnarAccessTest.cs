using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>Bare and whole-value access to a columnar component through each handle (columnar components spec C3, C6, C7).</summary>
[TestClass]
public class ColumnarAccessTest
{
    [TestClass]
    public class Of
    {
        [TestMethod]
        public void Of_EachHandle_ReachesTheSameSlotsColumns()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SlotWorld>();
            var ship = global::StarEcs.Ecs.Spawn<SlotWorld, ColumnarShip>().Commit();

            ColumnarBody.Of(ship).X = 2.5;
            ColumnarBody.Of((Entity<SlotWorld>)ship).Name = "seen";
            ColumnarBody.Of((Entity)ship).Pair.B = 7;

            var body = ColumnarBody.Of(ship);
            Assert.AreEqual(2.5, body.X);
            Assert.AreEqual("seen", body.Name);
            Assert.AreEqual(7, body.Pair.B);
        }

        [TestMethod]
        public void Of_TwoEntities_ReachesEachOnesOwnSlot()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TwoWorld>();
            var first = global::StarEcs.Ecs.Spawn<TwoWorld, ColumnarShip>().Commit();
            var second = global::StarEcs.Ecs.Spawn<TwoWorld, ColumnarShip>().Commit();

            ColumnarBody.Of(first).Mass = 1;
            ColumnarBody.Of(second).Mass = 2;

            Assert.AreEqual(1f, ColumnarBody.Of(first).Mass);
            Assert.AreEqual(2f, ColumnarBody.Of(second).Mass);
        }

        [TestMethod]
        public void Of_ArchetypeLackingTheComponent_ThrowsNamingItThroughTheRuntimeCheckedHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var rock = global::StarEcs.Ecs.Spawn<LacksWorld, ColumnarRock>().Commit();

            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => ColumnarBody.Of((Entity<LacksWorld>)rock)).Message, nameof(ColumnarBody));
            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => ColumnarBody.Of((Entity)rock)).Message, nameof(ColumnarBody));
        }

        [TestMethod]
        public void Of_DefaultHandle_ThrowsThroughTheRuntimeCheckedHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.ThrowsExactly<InvalidOperationException>(() => ColumnarBody.Of(default(Entity<DefaultWorld>)));
            Assert.ThrowsExactly<InvalidOperationException>(() => ColumnarBody.Of(default(Entity)));
        }

        [TestMethod]
        public void Load_AfterStore_ReturnsTheStoredValueThroughBothViews()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ValueWorld>();
            var ship = global::StarEcs.Ecs.Spawn<ValueWorld, ColumnarShip>().Commit();
            var value = new ColumnarBody { X = 1, Y = 2, Mass = 3, Name = "whole", Flags = 4, Pair = new ColumnarPair { A = 5, B = 6 } };

            ColumnarBody.Of(ship).Store(value);
            ColumnarBody.ReadOnlyRef readOnly = ColumnarBody.Of(ship);

            Assert.AreEqual(value, ColumnarBody.Of(ship).Load());
            Assert.AreEqual(value, readOnly.Load());
            Assert.AreEqual(2.0, readOnly.Y);
        }

        private readonly struct SlotWorld : IWorld;

        private readonly struct TwoWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;

        private readonly struct ValueWorld : IWorld;
    }

    [TestClass]
    public class Handles
    {
        [TestMethod]
        public void Has_ColumnarComponent_AnswersByArchetypeThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<HasWorld>();
            var ship = global::StarEcs.Ecs.Spawn<HasWorld, ColumnarShip>().Commit();
            var rock = global::StarEcs.Ecs.Spawn<HasWorld, ColumnarRock>().Commit();

            Assert.IsTrue(Access.Has<Entity<HasWorld, ColumnarShip>, ColumnarBody>(ship));
            Assert.IsTrue(Access.Has<Entity<HasWorld>, ColumnarBody>(ship));
            Assert.IsTrue(Access.Has<Entity, ColumnarBody>(ship));
            Assert.IsFalse(Access.Has<Entity<HasWorld, ColumnarRock>, ColumnarBody>(rock));
            Assert.IsFalse(Access.Has<Entity<HasWorld>, ColumnarBody>(rock));
            Assert.IsFalse(Access.Has<Entity, ColumnarBody>(rock));
        }

        [TestMethod]
        public void SetThenRead_ColumnarComponent_ScattersAndGathersThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ValueWorld>();
            var ship = global::StarEcs.Ecs.Spawn<ValueWorld, ColumnarShip>().Commit();

            Access.Set<Entity<ValueWorld, ColumnarShip>, ColumnarBody>(ship, new ColumnarBody { X = 1 });
            Assert.AreEqual(1.0, ColumnarBody.Of(ship).X);
            Access.Set<Entity<ValueWorld>, ColumnarBody>(ship, new ColumnarBody { X = 2, Name = "world" });
            Assert.AreEqual(new ColumnarBody { X = 2, Name = "world" }, Access.Read<Entity<ValueWorld, ColumnarShip>, ColumnarBody>(ship));
            Access.Set<Entity, ColumnarBody>(ship, new ColumnarBody { Y = 3 });
            Assert.AreEqual(new ColumnarBody { Y = 3 }, Access.Read<Entity<ValueWorld>, ColumnarBody>(ship));
            Assert.AreEqual(new ColumnarBody { Y = 3 }, Access.Read<Entity, ColumnarBody>(ship));
        }

        [TestMethod]
        public void SetAndRead_ArchetypeLackingTheComponent_ThrowNamingItThroughTheRuntimeCheckedHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var rock = global::StarEcs.Ecs.Spawn<LacksWorld, ColumnarRock>().Commit();
            Entity<LacksWorld> worldHandle = rock;
            Entity plain = rock;

            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => Access.Set<Entity<LacksWorld>, ColumnarBody>(worldHandle, default)).Message, nameof(ColumnarBody));
            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => Access.Read<Entity, ColumnarBody>(plain)).Message, nameof(ColumnarBody));
        }

        [TestMethod]
        public void Get_ColumnarComponentReachedGenerically_ThrowsPointingAtSetReadAndOfThroughEveryHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GetWorld>();
            var ship = global::StarEcs.Ecs.Spawn<GetWorld, ColumnarShip>().Commit();
            Entity<GetWorld> worldHandle = ship;
            Entity plain = ship;

            var fromTyped = Assert.ThrowsExactly<InvalidOperationException>(() => Access.Get<Entity<GetWorld, ColumnarShip>, ColumnarBody>(ship)).Message;
            var fromWorld = Assert.ThrowsExactly<InvalidOperationException>(() => Access.Get<Entity<GetWorld>, ColumnarBody>(worldHandle)).Message;
            var fromPlain = Assert.ThrowsExactly<InvalidOperationException>(() => Access.Get<Entity, ColumnarBody>(plain)).Message;

            StringAssert.Contains(fromTyped, "columnar");
            StringAssert.Contains(fromTyped, "ColumnarBody.Of");
            StringAssert.Contains(fromWorld, "columnar");
            StringAssert.Contains(fromWorld, "ColumnarBody.Of");
            StringAssert.Contains(fromPlain, "columnar");
        }

        private readonly struct HasWorld : IWorld;

        private readonly struct ValueWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct GetWorld : IWorld;
    }
}

/// <summary>Access generic over the handle and the component, so a columnar component is reached as generic code reaches it.</summary>
file static class Access
{
    internal static bool Has<TEntity, TComponent>(in TEntity entity) where TEntity : struct, IEntity where TComponent : struct => entity.Has<TComponent>();

    internal static ref TComponent Get<TEntity, TComponent>(in TEntity entity) where TEntity : struct, IEntity where TComponent : struct => ref entity.Get<TComponent>();

    internal static void Set<TEntity, TComponent>(in TEntity entity, in TComponent value) where TEntity : struct, IEntity where TComponent : struct => entity.Set(in value);

    internal static TComponent Read<TEntity, TComponent>(in TEntity entity) where TEntity : struct, IEntity where TComponent : struct => entity.Read<TComponent>();
}
