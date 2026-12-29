using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;

namespace StarEcs.Tests.Ecs;

/// <summary>A query whose handle names its world runs in that world, without the call saying which, and leaves the entities of other worlds alone.</summary>
public partial class GeneratedQueryTest
{
    [TestClass]
    public partial class NamedWorld
    {
        [TestMethod]
        public void Query_TypedHandleNamesTheWorld_VisitsOnlyThatWorldsShips()
        {
            using var hall = global::StarEcs.Ecs.CreateWorld<TypedWorld>();
            using var other = global::StarEcs.Ecs.CreateWorld<TypedNeighbour>();
            Entity<TypedWorld, GameShip>[] ships = [SpawnShip<TypedWorld>(), SpawnShip<TypedWorld>()];
            var stranger = SpawnShip<TypedNeighbour>();

            var visited = new ConcurrentBag<Entity<TypedWorld, GameShip>>();
            HurtShipQuery(visited).Complete();

            Assert.AreSequenceEqual(ships, visited.ToArray(), SequenceOrder.InAnyOrder);
            foreach (var ship in ships) Assert.AreEqual(1, ship.Get<GameHealth>().Value);
            Assert.AreEqual(0, stranger.Get<GameHealth>().Value);
        }

        [TestMethod]
        public void Query_WorldHandleNamesTheWorld_VisitsEveryMatchingArchetypeOfThatWorld()
        {
            using var hall = global::StarEcs.Ecs.CreateWorld<MixedWorld>();
            using var other = global::StarEcs.Ecs.CreateWorld<MixedNeighbour>();
            Entity<MixedWorld> ship = SpawnShip<MixedWorld>();
            Entity<MixedWorld> wall = global::StarEcs.Ecs.Spawn<MixedWorld, GameWall>().Commit();
            SpawnShip<MixedNeighbour>();

            var visited = new ConcurrentBag<Entity<MixedWorld>>();
            CollectQuery(visited).Complete();

            Assert.AreSequenceEqual([ship, wall], visited.ToArray(), SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void Query_BatchNamesTheWorld_HandsOutThatWorldsEntities()
        {
            using var hall = global::StarEcs.Ecs.CreateWorld<BatchWorld>();
            using var other = global::StarEcs.Ecs.CreateWorld<BatchNeighbour>();
            Entity<BatchWorld, GameShip>[] ships = [SpawnShip<BatchWorld>(), SpawnShip<BatchWorld>(), SpawnShip<BatchWorld>()];
            SpawnShip<BatchNeighbour>();

            var visited = new ConcurrentBag<Entity<BatchWorld, GameShip>>();
            CollectBatchQuery(visited).Complete();

            Assert.AreSequenceEqual(ships, visited.ToArray(), SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void Query_NamedWorldIsNotActive_Throws()
        {
            var failure = Assert.ThrowsExactly<InvalidOperationException>(static () => VisitAbsentQuery());

            Assert.Contains("is not active", failure.Message);
        }

        private static Entity<TWorld, GameShip> SpawnShip<TWorld>() where TWorld : struct, IWorld => global::StarEcs.Ecs.Spawn<TWorld, GameShip>().Commit();

        [Query(typeof(GameShip))]
        private static void HurtShip(Entity<TypedWorld, GameShip> ship, ref GameHealth health, ConcurrentBag<Entity<TypedWorld, GameShip>> visited)
        {
            health.Value++;
            visited.Add(ship);
        }

        [Query]
        private static void Collect(Entity<MixedWorld> entity, in LibraryPosition _, ConcurrentBag<Entity<MixedWorld>> visited) => visited.Add(entity);

        [VectorizedQuery(typeof(GameShip), VectorSize = 8)]
        private static void CollectBatch(QueryBatch<BatchWorld, GameShip> batch, ConcurrentBag<Entity<BatchWorld, GameShip>> visited)
        {
            for (var index = 0; index < batch.Length; index++)
            {
                if (batch.IsSelected(index)) visited.Add(batch.GetEntity(index));
            }
        }

        [Query(typeof(GameShip))]
        private static void VisitAbsent(Entity<AbsentWorld, GameShip> _) { }

        public readonly struct TypedWorld : IWorld;
        public readonly struct TypedNeighbour : IWorld;
        public readonly struct MixedWorld : IWorld;
        public readonly struct MixedNeighbour : IWorld;
        public readonly struct BatchWorld : IWorld;
        public readonly struct BatchNeighbour : IWorld;
        public readonly struct AbsentWorld : IWorld;
    }
}
