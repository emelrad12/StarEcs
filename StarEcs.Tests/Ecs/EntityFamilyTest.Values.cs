using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

/// <summary>Whole-value access, which works for every component layout (columnar components spec D14, C7), through each handle as one constrained call.</summary>
public partial class EntityFamilyTest
{
    [TestClass]
    public class Set
    {
        [TestMethod]
        public void Set_ComponentOfTheArchetype_WritesTheSlotThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SlotWorld>();
            var ship = global::StarEcs.Ecs.Spawn<SlotWorld, GameShip>().Commit();

            Values.Set<Entity<SlotWorld, GameShip>, ModShield>(ship, new ModShield { Strength = 3 });
            Assert.AreEqual(3, ship.Get<ModShield>().Strength);
            Values.Set<Entity<SlotWorld>, ModShield>(ship, new ModShield { Strength = 5 });
            Assert.AreEqual(5, ship.Get<ModShield>().Strength);
            Values.Set<Entity, ModShield>(ship, new ModShield { Strength = 7 });
            Assert.AreEqual(7, ship.Get<ModShield>().Strength);
        }

        [TestMethod]
        public void Set_ComponentTheArchetypeLacks_ThrowsNamingItThroughTheRuntimeCheckedHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>().Commit();
            Entity<LacksWorld> worldHandle = wall;
            Entity plain = wall;

            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => Values.Set<Entity<LacksWorld>, GameHealth>(worldHandle, default)).Message, nameof(GameHealth));
            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => Values.Set<Entity, GameHealth>(plain, default)).Message, nameof(GameHealth));
        }

        [TestMethod]
        public void Set_DefaultHandle_ThrowsThroughTheRuntimeCheckedHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.ThrowsExactly<InvalidOperationException>(() => Values.Set<Entity<DefaultWorld>, GameHealth>(default, default));
            Assert.ThrowsExactly<InvalidOperationException>(() => Values.Set<Entity, GameHealth>(default, default));
        }

        private readonly struct SlotWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;
    }

    [TestClass]
    public class Read
    {
        [TestMethod]
        public void Read_ComponentOfTheArchetype_ReturnsTheSlotsValueThroughEachHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SlotWorld>();
            var ship = global::StarEcs.Ecs.Spawn<SlotWorld, GameShip>().Commit();
            ship.Get<ModShield>().Strength = 9;

            Assert.AreEqual(9, Values.Read<Entity<SlotWorld, GameShip>, ModShield>(ship).Strength);
            Assert.AreEqual(9, Values.Read<Entity<SlotWorld>, ModShield>(ship).Strength);
            Assert.AreEqual(9, Values.Read<Entity, ModShield>(ship).Strength);
        }

        [TestMethod]
        public void Read_ChangingTheReturnedValue_LeavesTheSlotUnchanged()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CopyWorld>();
            var ship = global::StarEcs.Ecs.Spawn<CopyWorld, GameShip>().Commit();
            ship.Get<ModShield>().Strength = 4;

            var copy = Values.Read<Entity, ModShield>(ship);
            copy.Strength = 8;

            Assert.AreEqual(4, ship.Get<ModShield>().Strength);
        }

        [TestMethod]
        public void Read_ComponentTheArchetypeLacks_ThrowsNamingItThroughTheRuntimeCheckedHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LacksWorld>();
            var wall = global::StarEcs.Ecs.Spawn<LacksWorld, GameWall>().Commit();
            Entity<LacksWorld> worldHandle = wall;
            Entity plain = wall;

            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => Values.Read<Entity<LacksWorld>, GameHealth>(worldHandle)).Message, nameof(GameHealth));
            StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => Values.Read<Entity, GameHealth>(plain)).Message, nameof(GameHealth));
        }

        [TestMethod]
        public void Read_DefaultHandle_ThrowsThroughTheRuntimeCheckedHandles()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DefaultWorld>();

            Assert.ThrowsExactly<InvalidOperationException>(() => Values.Read<Entity<DefaultWorld>, GameHealth>(default));
            Assert.ThrowsExactly<InvalidOperationException>(() => Values.Read<Entity, GameHealth>(default));
        }

        private readonly struct SlotWorld : IWorld;

        private readonly struct CopyWorld : IWorld;

        private readonly struct LacksWorld : IWorld;

        private readonly struct DefaultWorld : IWorld;
    }
}

/// <summary>Whole-value helpers generic over the handle, so every form of an entity takes the same constrained call.</summary>
file static class Values
{
    internal static void Set<TEntity, TComponent>(in TEntity entity, in TComponent value) where TEntity : struct, IEntity where TComponent : struct => entity.Set(in value);

    internal static TComponent Read<TEntity, TComponent>(in TEntity entity) where TEntity : struct, IEntity where TComponent : struct => entity.Read<TComponent>();
}
