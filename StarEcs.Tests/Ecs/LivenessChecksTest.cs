using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// The runtime check behind the liveness that the analyzer proves. This project turns it on, so a handle to a destroyed entity throws from every access. The
/// slot of the destroyed entity is taken by another one, which an unchecked access would reach instead.
/// </summary>
public sealed class LivenessChecksTest
{
    [TestClass]
    public sealed class IsEnabled
    {
        [TestMethod]
        public void IsEnabled_ProjectThatTurnsTheSwitchOn_IsTrue() => Assert.IsTrue(LivenessChecks.IsEnabled);
    }

    [TestClass]
    public sealed class Access
    {
        [TestMethod]
        public void Access_DestroyedEntityWhoseSlotIsTaken_ThrowsForEachMemberOfEachHandle()
        {
            using var world = OffPathWorld.Create<TakenSlotWorld>();
            var (dead, taken) = Watched.DestroyAndReuse<TakenSlotWorld>();

            Assert.AreEqual(dead.Slot, taken.Slot);
            foreach (var access in Watched.EveryAccess<TakenSlotWorld>()) Assert.ThrowsExactly<InvalidEntityException>(() => access.Run(dead), access.Name);
            Assert.AreEqual(7, taken.Get<WatchedNumber>().Value);
            Assert.IsFalse(taken.HasTag<WatchedMark>());
        }

        [TestMethod]
        public void Access_DestroyedEntityWhoseSlotIsFree_ThrowsForEachMemberOfEachHandle()
        {
            using var world = OffPathWorld.Create<FreeSlotWorld>();
            var dead = global::StarEcs.Ecs.Spawn<FreeSlotWorld, WatchedThing>().Commit();
            global::StarEcs.Ecs.Destroy(dead);

            foreach (var access in Watched.EveryAccess<FreeSlotWorld>()) Assert.ThrowsExactly<InvalidEntityException>(() => access.Run(dead), access.Name);
        }

        [TestMethod]
        public void Access_LivingEntity_Works()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LivingWorld>();
            var living = global::StarEcs.Ecs.Spawn<LivingWorld, WatchedThing>().Commit();

            foreach (var access in Watched.EveryAccess<LivingWorld>()) access.Run(living);

            Assert.IsTrue(living.IsAlive);
        }

        [TestMethod]
        public void Access_NoneTypedHandle_Throws()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NoneWorld>();
            global::StarEcs.Ecs.Spawn<NoneWorld, WatchedThing>().Commit();

            Assert.ThrowsExactly<InvalidOperationException>(static () => default(Entity<NoneWorld, WatchedThing>).Get<WatchedNumber>().Value);
            Assert.ThrowsExactly<InvalidOperationException>(static () => WatchedColumns.Of(default(Entity<NoneWorld, WatchedThing>)).X);
        }
    }

    [TestClass]
    public sealed class Reservations
    {
        [TestMethod]
        public void Access_HandleOfAnOpenReservation_ReachesTheReservedSlot()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ReservedWorld>();
            var reservation = global::StarEcs.Ecs.Spawn<ReservedWorld, WatchedThing>();
            var future = reservation.Entity;

            foreach (var access in Watched.EveryAccess<ReservedWorld>()) access.Run(future);
            future.Get<WatchedNumber>().Value = 5;

            Assert.AreEqual(5, reservation.Commit().Get<WatchedNumber>().Value);
        }

        [TestMethod]
        public void Access_CommittedReservationWhoseEntityWasDestroyed_Throws()
        {
            using var world = OffPathWorld.Create<CommittedWorld>();
            var reservation = global::StarEcs.Ecs.Spawn<CommittedWorld, WatchedThing>();
            var entity = reservation.Commit();
            global::StarEcs.Ecs.Destroy(entity);

            foreach (var access in Watched.EveryAccess<CommittedWorld>()) Assert.ThrowsExactly<InvalidEntityException>(() => access.Run(entity), access.Name);
        }

        [TestMethod]
        public void Replay_BufferedSpawnWithValuesAndAValidator_ReachesTheSlotBeforeItIsAlive()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ReplayWorld>();
            var spawn = global::StarEcs.Ecs.SpawnBuffered<ReplayWorld, WatchedThing>();
            spawn.Set(new WatchedNumber { Value = 3 });
            spawn.Set(new WatchedColumns { X = 4 });
            spawn.SetTag<WatchedMark>();
            spawn.Commit(out var pending);

            global::StarEcs.Ecs.Replay<ReplayWorld>();

            var entity = pending.Resolve();
            Assert.AreEqual(3, entity.Get<WatchedNumber>().Value);
            Assert.AreEqual(4, WatchedColumns.Of(entity).X);
            Assert.IsTrue(entity.HasTag<WatchedMark>());
        }

        [TestMethod]
        public void Access_DestroyedEntityOfABufferedSpawn_Throws()
        {
            using var world = OffPathWorld.Create<ReplayedDestroyWorld>();
            var spawn = global::StarEcs.Ecs.SpawnBuffered<ReplayedDestroyWorld, WatchedThing>();
            spawn.Commit(out var pending);
            global::StarEcs.Ecs.Replay<ReplayedDestroyWorld>();
            var entity = pending.Resolve();
            global::StarEcs.Ecs.Destroy(entity);

            foreach (var access in Watched.EveryAccess<ReplayedDestroyWorld>()) Assert.ThrowsExactly<InvalidEntityException>(() => access.Run(entity), access.Name);
        }
    }

    private readonly struct TakenSlotWorld : IWorld;

    private readonly struct FreeSlotWorld : IWorld;

    private readonly struct LivingWorld : IWorld;

    private readonly struct NoneWorld : IWorld;

    private readonly struct ReservedWorld : IWorld;

    private readonly struct CommittedWorld : IWorld;

    private readonly struct ReplayWorld : IWorld;

    private readonly struct ReplayedDestroyWorld : IWorld;
}

