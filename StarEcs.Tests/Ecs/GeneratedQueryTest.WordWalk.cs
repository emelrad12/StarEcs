using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Scheduling;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Generated queries walk the alive bits word by word instead of reading every slot's generation (entity tags spec C15, P15). Each entity's position X is
/// unique, so a query that collects X shows exactly which entities it visited, and how often.
/// </summary>
public partial class GeneratedQueryTest
{
    [TestClass]
    public partial class WordWalk
    {
        [TestMethod]
        public void Query_UsedLengthAroundWordBoundaries_VisitsEveryLiveEntityOnce()
        {
            foreach (var count in new[] { 1, 63, 64, 65, 255, 256, 257, 1000 })
            {
                using var world = global::StarEcs.Ecs.CreateWorld<BoundaryWorld>();
                SpawnShips<BoundaryWorld>(count);

                CollectionAssert.AreEqual(Enumerable.Range(1, count).ToArray(), Visit<BoundaryWorld>(CollectShipsQuery<BoundaryWorld>), $"{count} entities");
            }
        }

        /// <summary>A per-entity query's ranges may be cut at any slot (runtime weight hints spec C7); heavier weights cut more ranges, mid-word.</summary>
        [TestMethod]
        [DataRow(JobWeightHint.Small)]
        [DataRow(JobWeightHint.Medium)]
        [DataRow(JobWeightHint.Huge)]
        public void Query_RangesCutAtAnySlot_VisitEveryLiveEntityOnce(JobWeightHint weight)
        {
            switch (weight)
            {
                case JobWeightHint.Small:
                    VerifyRanges<SmallRangesWorld>(CollectShipsSmallQuery<SmallRangesWorld>);
                    break;
                case JobWeightHint.Medium:
                    VerifyRanges<MediumRangesWorld>(CollectShipsMediumQuery<MediumRangesWorld>);
                    break;
                default:
                    VerifyRanges<HugeRangesWorld>(CollectShipsHugeQuery<HugeRangesWorld>);
                    break;
            }
        }

        private static void VerifyRanges<TWorld>(Func<ConcurrentBag<int>, JobHandle> query) where TWorld : struct, IWorld
        {
            foreach (var count in new[] { 1, 7, 8, 9, 63, 64, 65, 255, 256, 257, 1000 })
            {
                using var world = global::StarEcs.Ecs.CreateWorld<TWorld>();
                var ships = SpawnShips<TWorld>(count);
                var kept = new List<int>();
                for (var index = 0; index < ships.Length; index++)
                {
                    if (index % 5 == 3) global::StarEcs.Ecs.Destroy(ships[index]);
                    else kept.Add(index + 1);
                }

                CollectionAssert.AreEqual(kept, Visit<TWorld>(query), $"{count} entities");
            }
        }

        [TestMethod]
        public void Query_CrossArchetypeRangesCutAtAnySlot_VisitEachArchetypesEntitiesOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CrossRangesWorld>();
            SpawnShips<CrossRangesWorld>(130);
            for (var index = 0; index < 70; index++)
            {
                global::StarEcs.Ecs.Spawn<CrossRangesWorld, GameWall>().Commit().Get<LibraryPosition>().X = 10_001 + index;
            }

            int[] expected = [.. Enumerable.Range(1, 130), .. Enumerable.Range(10_001, 70)];
            CollectionAssert.AreEqual(expected, Visit<CrossRangesWorld>(CollectShipsAndWallsHugeQuery<CrossRangesWorld>));
        }

