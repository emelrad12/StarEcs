using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// The behaviors every handle shares. Each test reaches the typed, the world and the plain form of one entity through the same helper, generic
/// over <see cref="IEntity"/>, so the three forms are shown to answer alike through one constrained call. The typed handle's <c>Get</c> is
/// unchecked by design, so the none and missing-component cases of <c>Get</c> cover the two runtime-checked handles only.
/// </summary>
[TestClass]
public partial class EntityFamilyTest
{
    [TestClass]
    public class IsNone
    {
        [TestMethod]
        public void IsNone_DefaultHandle_ReturnsTrueForEachHandle()
        {
            Assert.IsTrue(Family.IsNone(default(Entity<DefaultWorld, GameShip>)));
            Assert.IsTrue(Family.IsNone(default(Entity<DefaultWorld>)));
            Assert.IsTrue(Family.IsNone(default(Entity)));
        }

        [TestMethod]
        public void IsNone_LiveEntity_ReturnsFalseForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LiveWorld>();
            var ship = global::StarEcs.Ecs.Spawn<LiveWorld, GameShip>().Commit();

            Assert.IsFalse(Family.IsNone(ship));
            Assert.IsFalse(Family.IsNone<Entity<LiveWorld>>(ship));
            Assert.IsFalse(Family.IsNone<Entity>(ship));
        }

        private readonly struct DefaultWorld : IWorld;

