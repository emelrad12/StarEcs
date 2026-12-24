using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Tests.Ecs.GeneratedQuery;

namespace StarEcs.Tests.Ecs;

public partial class GeneratedQueryTest
{
    [TestClass]
    public sealed class Execution
    {
        private readonly struct DenseWorld : IWorld;
        private readonly struct SparseWorld : IWorld;
        private readonly struct ReaderWorld : IWorld;
        private readonly struct OverlappingQueryWorld : IWorld;
        private readonly struct DisjointWriterWorld : IWorld;
        private readonly struct CallerMutationWorld : IWorld;
        private readonly struct EmptyWorld : IWorld;
        private readonly struct ManagedWorld : IWorld;
        private readonly struct InstanceWorld : IWorld;
        private readonly struct FailureWorld : IWorld;

        [TestMethod]
        public void Dense_query_processes_each_live_entity_once_with_the_correct_handle()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DenseWorld>();
            const int count = 128;
            var entities = new Entity<DenseWorld, EntityWithQueryComponents>[count];
            var visits = new int[count];
            var slots = new int[count];
            var generations = new uint[count];

            for (var index = 0; index < count; index++)
            {
                var entity = global::StarEcs.Ecs.Spawn<DenseWorld, EntityWithQueryComponents>().Commit();
                entity.Get<FirstQueryComponent>() = new() { Id = index, Value = index };
                entity.Get<SecondQueryComponent>().Value = 3;
                entities[index] = entity;
            }

            var handle = StaticQuerySystem.VisitQuery<DenseWorld>(2, visits, slots, generations);
            handle.Complete();

            for (var index = 0; index < count; index++)
            {
                Assert.AreEqual(1, visits[index], $"Entity {index} was not visited exactly once.");
                Assert.AreEqual(entities[index].Slot, slots[index]);
                Assert.AreEqual(entities[index].Generation, generations[index]);
                Assert.AreEqual(index + 6, entities[index].Get<FirstQueryComponent>().Value);
            }
        }

        [TestMethod]
        public void Sparse_query_scans_holes_and_skips_dead_slots()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SparseWorld>();
            const int count = 12;
            var entities = new Entity<SparseWorld, EntityWithQueryComponents>[count];
            var visits = new int[count];
            var slots = new int[count];
            var generations = new uint[count];
            var destroyed = new[] { 2, 5, 9 };

            for (var index = 0; index < count; index++)
            {
                var entity = global::StarEcs.Ecs.Spawn<SparseWorld, EntityWithQueryComponents>().Commit();
                entity.Get<FirstQueryComponent>() = new() { Id = index };
                entity.Get<SecondQueryComponent>().Value = 1;
                entities[index] = entity;
            }

            foreach (var index in destroyed)
            {
                global::StarEcs.Ecs.Destroy(entities[index]);
            }

            var handle = StaticQuerySystem.VisitQuery<SparseWorld>(1, visits, slots, generations);
            handle.Complete();

