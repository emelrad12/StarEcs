using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;
using StarEcs.SchemaFixtures.Mod;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Tag filters over the arena: two ships at positions 1 and 2 and a wall at 10. GameShip declares GameDocked, LibraryResting, ModShieldsUp and ModTargeted;
/// GameWall declares only ModShieldsUp, so the same tag has index 2 in the ship and 0 in the wall.
/// </summary>
public partial class GeneratedQueryTest
{
    [TestClass]
    public partial class TagFilters
    {
        [TestMethod]
        public void Query_IfTagOnOneArchetype_VisitsOnlyTaggedEntities()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<IfTagWorld>();
            var (_, second, _) = SpawnTaggableArena<IfTagWorld>();
            second.SetTag<GameDocked>();

            var totals = new int[1];
            SumDockedQuery<IfTagWorld>(totals).Complete();

            Assert.AreEqual(2, totals[0]);
        }

        [TestMethod]
        public void Query_IfNotTagOnOneArchetype_VisitsOnlyUntaggedEntities()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<IfNotTagWorld>();
            var (_, second, _) = SpawnTaggableArena<IfNotTagWorld>();
            second.SetTag<GameDocked>();

            var totals = new int[1];
            SumUndockedShipsQuery<IfNotTagWorld>(totals).Complete();

