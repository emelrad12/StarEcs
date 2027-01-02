using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.SchemaFixtures.Game;
using StarEcs.SchemaFixtures.Library;
using StarEcs.SchemaFixtures.Mod;
using StarEcs.Tests.Ecs.Storage;
using StarEcs.TestSupport;

namespace StarEcs.Tests.Ecs;

/// <summary>Cross-archetype queries over the listed fixtures: GameShip and GameWall share LibraryPosition and ModShield, and only GameShip has GameHealth.</summary>
public partial class GeneratedQueryTest
{
    [TestClass]
    public partial class ScheduleMatching
    {
        [TestMethod]
        public void ScheduleMatching_ArgumentFreeQuery_RunsOverEveryArchetypeWithTheComponents()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<MatchWorld>();
            SpawnArena<MatchWorld>();

            var totals = new int[1];
            SumPositionsQuery<MatchWorld>(totals).Complete();

            Assert.AreEqual(1 + 2 + 10, totals[0]);
        }

        [TestMethod]
        public void ScheduleMatching_Without_SkipsArchetypesWithTheExcludedComponent()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<WithoutWorld>();
            SpawnArena<WithoutWorld>();

            var totals = new int[1];
            SumUnhealthyPositionsQuery<WithoutWorld>(totals).Complete();