/// <summary>Reads itself back while it is validated, so a replay reaches the slot through the view that validators get.</summary>
[Component]
public struct WatchedNumber : IComponentValidator<WatchedNumber>
{
    public int Value;

    public static void Validate<TWorld>(in WatchedNumber component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (entity.Read<WatchedNumber>().Value != component.Value) context.Fail("The entity's own view has to show the value.");
        _ = entity.HasTag<WatchedMark>();
    }
}

[Component(Layout = ComponentLayout.Columns)]
public partial struct WatchedColumns
{
    public float X;
}

[Tag]
public struct WatchedMark;

[WithComponent(typeof(WatchedNumber), typeof(WatchedColumns)), WithTag(typeof(WatchedMark))]
public struct WatchedThing : IArchetype;

file static class Watched
{
    internal static (Entity<TWorld, WatchedThing> Dead, Entity<TWorld, WatchedThing> Taken) DestroyAndReuse<TWorld>() where TWorld : struct, IWorld
    {
        var dead = global::StarEcs.Ecs.Spawn<TWorld, WatchedThing>().Commit();
        global::StarEcs.Ecs.Destroy(dead);
        var reservation = global::StarEcs.Ecs.Spawn<TWorld, WatchedThing>();
        reservation.Get<WatchedNumber>().Value = 7;
        return (dead, reservation.Commit());
    }

    /// <summary>Every member that reaches an entity's components and tags, through the typed, the world and the plain handle.</summary>
    internal static IEnumerable<(string Name, Action<Entity<TWorld, WatchedThing>> Run)> EveryAccess<TWorld>() where TWorld : struct, IWorld =>
    [
        ("typed Get", static entity => _ = entity.Get<WatchedNumber>().Value),
        ("typed Set", static entity => entity.Set(new WatchedNumber { Value = 1 })),
        ("typed Set of columns", static entity => entity.Set(new WatchedColumns { X = 1 })),
        ("typed Read", static entity => _ = entity.Read<WatchedNumber>()),
        ("typed Read of columns", static entity => _ = entity.Read<WatchedColumns>()),
        ("typed columns", static entity => _ = WatchedColumns.Of(entity).X),
        .. EveryTagAccess<TWorld, Entity<TWorld, WatchedThing>>("typed", static entity => entity),
        .. EverySharedAccess<TWorld, Entity<TWorld, WatchedThing>>("typed through IEntity", static entity => entity),
        .. EveryTagAccess<TWorld, Entity<TWorld>>("world", static entity => entity),
        .. EverySharedAccess<TWorld, Entity<TWorld>>("world", static entity => entity),
        ("world columns", static entity => _ = WatchedColumns.Of((Entity<TWorld>)entity).X),
        .. EveryTagAccess<TWorld, Entity>("plain", static entity => entity),
        .. EverySharedAccess<TWorld, Entity>("plain", static entity => entity),
        ("plain columns", static entity => _ = WatchedColumns.Of((Entity)entity).X),
    ];

    private static IEnumerable<(string Name, Action<Entity<TWorld, WatchedThing>> Run)> EverySharedAccess<TWorld, TEntity>(string handle, Func<Entity<TWorld, WatchedThing>, TEntity> widen)
        where TWorld : struct, IWorld where TEntity : struct, IEntity =>
    [
        (handle + " Get", entity => _ = widen(entity).Get<WatchedNumber>().Value),
        (handle + " Set", entity => widen(entity).Set(new WatchedNumber { Value = 1 })),
        (handle + " Set of columns", entity => widen(entity).Set(new WatchedColumns { X = 1 })),
        (handle + " Read", entity => _ = widen(entity).Read<WatchedNumber>()),
        (handle + " Read of columns", entity => _ = widen(entity).Read<WatchedColumns>()),
    ];

    private static IEnumerable<(string Name, Action<Entity<TWorld, WatchedThing>> Run)> EveryTagAccess<TWorld, TEntity>(string handle, Func<Entity<TWorld, WatchedThing>, TEntity> widen)
        where TWorld : struct, IWorld where TEntity : struct, IEntity =>
    [
        (handle + " HasTag", entity => _ = widen(entity).HasTag<WatchedMark>()),
        (handle + " SetTag", entity => widen(entity).SetTag<WatchedMark>()),
        (handle + " ClearTag", entity => widen(entity).ClearTag<WatchedMark>()),
    ];
}