        /// <summary>Neighbouring ranges share tag words when cut mid-word; tag writes are atomic, so none is lost (runtime weight hints spec C7).</summary>
        [TestMethod]
        public void Query_RangesCutMidWordWithTagWrites_SetEveryEntitysTag()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TagWritesWorld>();
            var ships = SpawnShips<TagWritesWorld>(1_000);
            for (var run = 0; run < 20; run++)
            {
                foreach (var ship in ships)
                {
                    ship.ClearTag<GameDocked>();
                }

                DockQuery<TagWritesWorld>().Complete();

                Assert.AreEqual(ships.Length, ships.Count(static ship => ship.HasTag<GameDocked>()), $"run {run}");
            }
        }

        [TestMethod]
        public void Query_DestroyedSlots_AreNeverVisited()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<HolesWorld>();
            var ships = SpawnShips<HolesWorld>(1000);
            var random = new Random(7);
            var kept = new List<int>();
            foreach (var ship in ships)
            {
                if (random.Next(3) == 0) global::StarEcs.Ecs.Destroy(ship);
                else kept.Add(ship.Get<LibraryPosition>().X);
            }

            CollectionAssert.AreEqual(kept, Visit<HolesWorld>(CollectShipsQuery<HolesWorld>));
        }

        [TestMethod]
        public void Query_FullEmptyAndMixedWords_VisitEachLiveEntityOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<MixedWorld>();
            var ships = SpawnShips<MixedWorld>(64 * 6);
            // Word 0 stays full, words 1 and 4 become empty, words 2, 3 and 5 keep every other entity.
            var kept = new List<int>();
            for (var index = 0; index < ships.Length; index++)
            {
                var word = index / 64;
                var destroy = word is 1 or 4 || word is 2 or 3 or 5 && index % 2 == 1;
                if (destroy) global::StarEcs.Ecs.Destroy(ships[index]);
                else kept.Add(index + 1);
            }

            CollectionAssert.AreEqual(kept, Visit<MixedWorld>(CollectShipsQuery<MixedWorld>));
        }

        [TestMethod]
        public void Query_LargePopulationAcrossWorkers_VisitsEachLiveEntityOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<LargeWorld>();
            var ships = SpawnShips<LargeWorld>(1_000_000);
            for (var index = 0; index < ships.Length; index += 7)
            {
                global::StarEcs.Ecs.Destroy(ships[index]);
            }

            int[] expected = [.. Enumerable.Range(0, ships.Length).Where(index => index % 7 != 0).Select(index => index + 1)];
            for (var run = 0; run < 3; run++)
            {
                CollectionAssert.AreEqual(expected, Visit<LargeWorld>(CollectShipsQuery<LargeWorld>), $"run {run}");
            }
        }

        [TestMethod]
        public void Query_CrossArchetypeWordRanges_VisitEachArchetypesEntitiesOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CrossWorld>();
            SpawnShips<CrossWorld>(130);
            for (var index = 0; index < 70; index++)
            {
                global::StarEcs.Ecs.Spawn<CrossWorld, GameWall>().Commit().Get<LibraryPosition>().X = 10_001 + index;
            }

            int[] expected = [.. Enumerable.Range(1, 130), .. Enumerable.Range(10_001, 70)];
            CollectionAssert.AreEqual(expected, Visit<CrossWorld>(CollectShipsAndWallsQuery<CrossWorld>));
        }

        [TestMethod]
        public void Query_EntityParameter_GetsTheVisitedSlotsGeneration()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GenerationWorld>();
            var ships = SpawnShips<GenerationWorld>(70);
            global::StarEcs.Ecs.Destroy(ships[65]);
            var replacement = global::StarEcs.Ecs.Spawn<GenerationWorld, GameShip>().Commit();

            var entities = new ConcurrentBag<object>();
            CollectEntitiesQuery<GenerationWorld>(entities).Complete();

            Assert.HasCount(70, entities);
            Assert.IsTrue(entities.Contains(replacement));
            Assert.IsFalse(entities.Contains(ships[65]));
            Assert.IsTrue(entities.Cast<Entity<GenerationWorld, GameShip>>().All(entity => entity.IsAlive));
        }

        [TestMethod]
        public void Query_IfNotTagOnAnArchetypeWithoutTags_VisitsEveryLiveEntity()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TaglessWorld>();
            for (var index = 0; index < 100; index++)
            {
                global::StarEcs.Ecs.Spawn<TaglessWorld, TaglessArchetype>().Commit().Get<WidePayload>().Value = 1;
            }

            var tagged = global::StarEcs.Ecs.Spawn<TaglessWorld, WideTagged>().Commit();
            tagged.Get<WidePayload>().Value = 1_000;
            tagged.SetTag<Wide00>();

            var totals = new int[1];
            SumWithoutWide00Query<TaglessWorld>(totals).Complete();

            Assert.AreEqual(100, totals[0]);
        }

        private static Entity<TWorld, GameShip>[] SpawnShips<TWorld>(int count) where TWorld : struct, IWorld
        {
            var ships = new Entity<TWorld, GameShip>[count];
            for (var index = 0; index < count; index++)
            {
                ships[index] = global::StarEcs.Ecs.Spawn<TWorld, GameShip>().Commit();
                ships[index].Get<LibraryPosition>().X = index + 1;
            }

            return ships;
        }

        /// <summary>The X of every visited entity, sorted, so a missed or repeated visit shows.</summary>
        private static int[] Visit<TWorld>(Func<ConcurrentBag<int>, JobHandle> query) where TWorld : struct, IWorld
        {
            var visited = new ConcurrentBag<int>();
            query(visited).Complete();
            return [.. visited.Order()];
        }

        [Query(typeof(GameShip))]
        private static void CollectShips<TWorld>(in LibraryPosition position, ConcurrentBag<int> visited) where TWorld : struct, IWorld => visited.Add(position.X);

        [Query(typeof(GameShip), typeof(GameWall))]
        private static void CollectShipsAndWalls<TWorld>(in LibraryPosition position, ConcurrentBag<int> visited) where TWorld : struct, IWorld => visited.Add(position.X);

        [Query(typeof(GameShip), Weight = JobWeightHint.Small)]
        private static void CollectShipsSmall<TWorld>(in LibraryPosition position, ConcurrentBag<int> visited) where TWorld : struct, IWorld => visited.Add(position.X);

        [Query(typeof(GameShip), Weight = JobWeightHint.Medium)]
        private static void CollectShipsMedium<TWorld>(in LibraryPosition position, ConcurrentBag<int> visited) where TWorld : struct, IWorld => visited.Add(position.X);

        [Query(typeof(GameShip), Weight = JobWeightHint.Huge)]
        private static void CollectShipsHuge<TWorld>(in LibraryPosition position, ConcurrentBag<int> visited) where TWorld : struct, IWorld => visited.Add(position.X);

        [Query(typeof(GameShip), typeof(GameWall), Weight = JobWeightHint.Huge)]
        private static void CollectShipsAndWallsHuge<TWorld>(in LibraryPosition position, ConcurrentBag<int> visited) where TWorld : struct, IWorld => visited.Add(position.X);

        [Query(typeof(GameShip), Weight = JobWeightHint.Huge)]
        private static void Dock<TWorld>(Entity<TWorld, GameShip> entity, in LibraryPosition position) where TWorld : struct, IWorld => entity.SetTag<GameDocked>();

        [Query(typeof(GameShip))]
        private static void CollectEntities<TWorld>(Entity<TWorld, GameShip> entity, in LibraryPosition position, ConcurrentBag<object> entities) where TWorld : struct, IWorld =>
            entities.Add(entity);

        [Query, IfNotTag(typeof(Wide00))]
        private static void SumWithoutWide00<TWorld>(in WidePayload payload, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], payload.Value);

        private readonly struct BoundaryWorld : IWorld;

        private readonly struct HolesWorld : IWorld;

        private readonly struct MixedWorld : IWorld;

        private readonly struct LargeWorld : IWorld;

        private readonly struct CrossWorld : IWorld;

        private readonly struct GenerationWorld : IWorld;

        private readonly struct TaglessWorld : IWorld;

        private readonly struct SmallRangesWorld : IWorld;

        private readonly struct MediumRangesWorld : IWorld;

        private readonly struct HugeRangesWorld : IWorld;

        private readonly struct TagWritesWorld : IWorld;

        private readonly struct CrossRangesWorld : IWorld;
    }
}
