using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class WorldLifetimeTest
{
    /// <summary>World disposal. Each test disposes the lifetime itself; one that expects it to fail releases the world through <see cref="OffPathWorld"/>.</summary>
    [TestClass]
    public sealed class Dispose
    {
        [TestMethod]
        public void Dispose_LiveEntitiesWithDestructors_RunsEachOnce()
        {
            var world = global::StarEcs.Ecs.CreateWorld<LiveWorld>();
            var log = new DestroyLog();
            Destructors.Spawn(log.Record<LiveWorld>("first"));
            Destructors.Spawn(log.Record<LiveWorld>("second"));
            var dead = Destructors.Spawn(log.Record<LiveWorld>("dead"));
            global::StarEcs.Ecs.Destroy(dead);
            var callsBeforeDisposal = log.Calls.Length;

            world.Dispose();

            Assert.AreSequenceEqual(["first", "second"], log.Calls.Skip(callsBeforeDisposal).ToArray(), SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void Dispose_DestructorQueuesALiveEntity_RunsItsDestructorsOnce()
        {
            var world = global::StarEcs.Ecs.CreateWorld<QueueWorld>();
            var log = new DestroyLog();
            var queued = Destructors.Spawn(log.Record<QueueWorld>("queued"));
            Destructors.Spawn(log.Record("target", Destructors.Queue<QueueWorld>(queued)));

            world.Dispose();

            Assert.AreSequenceEqual(["target", "queued"], log.Calls, SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void Dispose_WhileDestructorsRun_EntitiesWithoutDestructorsStayAlive()
        {
            var world = global::StarEcs.Ecs.CreateWorld<PlainWorld>();
            var plain = global::StarEcs.Ecs.Spawn<PlainWorld, PlainArchetype>().Commit();
            var plainAlive = false;
            Destructors.Spawn<PlainWorld>((_, _) => plainAlive = plain.IsAlive);

            world.Dispose();

            Assert.IsTrue(plainAlive);
        }

        [TestMethod]
        public void Dispose_DestructorRecordsIntoABuffer_DropsTheRecord()
        {
            var world = global::StarEcs.Ecs.CreateWorld<RecordWorld>();
            var buffer = global::StarEcs.Ecs.CreateBuffer<RecordWorld>();
            var plain = global::StarEcs.Ecs.Spawn<RecordWorld, PlainArchetype>().Commit();
            var recorded = false;
            Destructors.Spawn<RecordWorld>((_, _) =>
            {
                buffer.Destroy(plain);
                recorded = true;
            });

            world.Dispose();

            Assert.IsTrue(recorded);
            buffer.Dispose();
        }

        [TestMethod]
        public void Dispose_OneDestructorThrows_PropagatesTheExceptionAndRunsNoFurtherDestructors()
        {
            using var world = OffPathWorld.Create<OneFailureWorld>();
            var log = new DestroyLog();
            Destructors.Spawn(Destructors.ThrowOnce<OneFailureWorld>());
            Destructors.Spawn(log.Record<OneFailureWorld>("after"));

            Assert.ThrowsExactly<DestructorFailure>(world.Lifetime.Dispose);

            Assert.IsEmpty(log.Calls);
        }

        [TestMethod]
        public void Dispose_SeveralDestructorsWouldThrow_ThrowsTheFirstAndRunsNoMore()
        {
            using var world = OffPathWorld.Create<ManyFailuresWorld>();
            var first = Destructors.ThrowOnce<ManyFailuresWorld>();
            var second = 0;
            Destructors.Spawn(first);
            Destructors.Spawn<ManyFailuresWorld>((_, _) =>
            {
                second++;
                throw new DestructorFailure();
            });

            Assert.ThrowsExactly<DestructorFailure>(world.Lifetime.Dispose);

            Assert.AreEqual(0, second);
        }

        [TestMethod]
        public void Dispose_DestructorSpawnsDirectly_Throws()
        {
            var world = global::StarEcs.Ecs.CreateWorld<SpawnGuardWorld>();
            var checkedGuard = false;
            Destructors.Spawn<SpawnGuardWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.Spawn<SpawnGuardWorld, PlainArchetype>().Commit());
                checkedGuard = true;
            });

            world.Dispose();

            Assert.IsTrue(checkedGuard);
        }

        [TestMethod]
        public void Dispose_InsideOneOfItsDestructors_ThrowsAndLeavesTheWorldDisposable()
        {
            var world = global::StarEcs.Ecs.CreateWorld<NestedWorld>();
            var checkedGuard = false;
            var entity = Destructors.Spawn<NestedWorld>((_, _) =>
            {
                Assert.ThrowsExactly<InvalidOperationException>(world.Dispose);
                checkedGuard = true;
            });

            global::StarEcs.Ecs.Destroy(entity);
            world.Dispose();

            Assert.IsTrue(checkedGuard);
            using var recreated = global::StarEcs.Ecs.CreateWorld<NestedWorld>();
        }

        [TestMethod]
        public void World_lifetime_second_dispose_throws()
        {
            var world = global::StarEcs.Ecs.CreateWorld<SecondDisposeWorld>();
            world.Dispose();
            var failure = Assert.ThrowsExactly<ObjectDisposedException>(world.Dispose);
            Assert.AreEqual(typeof(WorldLifetime<SecondDisposeWorld>).FullName, failure.ObjectName);
        }

        [TestMethod]
        public void Dispose_InFlightJobRecordsBufferedSpawnWhileDraining_ThrowsForPendingCommands()
        {
            using var world = OffPathWorld.Create<DrainBufferWorld>();
            var jobs = WorldState<DrainBufferWorld>.Jobs;
            var stateField = typeof(JobGroup).GetField("_state", BindingFlags.NonPublic | BindingFlags.Instance)!;
            using var workerEntered = new ManualResetEventSlim();
            using var allowWorkerToRecord = new ManualResetEventSlim();

            Scheduler.ScheduleRange(jobs, new CallbackRangeJob((start, _) =>
            {
                if (start == 1)
                {
                    workerEntered.Set();
                    allowWorkerToRecord.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
                    global::StarEcs.Ecs.SpawnBuffered<DrainBufferWorld, PlainArchetype>().Commit();
                }
            }), 0, 2, JobWeightHint.Huge);

            Assert.IsTrue(workerEntered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));

            var releaser = Task.Run(() =>
            {
                SpinWait.SpinUntil(() => (int)stateField.GetValue(jobs)! < 0, TimeSpan.FromSeconds(10));
                allowWorkerToRecord.Set();
            }, TestContext.CancellationToken);

            try
            {
                Assert.ThrowsExactly<InvalidOperationException>(world.Lifetime.Dispose);
            }
            finally
            {
                allowWorkerToRecord.Set();
                releaser.GetAwaiter().GetResult();
            }
        }

        private readonly struct CallbackRangeJob(Action<int, int> callback) : IRangeJob
        {
            public void ExecuteRange(int start, int end) => callback(start, end);
        }

        private readonly struct SecondDisposeWorld : IWorld;

        private readonly struct DrainBufferWorld : IWorld;

        private readonly struct LiveWorld : IWorld;

        private readonly struct NestedWorld : IWorld;

        private readonly struct QueueWorld : IWorld;

        private readonly struct PlainWorld : IWorld;

        private readonly struct RecordWorld : IWorld;

        private readonly struct OneFailureWorld : IWorld;

        private readonly struct ManyFailuresWorld : IWorld;

        private readonly struct SpawnGuardWorld : IWorld;

        public TestContext TestContext { get; set; }
    }

    [TestMethod]
    public void World_lifetime_token_is_sealed_and_has_no_finalizer()
    {
        Assert.IsTrue(typeof(WorldLifetime<ShapeWorld>).IsSealed);
        Assert.IsNull(typeof(WorldLifetime<ShapeWorld>).GetMethod("Finalize", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
    }

    private readonly struct ShapeWorld : IWorld;
}