        private readonly struct LiveWorld : IWorld;
    }

    [TestClass]
    public class IsAlive
    {
        [TestMethod]
        public void IsAlive_LiveEntity_ReturnsTrueForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LiveWorld>();
            var ship = global::StarEcs.Ecs.Spawn<LiveWorld, GameShip>().Commit();

            Assert.IsTrue(Family.IsAlive(ship));
            Assert.IsTrue(Family.IsAlive<Entity<LiveWorld>>(ship));
            Assert.IsTrue(Family.IsAlive<Entity>(ship));
        }

        [TestMethod]
        public void IsAlive_DestroyedEntity_ReturnsFalseForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DeadWorld>();
            var ship = global::StarEcs.Ecs.Spawn<DeadWorld, GameShip>().Commit();
            Entity<DeadWorld> worldHandle = ship;
            Entity plain = ship;

            global::StarEcs.Ecs.Destroy(ship);

            Assert.IsFalse(Family.IsAlive(ship));
            Assert.IsFalse(Family.IsAlive(worldHandle));
            Assert.IsFalse(Family.IsAlive(plain));
        }

        [TestMethod]
        public void IsAlive_StaleHandleOfAReusedSlot_ReturnsFalseForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<StaleWorld>();
            var ship = global::StarEcs.Ecs.Spawn<StaleWorld, GameShip>().Commit();
            Entity<StaleWorld> worldHandle = ship;
            Entity plain = ship;
            global::StarEcs.Ecs.Destroy(ship);
            var replacement = global::StarEcs.Ecs.Spawn<StaleWorld, GameShip>().Commit();

            Assert.AreEqual(ship.Slot, replacement.Slot);
            Assert.IsTrue(Family.IsAlive(replacement));
            Assert.IsFalse(Family.IsAlive(ship));
            Assert.IsFalse(Family.IsAlive(worldHandle));
            Assert.IsFalse(Family.IsAlive(plain));
        }

        [TestMethod]
        public void IsAlive_DefaultHandle_ReturnsFalseForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.IsFalse(Family.IsAlive(default(Entity<DefaultWorld, GameShip>)));
            Assert.IsFalse(Family.IsAlive(default(Entity<DefaultWorld>)));
            Assert.IsFalse(Family.IsAlive(default(Entity)));
        }

        [TestMethod]
        public void IsAlive_DefaultTypedHandleWhenWorldIsInactive_ReturnsFalseLikeWorldAndPlainHandles()
        {
            Assert.IsFalse(default(Entity).IsAlive);
            Assert.IsFalse(default(Entity<InactiveDefaultWorld>).IsAlive);
            Assert.IsFalse(default(Entity<InactiveDefaultWorld, GameShip>).IsAlive);
        }

        private readonly struct InactiveDefaultWorld : IWorld;

        private readonly struct LiveWorld : IWorld;

        private readonly struct DeadWorld : IWorld;

        private readonly struct StaleWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;
    }

    [TestClass]
    public class Has
    {
        [TestMethod]
        public void Has_ComponentOfTheArchetype_ReturnsTrueForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<MemberWorld>();
            var ship = global::StarEcs.Ecs.Spawn<MemberWorld, GameShip>().Commit();

            Assert.IsTrue(Family.Has<Entity<MemberWorld, GameShip>, GameHealth>(ship));
            Assert.IsTrue(Family.Has<Entity<MemberWorld>, GameHealth>(ship));
            Assert.IsTrue(Family.Has<Entity, GameHealth>(ship));
        }

        [TestMethod]
        public void Has_ComponentTheArchetypeLacks_ReturnsFalseForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>().Commit();

            Assert.IsFalse(Family.Has<Entity<LacksWorld, GameWall>, GameHealth>(wall));
            Assert.IsFalse(Family.Has<Entity<LacksWorld>, GameHealth>(wall));
            Assert.IsFalse(Family.Has<Entity, GameHealth>(wall));
        }

        [TestMethod]
        public void Has_DefaultHandle_ThrowsForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.ThrowsExactly<InvalidOperationException>(() => Family.Has<Entity<DefaultWorld, GameShip>, GameHealth>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => Family.Has<Entity<DefaultWorld>, GameHealth>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => Family.Has<Entity, GameHealth>(default));
        }

        private readonly struct MemberWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;
    }

    [TestClass]
    public class Get
    {
        [TestMethod]
        public void Get_ComponentOfTheArchetype_ReadsTheSameSlotThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SlotWorld>();
            var ship = global::StarEcs.Ecs.Spawn<SlotWorld, GameShip>().Commit();

            Family.Get<Entity<SlotWorld>, ModShield>(ship).Strength = 9;

            Assert.AreEqual(9, Family.Get<Entity<SlotWorld, GameShip>, ModShield>(ship).Strength);
            Assert.AreEqual(9, Family.Get<Entity, ModShield>(ship).Strength);
            Family.Get<Entity, ModShield>(ship).Strength = 11;
            Assert.AreEqual(11, ship.Get<ModShield>().Strength);
        }

        [TestMethod]
        public void Get_ComponentTheArchetypeLacks_ThrowsNamingItThroughTheRuntimeCheckedHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>().Commit();
            Entity<LacksWorld> worldHandle = wall;
            Entity plain = wall;

            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => Family.Get<Entity<LacksWorld>, GameHealth>(worldHandle)).Message, nameof(GameHealth));
            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => Family.Get<Entity, GameHealth>(plain)).Message, nameof(GameHealth));
        }

        [TestMethod]
        public void Get_DefaultHandle_ThrowsThroughTheRuntimeCheckedHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.ThrowsExactly<InvalidOperationException>(() => Family.Get<Entity<DefaultWorld>, GameHealth>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => Family.Get<Entity, GameHealth>(default));
        }

        [TestMethod]
        public void Get_ViaConstrainedIEntityOnTypedHandleLackingComponent_ThrowsInvalidOperationException()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ConstrainedGetWorld>();
            var wall = global::StarEcs.Ecs.Spawn<ConstrainedGetWorld, GameWall>().Commit();

            Assert.ThrowsExactly<InvalidOperationException>(() => ReadRef<Entity<ConstrainedGetWorld, GameWall>, GameHealth>(wall));
        }

        [TestMethod]
        public void HasAndGet_StaleHandlesAfterWorldDisposal_ThrowWorldNotActiveInsteadOfReturningFalseOrMissingComponent()
        {
            Entity<DisposedWorld, GameShip> ship;
            Entity<DisposedWorld> worldShip;
            using (var world = global::StarEcs.Ecs.CreateWorld<DisposedWorld>())
            {
                ship = global::StarEcs.Ecs.Spawn<DisposedWorld, GameShip>().Commit();
                worldShip = ship;
            }

            var getFailure = Assert.ThrowsExactly<InvalidOperationException>(() => _ = worldShip.Get<GameHealth>());
            StringAssert.Contains(getFailure.Message, "not active");
            Assert.ThrowsExactly<InvalidOperationException>(() => ship.Has<GameHealth>());
        }

        private static bool ReadRef<TEntity, TComponent>(in TEntity entity) where TEntity : struct, IEntity where TComponent : struct =>
            Unsafe.IsNullRef(ref entity.Get<TComponent>());

        private readonly struct ConstrainedGetWorld : IWorld;

        private readonly struct DisposedWorld : IWorld;

        private readonly struct SlotWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;
    }

    [TestClass]
    public class Destroy
    {
        [TestMethod]
        public void Destroy_LiveEntity_DestroysItThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LiveWorld>();
            var viaPlain = global::StarEcs.Ecs.Spawn<LiveWorld, GameShip>().Commit();
            var viaWorld = global::StarEcs.Ecs.Spawn<LiveWorld, GameShip>().Commit();
            var viaTyped = global::StarEcs.Ecs.Spawn<LiveWorld, GameShip>().Commit();

            Family.Destroy<Entity>(viaPlain);
            Family.Destroy<Entity<LiveWorld>>(viaWorld);
            Family.Destroy(viaTyped);

            Assert.IsFalse(viaPlain.IsAlive);
            Assert.IsFalse(viaWorld.IsAlive);
            Assert.IsFalse(viaTyped.IsAlive);
        }

        [TestMethod]
        public void Destroy_EntityWithDestructors_RunsThemThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DestructorWorld>();
            var log = new DestroyLog();
            var viaPlain = Destructors.Spawn(log.Record<DestructorWorld>("plain"));
            var viaWorld = Destructors.Spawn(log.Record<DestructorWorld>("world"));
            var viaTyped = Destructors.Spawn(log.Record<DestructorWorld>("typed"));

            Family.Destroy<Entity>(viaPlain);
            Family.Destroy<Entity<DestructorWorld>>(viaWorld);
            Family.Destroy(viaTyped);

            CollectionAssert.AreEqual(new[] { "plain", "world", "typed" }, log.Calls);
        }

        [TestMethod]
        public void Destroy_DefaultHandle_ThrowsInvalidEntityForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.ThrowsExactly<InvalidEntityException>(() => Family.Destroy(default(Entity<DefaultWorld, PlainArchetype>)));
            Assert.ThrowsExactly<InvalidEntityException>(() => Family.Destroy(default(Entity<DefaultWorld>)));
            Assert.ThrowsExactly<InvalidEntityException>(() => Family.Destroy(default(Entity)));
        }

        [TestMethod]
        public void Destroy_DeadEntity_ThrowsInvalidEntityForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DeadWorld>();
            var typed = global::StarEcs.Ecs.Spawn<DeadWorld, PlainArchetype>().Commit();
            Entity<DeadWorld> worldHandle = typed;
            Entity plain = typed;
            global::StarEcs.Ecs.Destroy(typed);

            Assert.ThrowsExactly<InvalidEntityException>(() => Family.Destroy(typed));
            Assert.ThrowsExactly<InvalidEntityException>(() => Family.Destroy(worldHandle));
            Assert.ThrowsExactly<InvalidEntityException>(() => Family.Destroy(plain));
        }

        [TestMethod]
        public void Destroy_InsideADestructor_ThrowsForEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GuardWorld>();
            var other = global::StarEcs.Ecs.Spawn<GuardWorld, PlainArchetype>().Commit();
            Entity<GuardWorld> worldHandle = other;
            Entity plain = other;
            var checkedGuard = false;
            var target = Destructors.Spawn<GuardWorld>((_, _) =>
            {
                if (checkedGuard)
                {
                    return;
                }

                checkedGuard = true;
                Assert.ThrowsExactly<InvalidOperationException>(() => Family.Destroy(other));
                Assert.ThrowsExactly<InvalidOperationException>(() => Family.Destroy(worldHandle));
                Assert.ThrowsExactly<InvalidOperationException>(() => Family.Destroy(plain));
            });

            global::StarEcs.Ecs.Destroy(target);

            Assert.IsTrue(checkedGuard);
            Assert.IsTrue(other.IsAlive);
        }

        private readonly struct LiveWorld : IWorld;

        private readonly struct DestructorWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;

        private readonly struct DeadWorld : IWorld;

        private readonly struct GuardWorld : IWorld;
    }

    [TestClass]
    public class DestroyBuffered
    {
        [TestMethod]
        public void DestroyBuffered_LiveEntity_DestroysItOnReplayThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<BufferedWorld>();
            var viaPlain = global::StarEcs.Ecs.Spawn<BufferedWorld, GameShip>().Commit();
            var viaWorld = global::StarEcs.Ecs.Spawn<BufferedWorld, GameShip>().Commit();
            var viaTyped = global::StarEcs.Ecs.Spawn<BufferedWorld, GameShip>().Commit();

            Family.DestroyBuffered<Entity>(viaPlain);
            Family.DestroyBuffered<Entity<BufferedWorld>>(viaWorld);
            Family.DestroyBuffered(viaTyped);
            var aliveBeforeReplay = viaPlain.IsAlive && viaWorld.IsAlive && viaTyped.IsAlive;
            global::StarEcs.Ecs.Replay<BufferedWorld>();

            Assert.IsTrue(aliveBeforeReplay);
            Assert.IsFalse(viaPlain.IsAlive);
            Assert.IsFalse(viaWorld.IsAlive);
            Assert.IsFalse(viaTyped.IsAlive);
        }

        [TestMethod]
        public void DestroyBuffered_EntityWithDestructors_RunsThemOnReplayThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DestructorWorld>();
            var log = new DestroyLog();
            var viaPlain = Destructors.Spawn(log.Record<DestructorWorld>("plain"));
            var viaWorld = Destructors.Spawn(log.Record<DestructorWorld>("world"));
            var viaTyped = Destructors.Spawn(log.Record<DestructorWorld>("typed"));

            Family.DestroyBuffered<Entity>(viaPlain);
            Family.DestroyBuffered<Entity<DestructorWorld>>(viaWorld);
            Family.DestroyBuffered(viaTyped);
            var callsBeforeReplay = log.Calls.Length;
            global::StarEcs.Ecs.Replay<DestructorWorld>();

            Assert.AreEqual(0, callsBeforeReplay);
            CollectionAssert.AreEqual(new[] { "plain", "world", "typed" }, log.Calls);
        }

        private readonly struct BufferedWorld : IWorld;

        private readonly struct DestructorWorld : IWorld;
    }

    [TestClass]
    public class Equality
    {
        [TestMethod]
        public void Equals_OneEntityInEachForm_IsEqualToTheSameFormOfItselfOnly()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<EqualityWorld>();
            var ship = global::StarEcs.Ecs.Spawn<EqualityWorld, GameShip>().Commit();
            var other = global::StarEcs.Ecs.Spawn<EqualityWorld, GameShip>().Commit();
            Entity<EqualityWorld> worldHandle = ship;
            Entity plain = ship;

            Assert.IsTrue(worldHandle.TryAs<GameShip>(out var typedAgain));
            Assert.IsTrue(ship == typedAgain);
            Assert.AreEqual(ship.GetHashCode(), typedAgain.GetHashCode());
            Assert.IsTrue(ship != other);

            Entity<EqualityWorld> worldAgain = typedAgain;
            Assert.IsTrue(worldHandle == worldAgain);
            Assert.AreEqual(worldHandle.GetHashCode(), worldAgain.GetHashCode());
            Assert.IsTrue(worldHandle != (Entity<EqualityWorld>)other);

            Entity plainViaWorld = worldHandle;
            Assert.IsTrue(plain == plainViaWorld);
            Assert.AreEqual(plain.GetHashCode(), plainViaWorld.GetHashCode());
            Assert.IsTrue(plain != (Entity)other);
            Assert.IsTrue(plain != default);
        }

        [TestMethod]
        public void ImplicitWideningAndNarrowing_DefaultTypedHandleWithNonZeroIds_PreservesCanonicalDefaultEquality()
        {
            Assert.IsGreaterThan(0, ArchetypeId<GameWall>.Get());
            Entity<DefaultWideningWorld, GameWall> typedNone = default;
            Entity<DefaultWideningWorld> worldNone = typedNone;
            Entity plainNone = typedNone;

            Assert.IsTrue(worldNone.IsNone);
            Assert.AreEqual(default(Entity<DefaultWideningWorld>), worldNone);
            Assert.IsTrue(plainNone.IsNone);
            Assert.AreEqual(default(Entity), plainNone);
        }

        private readonly struct DefaultWideningWorld : IWorld;

        private readonly struct EqualityWorld : IWorld;
    }

    [TestClass]
    public class Layout
    {
        [TestMethod]
        public void SizeOf_EachHandle_IsSixteenTwelveAndEightBytes()
        {
            Assert.AreEqual(16, Unsafe.SizeOf<Entity>());
            Assert.AreEqual(12, Unsafe.SizeOf<Entity<SizeWorld>>());
            Assert.AreEqual(8, Unsafe.SizeOf<Entity<SizeWorld, GameShip>>());
        }

        private readonly struct SizeWorld : IWorld;
    }

    [TestClass]
    public class Formatting
    {
        [TestMethod]
        public void ToString_LiveEntity_PrintsTheTypeArgumentsEachHandleKnowsAndTheIdsItStores()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<PrintWorld>();
            var ship = global::StarEcs.Ecs.Spawn<PrintWorld, GameShip>().Commit();
            Entity<PrintWorld> worldHandle = ship;
            Entity plain = ship;
            int archetypeId = ArchetypeId<GameShip>.Get();
            int worldId = WorldId<PrintWorld>.Get();

            Assert.AreEqual($"Entity<PrintWorld, GameShip>(slot {ship.Slot}, generation {ship.Generation})", ship.ToString());
            Assert.AreEqual($"Entity<PrintWorld>(archetype {archetypeId}, slot {ship.Slot}, generation {ship.Generation})", worldHandle.ToString());
            Assert.AreEqual($"Entity(world {worldId}, archetype {archetypeId}, slot {ship.Slot}, generation {ship.Generation})", plain.ToString());
        }

        private readonly struct PrintWorld : IWorld;
    }
}

/// <summary>Scenario helpers generic over the handle, so every form of an entity takes the same constrained call.</summary>
file static class Family
{
    internal static bool IsNone<TEntity>(in TEntity entity) where TEntity : struct, IEntity => entity.IsNone;

    internal static bool IsAlive<TEntity>(in TEntity entity) where TEntity : struct, IEntity => entity.IsAlive;

    internal static bool Has<TEntity, TComponent>(in TEntity entity) where TEntity : struct, IEntity where TComponent : struct => entity.Has<TComponent>();

    internal static ref TComponent Get<TEntity, TComponent>(in TEntity entity) where TEntity : struct, IEntity where TComponent : struct => ref entity.Get<TComponent>();

    internal static void Destroy<TEntity>(in TEntity entity) where TEntity : struct, IEntity => global::StarEcs.Ecs.Destroy(in entity);

    internal static void DestroyBuffered<TEntity>(in TEntity entity) where TEntity : struct, IEntity => global::StarEcs.Ecs.DestroyBuffered(in entity);
}