            Assert.AreEqual(1, totals[0]);
        }

        [TestMethod]
        public void Query_BothFilters_VisitsEntitiesMatchingBoth()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<BothWorld>();
            var (first, second, _) = SpawnTaggableArena<BothWorld>();
            first.SetTag<ModShieldsUp>();
            second.SetTag<ModShieldsUp>();
            second.SetTag<GameDocked>();
            // Neither shielded nor docked, so only the required tag leaves it out.
            global::StarEcs.Ecs.Spawn<BothWorld, GameShip>().Commit().Get<LibraryPosition>().X = 4;

            var totals = new int[1];
            SumShieldedUndockedQuery<BothWorld>(totals).Complete();

            Assert.AreEqual(1, totals[0]);
        }

        [TestMethod]
        public void Query_Filter_PassesTheVisitedEntityAndItsComponents()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<EntityWorld>();
            var (_, second, _) = SpawnTaggableArena<EntityWorld>();
            second.SetTag<GameDocked>();

            var visits = new ConcurrentBag<object>();
            CollectDockedQuery<EntityWorld>(visits).Complete();

            Assert.AreEqual((second, 2), visits.Single());
        }

        [TestMethod]
        public void ScheduleNamed_TagWithDifferentIndicesInTwoArchetypes_TestsEachArchetypesBit()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<IndexWorld>();
            var (first, second, wall) = SpawnTaggableArena<IndexWorld>();
            first.SetTag<ModShieldsUp>();
            second.SetTag<GameDocked>();
            second.SetTag<LibraryResting>();
            second.SetTag<ModTargeted>();
            wall.SetTag<ModShieldsUp>();

            var totals = new int[1];
            SumShieldsUpQuery<IndexWorld>(totals).Complete();

            Assert.AreEqual(1 + 10, totals[0]);
        }

        [TestMethod]
        public void ScheduleMatching_IfTag_SkipsArchetypesWithoutTheTag()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<MatchIfWorld>();
            var (first, _, _) = SpawnTaggableArena<MatchIfWorld>();
            first.SetTag<GameDocked>();

            var totals = new int[1];
            SumAnyDockedQuery<MatchIfWorld>(totals).Complete();

            Assert.AreEqual(1, totals[0]);
        }

        [TestMethod]
        public void ScheduleMatching_IfNotTag_IncludesArchetypesWithoutTheTag()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<MatchIfNotWorld>();
            var (first, _, _) = SpawnTaggableArena<MatchIfNotWorld>();
            first.SetTag<GameDocked>();

            var totals = new int[1];
            SumAnyUndockedQuery<MatchIfNotWorld>(totals).Complete();

            Assert.AreEqual(2 + 10, totals[0]);
        }

        [TestMethod]
        [DataRow(true, DisplayName = "[IfTag]")]
        [DataRow(false, DisplayName = "[IfNotTag]")]
        public void ScheduleMatching_FilterTagNoArchetypeHas_IsClearOnEveryEntity(bool required)
        {
            // Data rows run in parallel, so each gets its own world.
            var total = required ? SumUnused<UnusedIfWorld>(UnusedIfTagQuery<UnusedIfWorld>) : SumUnused<UnusedIfNotWorld>(UnusedIfNotTagQuery<UnusedIfNotWorld>);

            Assert.AreEqual(required ? 0 : 1 + 2 + 10, total);
        }

        [TestMethod]
        public void Query_FilterMatchingNothing_CompletesWithoutVisits()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NothingWorld>();
            SpawnTaggableArena<NothingWorld>();

            var totals = new int[1];
            SumDockedQuery<NothingWorld>(totals).Complete();

            Assert.AreEqual(0, totals[0]);
        }

        [TestMethod]
        public void Query_FiltersInBothTagWords_TestEachWord()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WideWorld>();
            var counted = global::StarEcs.Ecs.Spawn<WideWorld, WideTagged>().Commit();
            counted.Get<WidePayload>().Value = 1;
            counted.SetTag<Wide64>();
            var excluded = global::StarEcs.Ecs.Spawn<WideWorld, WideTagged>().Commit();
            excluded.Get<WidePayload>().Value = 10;
            excluded.SetTag<Wide64>();
            excluded.SetTag<Wide00>();
            global::StarEcs.Ecs.Spawn<WideWorld, WideTagged>().Commit().Get<WidePayload>().Value = 100;

            var totals = new int[1];
            SumWideQuery<WideWorld>(totals).Complete();

            Assert.AreEqual(1, totals[0]);
        }

        private static int SumUnused<TWorld>(Func<int[], JobHandle> query) where TWorld : struct, IWorld
        {
            using var world = global::StarEcs.Ecs.CreateWorld<TWorld>();
            SpawnTaggableArena<TWorld>();

            var totals = new int[1];
            query(totals).Complete();
            return totals[0];
        }

        private static (Entity<TWorld, GameShip> First, Entity<TWorld, GameShip> Second, Entity<TWorld, GameWall> Wall) SpawnTaggableArena<TWorld>() where TWorld : struct, IWorld
        {
            var first = global::StarEcs.Ecs.Spawn<TWorld, GameShip>().Commit();
            first.Get<LibraryPosition>().X = 1;
            var second = global::StarEcs.Ecs.Spawn<TWorld, GameShip>().Commit();
            second.Get<LibraryPosition>().X = 2;
            var wall = global::StarEcs.Ecs.Spawn<TWorld, GameWall>().Commit();
            wall.Get<LibraryPosition>().X = 10;
            return (first, second, wall);
        }

        [Query(typeof(GameShip)), IfTag(typeof(GameDocked))]
        private static void SumDocked<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query(typeof(GameShip)), IfNotTag(typeof(GameDocked))]
        private static void SumUndockedShips<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query(typeof(GameShip)), IfTag(typeof(ModShieldsUp)), IfNotTag(typeof(GameDocked))]
        private static void SumShieldedUndocked<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query(typeof(GameShip)), IfTag(typeof(GameDocked))]
        private static void CollectDocked<TWorld>(Entity<TWorld, GameShip> entity, in LibraryPosition position, ConcurrentBag<object> visits) where TWorld : struct, IWorld =>
            visits.Add((entity, position.X));

        [Query(typeof(GameShip), typeof(GameWall)), IfTag(typeof(ModShieldsUp))]
        private static void SumShieldsUp<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query, IfTag(typeof(GameDocked))]
        private static void SumAnyDocked<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query, IfNotTag(typeof(GameDocked))]
        private static void SumAnyUndocked<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query, IfTag(typeof(UnusedTag))]
        private static void UnusedIfTag<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query, IfNotTag(typeof(UnusedTag))]
        private static void UnusedIfNotTag<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query(typeof(WideTagged)), IfTag(typeof(Wide64)), IfNotTag(typeof(Wide00))]
        private static void SumWide<TWorld>(in WidePayload payload, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], payload.Value);

        private readonly struct IfTagWorld : IWorld;

        private readonly struct IfNotTagWorld : IWorld;

        private readonly struct BothWorld : IWorld;

        private readonly struct EntityWorld : IWorld;

        private readonly struct IndexWorld : IWorld;

        private readonly struct MatchIfWorld : IWorld;

        private readonly struct MatchIfNotWorld : IWorld;

        private readonly struct UnusedIfWorld : IWorld;

        private readonly struct UnusedIfNotWorld : IWorld;

        private readonly struct NothingWorld : IWorld;

        private readonly struct WideWorld : IWorld;
    }
}