            Assert.AreEqual(10, totals[0]);
        }

        [TestMethod]
        public void ScheduleMatching_WorldEntityParameter_IdentifiesEachEntityAcrossArchetypes()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<EntityWorld>();
            SpawnArena<EntityWorld>();

            var boxes = new ConcurrentBag<object>();
            CollectQuery<EntityWorld>(boxes).Complete();
            Entity<EntityWorld>[] entities = [.. boxes.Cast<Entity<EntityWorld>>()];

            Assert.HasCount(3, entities);
            Assert.AreEqual(2, entities.Count(entity => entity.TryAs<GameShip>(out _)));
            Assert.ContainsSingle(entity => entity.TryAs<GameWall>(out _), entities);
            Assert.IsTrue(entities.All(entity => entity.IsAlive && entity.Has<ModShield>()));
        }

        [TestMethod]
        public void ScheduleMatching_NoMatchingArchetypeHasEntities_ReturnsTheCompletedHandle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<EmptyWorld>();

            var handle = SumPositionsQuery<EmptyWorld>(new int[1]);

            Assert.IsTrue(handle.IsCompleted);
        }

        [TestMethod]
        public void ScheduleMatching_WithoutNamingAComponentNoArchetypeHas_ExcludesNothing()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<UnusedWithoutWorld>();
            SpawnArena<UnusedWithoutWorld>();

            var totals = new int[1];
            UnusedWithoutQuery<UnusedWithoutWorld>(totals).Complete();

            Assert.AreEqual(1 + 2 + 10, totals[0]);
        }

        [TestMethod]
        public void ScheduleMatching_RepeatedCall_AllocatesNothing()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<RepeatedMatchWorld>();
            SpawnArena<RepeatedMatchWorld>();
            var totals = new int[1];
            var handle = SumPositionsQuery<RepeatedMatchWorld>(totals);
            handle.Complete();
            var calls = 1;

            Assert.AreEqual(0, Allocations.LeastOf(() => handle = SumPositionsQuery<RepeatedMatchWorld>(totals), afterEach: () =>
            {
                handle.Complete();
                calls++;
            }));
            Assert.AreEqual(calls * (1 + 2 + 10), totals[0]);
        }

        [TestMethod]
        public void ScheduleMatching_ArchetypeGainsEntitiesBetweenCalls_RunsOverIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<GainedArchetypeWorld>();
            global::StarEcs.Ecs.Spawn<GainedArchetypeWorld, GameShip>().Commit().Get<LibraryPosition>().X = 1;
            SumPositionsQuery<GainedArchetypeWorld>(new int[1]).Complete();
            global::StarEcs.Ecs.Spawn<GainedArchetypeWorld, GameWall>().Commit().Get<LibraryPosition>().X = 10;

            var totals = new int[1];
            SumPositionsQuery<GainedArchetypeWorld>(totals).Complete();

            Assert.AreEqual(1 + 10, totals[0]);
        }

        [TestMethod]
        public void ScheduleMatching_ArchetypeGrowsPastItsBatchesBetweenCalls_RunsOverTheNewBatches()
        {
            const int ships = 5_000;
            using var world = global::StarEcs.Ecs.CreateWorld<GrownArchetypeWorld>();
            SpawnArena<GrownArchetypeWorld>();
            SumPositionsQuery<GrownArchetypeWorld>(new int[1]).Complete();
            for (var index = 0; index < ships; index++)
            {
                global::StarEcs.Ecs.Spawn<GrownArchetypeWorld, GameShip>().Commit().Get<LibraryPosition>().X = 1;
            }

            var totals = new int[1];
            SumPositionsQuery<GrownArchetypeWorld>(totals).Complete();

            Assert.AreEqual(1 + 2 + 10 + ships, totals[0]);
        }

        [TestMethod]
        public void ScheduleMatching_NewWorldLifetime_RunsOverItsEntities()
        {
            using (global::StarEcs.Ecs.CreateWorld<RecreatedWorld>())
            {
                SpawnArena<RecreatedWorld>();
                SumPositionsQuery<RecreatedWorld>(new int[1]).Complete();
            }

            using var world = global::StarEcs.Ecs.CreateWorld<RecreatedWorld>();
            global::StarEcs.Ecs.Spawn<RecreatedWorld, GameWall>().Commit().Get<LibraryPosition>().X = 10;

            var totals = new int[1];
            SumPositionsQuery<RecreatedWorld>(totals).Complete();

            Assert.AreEqual(10, totals[0]);
        }

        [Query]
        private static void SumPositions<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query, Without(typeof(GameHealth))]
        private static void SumUnhealthyPositions<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        [Query]
        private static void Collect<TWorld>(Entity<TWorld> entity, in ModShield shield, ConcurrentBag<object> entities) where TWorld : struct, IWorld => entities.Add(entity);

        [Query, Without(typeof(UnusedComponent))]
        private static void UnusedWithout<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        private readonly struct MatchWorld : IWorld;

        private readonly struct WithoutWorld : IWorld;

        private readonly struct EntityWorld : IWorld;

        private readonly struct EmptyWorld : IWorld;

        private readonly struct UnusedWithoutWorld : IWorld;

        private readonly struct RepeatedMatchWorld : IWorld;

        private readonly struct GainedArchetypeWorld : IWorld;

        private readonly struct GrownArchetypeWorld : IWorld;

        private readonly struct RecreatedWorld : IWorld;
    }

    [TestClass]
    public partial class ScheduleNamed
    {
        [TestMethod]
        public void ScheduleNamed_SeveralArchetypes_RunsOverExactlyThose()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<NamedWorld>();
            SpawnArena<NamedWorld>();
            global::StarEcs.Ecs.Spawn<NamedWorld, UnnamedShielded>().Commit().Get<ModShield>().Strength = 100;

            var totals = new int[1];
            SumShieldsQuery<NamedWorld>(totals).Complete();

            Assert.AreEqual(5 + 6 + 7, totals[0]);
        }

        [TestMethod]
        public void ScheduleNamed_ArchetypeOutsideTheSchema_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<StrayWorld>();

            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => SumStrayQuery<StrayWorld>(new int[1]));
            Assert.Contains(nameof(LibraryStray), failure.Message);
            Assert.Contains("not in the StarEcs schema", failure.Message);
        }

        [TestMethod]
        public void ScheduleNamed_RepeatedCall_AllocatesNothing()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<RepeatedNamedWorld>();
            SpawnArena<RepeatedNamedWorld>();
            var totals = new int[1];
            var handle = SumShieldsQuery<RepeatedNamedWorld>(totals);
            handle.Complete();
            var calls = 1;

            Assert.AreEqual(0, Allocations.LeastOf(() => handle = SumShieldsQuery<RepeatedNamedWorld>(totals), afterEach: () =>
            {
                handle.Complete();
                calls++;
            }));
            Assert.AreEqual(calls * (5 + 6 + 7), totals[0]);
        }

        [Query(typeof(GameShip), typeof(GameWall))]
        private static void SumShields<TWorld>(in ModShield shield, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], shield.Strength);

        [Query(typeof(GameShip), typeof(LibraryStray))]
        private static void SumStray<TWorld>(in LibraryPosition position, int[] totals) where TWorld : struct, IWorld => Interlocked.Add(ref totals[0], position.X);

        private readonly struct NamedWorld : IWorld;

        private readonly struct StrayWorld : IWorld;

        private readonly struct RepeatedNamedWorld : IWorld;
    }

    /// <summary>Two ships at x 1 and 2 with shields 5 and 6, and one wall at x 10 with shield 7.</summary>
    private static void SpawnArena<TWorld>() where TWorld : struct, IWorld
    {
        var first = global::StarEcs.Ecs.Spawn<TWorld, GameShip>().Commit();
        first.Get<LibraryPosition>().X = 1;
        first.Get<ModShield>().Strength = 5;
        var second = global::StarEcs.Ecs.Spawn<TWorld, GameShip>().Commit();
        second.Get<LibraryPosition>().X = 2;
        second.Get<ModShield>().Strength = 6;
        var wall = global::StarEcs.Ecs.Spawn<TWorld, GameWall>().Commit();
        wall.Get<LibraryPosition>().X = 10;
        wall.Get<ModShield>().Strength = 7;
    }
}

/// <summary>An archetype with the component of a query that names its archetypes, and not among those it names.</summary>
[WithComponent(typeof(ModShield))]
public struct UnnamedShielded : IArchetype;

/// <summary>A component that no archetype has, for a [Without] that names nothing in the schema.</summary>
[Component]
public struct UnusedComponent;
