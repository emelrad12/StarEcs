using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

public partial class RuntimeSchemaTest
{
    /// <summary>
    /// The test host lists the game and mod fixtures but not the library fixture. The game's archetypes use the library's components and group, and the mod
    /// extends them with a component and a group of its own.
    /// </summary>
    [TestClass]
    public partial class ListedFixtures
    {
        [TestMethod]
        public void Build_ListedGameAndMod_GivesEachArchetypeComponentsFromEveryAssembly()
        {
            Assert.AreSequenceEqual(
                new[] { typeof(GameCargo), typeof(GameHealth), typeof(LibraryPosition), typeof(LibraryVelocity), typeof(ModFuel), typeof(ModShield), typeof(ModShieldCharge) },
                ComponentsOf(typeof(GameShip)));
            Assert.AreSequenceEqual(new[] { typeof(LibraryPosition), typeof(ModShield), typeof(ModShieldCharge) }, ComponentsOf(typeof(GameWall)));
        }

        [TestMethod]
        public void Build_ListedGameAndMod_GivesEachArchetypeTagsFromEveryAssembly()
        {
            Assert.AreSequenceEqual(new[] { typeof(GameDocked), typeof(LibraryResting), typeof(ModShieldsUp), typeof(ModTargeted) }, TagsOf(typeof(GameShip)));
            Assert.AreSequenceEqual(new[] { typeof(ModShieldsUp) }, TagsOf(typeof(GameWall)));
        }

        [TestMethod]
        public void Spawn_GameShip_StoresComponentsFromEveryAssembly()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SpawnWorld>();
            var first = global::StarEcs.Ecs.Spawn<SpawnWorld, GameShip>().Commit();
            var second = global::StarEcs.Ecs.Spawn<SpawnWorld, GameShip>().Commit();

            first.Get<LibraryPosition>().X = 1;
            first.Get<GameCargo>().Units = 2;
            first.Get<ModFuel>().Amount = 3;
            first.Get<ModShield>().Strength = 4;
            first.Get<ModShieldCharge>().Seconds = 5;

            Assert.AreEqual(1, first.Get<LibraryPosition>().X);
            Assert.AreEqual(2, first.Get<GameCargo>().Units);
            Assert.AreEqual(3, first.Get<ModFuel>().Amount);
            Assert.AreEqual(4, first.Get<ModShield>().Strength);
            Assert.AreEqual(5, first.Get<ModShieldCharge>().Seconds);
            Assert.AreEqual(0, second.Get<ModShield>().Strength);
        }

        [TestMethod]
        public void Query_GameShip_ReadsComponentsFromEveryAssembly()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<QueryWorld>();
            for (var index = 1; index <= 3; index++)
            {
                var ship = global::StarEcs.Ecs.Spawn<QueryWorld, GameShip>().Commit();
                ship.Get<LibraryPosition>().X = index;
                ship.Get<ModShield>().Strength = 10 * index;
            }

            var totals = new int[2];
            SumQuery<QueryWorld>(totals).Complete();

            Assert.AreSequenceEqual([6, 60], totals);
        }

        [Query(typeof(GameShip))]
        private static void Sum<TWorld>(in LibraryPosition position, in ModShield shield, int[] totals) where TWorld : struct, IWorld
        {
            Interlocked.Add(ref totals[0], position.X);
            Interlocked.Add(ref totals[1], shield.Strength);
        }

        private static Type[] ComponentsOf(Type archetype) => [.. ProgramState.Schema.Archetypes.Single(descriptor => descriptor.Type == archetype).Components];

        private static Type[] TagsOf(Type archetype) => [.. ProgramState.Schema.Archetypes.Single(descriptor => descriptor.Type == archetype).Tags];

        private readonly struct SpawnWorld : IWorld;

        private readonly struct QueryWorld : IWorld;
    }
}