            for (var index = 0; index < count; index++)
            {
                Assert.AreEqual(destroyed.Contains(index) ? 0 : 1, visits[index]);
            }
        }

        [TestMethod]
        public void Read_queries_can_run_together()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ReaderWorld>();
            SpawnAcrossTwoWords<ReaderWorld>();
            using var firstEntered = new CountdownEvent(1);
            using var secondEntered = new CountdownEvent(1);
            using var firstRelease = new ManualResetEventSlim(false);
            using var secondRelease = new ManualResetEventSlim(false);
            var first = default(JobHandle);
            var second = default(JobHandle);
            var firstScheduled = false;
            var secondScheduled = false;

            try
            {
                first = StaticQuerySystem.HoldFirstReadQuery<ReaderWorld>(firstEntered, firstRelease);
                firstScheduled = true;
                Assert.IsTrue(firstEntered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The first reader never entered its callback.");

                second = StaticQuerySystem.HoldFirstReadQuery<ReaderWorld>(secondEntered, secondRelease);
                secondScheduled = true;
            }
            finally
            {
                firstRelease.Set();
                secondRelease.Set();
                if (secondScheduled)
                {
                    second.Complete();
                }

                if (firstScheduled)
                {
                    first.Complete();
                }
            }

            Assert.AreEqual(0, secondEntered.CurrentCount);
        }

        [TestMethod]
        public void Caller_synchronized_queries_can_overlap_on_the_same_component()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<OverlappingQueryWorld>();
            SpawnAcrossTwoWords<OverlappingQueryWorld>();
            using var writerEntered = new CountdownEvent(1);
            using var writerRelease = new ManualResetEventSlim(false);
            using var readerEntered = new CountdownEvent(1);
            using var secondWriterEntered = new CountdownEvent(1);
            var writer = default(JobHandle);
            var reader = default(JobHandle);
            var secondWriter = default(JobHandle);
            var writerScheduled = false;
            var readerScheduled = false;
            var secondWriterScheduled = false;

            try
            {
                writer = StaticQuerySystem.HoldFirstWriteQuery<OverlappingQueryWorld>(writerEntered, writerRelease);
                writerScheduled = true;
                Assert.IsTrue(writerEntered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The writer never entered its callback.");

                reader = StaticQuerySystem.HoldFirstReadQuery<OverlappingQueryWorld>(readerEntered, writerRelease);
                readerScheduled = true;
                secondWriter = StaticQuerySystem.HoldFirstWriteQuery<OverlappingQueryWorld>(secondWriterEntered, writerRelease);
                secondWriterScheduled = true;
                Assert.IsFalse(writer.IsCompleted);
            }
            finally
            {
                writerRelease.Set();
                if (readerScheduled)
                {
                    reader.Complete();
                }

                if (secondWriterScheduled)
                {
                    secondWriter.Complete();
                }

                if (writerScheduled)
                {
                    writer.Complete();
                }
            }

            Assert.AreEqual(0, readerEntered.CurrentCount);
            Assert.AreEqual(0, secondWriterEntered.CurrentCount);
        }

        [TestMethod]
        public void Disjoint_component_writers_can_run_together()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DisjointWriterWorld>();
            SpawnAcrossTwoWords<DisjointWriterWorld>();
            using var firstEntered = new CountdownEvent(1);
            using var secondEntered = new CountdownEvent(1);
            using var release = new ManualResetEventSlim(false);
            var first = default(JobHandle);
            var second = default(JobHandle);
            var firstScheduled = false;
            var secondScheduled = false;

            try
            {
                first = StaticQuerySystem.HoldFirstWriteQuery<DisjointWriterWorld>(firstEntered, release);
                firstScheduled = true;
                Assert.IsTrue(firstEntered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The first writer never entered its callback.");

                second = StaticQuerySystem.HoldSecondWriteQuery<DisjointWriterWorld>(secondEntered, release);
                secondScheduled = true;
            }
            finally
            {
                release.Set();
                if (secondScheduled)
                {
                    second.Complete();
                }

                if (firstScheduled)
                {
                    first.Complete();
                }
            }

            Assert.AreEqual(0, secondEntered.CurrentCount);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        [DoNotParallelize]
        public void Caller_synchronized_structural_mutation_is_not_rejected_by_a_running_query(bool buffered)
        {
            using var world = global::StarEcs.Ecs.CreateWorld<CallerMutationWorld>();
            var entity = SpawnAcrossTwoWords<CallerMutationWorld>();
            using var buffer = global::StarEcs.Ecs.CreateBuffer<CallerMutationWorld>();
            using var entered = new CountdownEvent(1);
            using var release = new ManualResetEventSlim(false);
            var handle = default(JobHandle);
            var scheduled = false;

            try
            {
                handle = StaticQuerySystem.HoldFirstReadQuery<CallerMutationWorld>(entered, release);
                scheduled = true;
                Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The query never entered its callback.");

                // The callback is parked and does not access component storage while the caller mutates it.
                if (buffered)
                {
                    buffer.Destroy(entity);
                    buffer.Spawn<EntityWithQueryComponents>().Commit();
                    buffer.Replay();
                }
                else
                {
                    global::StarEcs.Ecs.Destroy(entity);
                    global::StarEcs.Ecs.Spawn<CallerMutationWorld, EntityWithQueryComponents>().Commit();
                }

                Assert.IsFalse(entity.IsAlive);
                Assert.AreEqual(TwoWords, ArchetypeState<CallerMutationWorld, EntityWithQueryComponents>.ActiveCount);
            }
            finally
            {
                release.Set();
                if (scheduled)
                {
                    handle.Complete();
                }

                // Drain retained commands after completion if replay failed.
                buffer.Replay();
            }
        }

        [TestMethod]
        public void Empty_query_returns_default_without_running_the_callback()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<EmptyWorld>();
            using var entered = new CountdownEvent(1);
            using var release = new ManualResetEventSlim(false);
            var handle = StaticQuerySystem.HoldFirstReadQuery<EmptyWorld>(entered, release);
            Assert.AreEqual(default(JobHandle), handle);
            Assert.AreEqual(1L, entered.CurrentCount);
        }

        [TestMethod]
        public void Managed_reference_component_supports_read_and_write_queries()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<ManagedWorld>();
            var entity = global::StarEcs.Ecs.Spawn<ManagedWorld, EntityWithQueryComponents>().Commit();
            entity.Get<ManagedQueryComponent>() = new() { Text = "value", Values = [3, 4] };

            StaticQuerySystem.ReadManagedQuery<ManagedWorld>().Complete();
            Assert.AreEqual(7, entity.Get<FirstQueryComponent>().Value);

            StaticQuerySystem.WriteManagedQuery<ManagedWorld>("-updated").Complete();
            Assert.AreEqual("value-updated", entity.Get<ManagedQueryComponent>().Text);
            Assert.AreEqual(4, entity.Get<ManagedQueryComponent>().Values![0]);
        }

        [TestMethod]
        public void Instance_query_retains_its_target_until_completion()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<InstanceWorld>();
            var entity = SpawnAcrossTwoWords<InstanceWorld>();
            using var entered = new CountdownEvent(1);
            using var release = new ManualResetEventSlim(false);
            var scheduled = ScheduleInstanceQuery(entered, release);

            try
            {
                Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The instance query never entered its callback.");
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Assert.IsTrue(scheduled.Target.IsAlive, "The instance target was collected before the job completed.");
            }
            finally
            {
                release.Set();
                scheduled.Handle.Complete();
            }

            Assert.AreEqual(1, entity.Get<FirstQueryComponent>().Value);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.IsFalse(scheduled.Target.IsAlive, "The consumed job retained its callback target.");
            GC.KeepAlive(scheduled.Handle);
        }

        [TestMethod]
        public void Callback_failure_is_surfaced_once_by_the_world_and_the_handle_then_completes()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<FailureWorld>();
            for (var id = 0; id < 2; id++)
            {
                var entity = global::StarEcs.Ecs.Spawn<FailureWorld, EntityWithQueryComponents>().Commit();
                entity.Get<FirstQueryComponent>().Id = id;
            }

            var handle = StaticQuerySystem.ThrowWhenIdMatchesQuery<FailureWorld>(1);
            Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing query never completed.");

            var worldFailure = Assert.ThrowsExactly<AggregateException>(() => global::StarEcs.Ecs.Spawn<FailureWorld, EntityWithQueryComponents>().Commit());
            Assert.IsInstanceOfType<QueryCallbackException>(worldFailure.InnerExceptions.Single());
            handle.Complete();
            Assert.IsTrue(handle.IsCompleted);
            Assert.IsTrue(global::StarEcs.Ecs.Spawn<FailureWorld, EntityWithQueryComponents>().Commit().IsAlive);
        }

        /// <summary>The entities the hold tests spawn, across two 64-entity words, so the last, where the hold queries wait, sits in a range a worker runs.</summary>
        private const int TwoWords = StaticQuerySystem.HeldSlot + 1;

        /// <summary>Spawns <see cref="TwoWords"/> entities and returns the first, at slot 0, which the calling thread visits before the query method returns.</summary>
        private static Entity<TWorld, EntityWithQueryComponents> SpawnAcrossTwoWords<TWorld>() where TWorld : struct, IWorld
        {
            var first = global::StarEcs.Ecs.Spawn<TWorld, EntityWithQueryComponents>().Commit();
            for (var count = 1; count < TwoWords; count++)
            {
                global::StarEcs.Ecs.Spawn<TWorld, EntityWithQueryComponents>().Commit();
            }

            return first;
        }

        private static ScheduledInstanceQuery ScheduleInstanceQuery(CountdownEvent entered, ManualResetEventSlim release)
        {
            var target = new InstanceQuerySystem(entered, release);
            var handle = target.HoldQuery<InstanceWorld>();
            return new(handle, new WeakReference(target));
        }

        private readonly record struct ScheduledInstanceQuery(JobHandle Handle, WeakReference Target);

        public TestContext TestContext { get; set; }
    }
}
