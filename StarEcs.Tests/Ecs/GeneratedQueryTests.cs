using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs.GeneratedQuery;

[TestClass]
public sealed class GeneratedQueryTests
{
    private readonly struct DenseWorld;
    private readonly struct SparseWorld;
    private readonly struct ReaderWorld;
    private readonly struct WriterConflictWorld;
    private readonly struct DisjointWriterWorld;
    private readonly struct StructuralConflictWorld;
    private readonly struct EmptyWorld;
    private readonly struct ManagedWorld;
    private readonly struct InstanceWorld;
    private readonly struct FailureWorld;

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
            var entity = global::StarEcs.Ecs.Spawn<DenseWorld, EntityWithQueryComponents>();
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
            var entity = global::StarEcs.Ecs.Spawn<SparseWorld, EntityWithQueryComponents>();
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
    public void Read_queries_can_hold_the_same_component_permission_together()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ReaderWorld>();
        global::StarEcs.Ecs.Spawn<ReaderWorld, EntityWithQueryComponents>();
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
            Assert.IsTrue(firstEntered.Wait(TimeSpan.FromSeconds(10)), "The first reader never entered its callback.");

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
        using var world = global::StarEcs.Ecs.CreateWorld<WriterConflictWorld>();
        global::StarEcs.Ecs.Spawn<WriterConflictWorld, EntityWithQueryComponents>();
        using var writerEntered = new CountdownEvent(1);
        using var writerRelease = new ManualResetEventSlim(false);
        using var readerEntered = new CountdownEvent(1);
        using var secondWriterEntered = new CountdownEvent(1);
        var writer = default(JobHandle);
        var unexpectedReader = default(JobHandle);
        var unexpectedWriter = default(JobHandle);
        var writerScheduled = false;
        var unexpectedReaderScheduled = false;
        var unexpectedWriterScheduled = false;

        try
        {
            writer = StaticQuerySystem.HoldFirstWriteQuery<WriterConflictWorld>(writerEntered, writerRelease);
            writerScheduled = true;
            Assert.IsTrue(writerEntered.Wait(TimeSpan.FromSeconds(10)), "The writer never entered its callback.");

            unexpectedReader = StaticQuerySystem.HoldFirstReadQuery<WriterConflictWorld>(readerEntered, writerRelease);
            unexpectedReaderScheduled = true;
            unexpectedWriter = StaticQuerySystem.HoldFirstWriteQuery<WriterConflictWorld>(secondWriterEntered, writerRelease);
            unexpectedWriterScheduled = true;
            Assert.IsFalse(writer.IsCompleted);
        }
        finally
        {
            writerRelease.Set();
            if (unexpectedReaderScheduled)
            {
                unexpectedReader.Complete();
            }

            if (unexpectedWriterScheduled)
            {
                unexpectedWriter.Complete();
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
        global::StarEcs.Ecs.Spawn<DisjointWriterWorld, EntityWithQueryComponents>();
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
            Assert.IsTrue(firstEntered.Wait(TimeSpan.FromSeconds(10)), "The first writer never entered its callback.");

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
        using var world = global::StarEcs.Ecs.CreateWorld<StructuralConflictWorld>();
        var entity = global::StarEcs.Ecs.Spawn<StructuralConflictWorld, EntityWithQueryComponents>();
        using var buffer = global::StarEcs.Ecs.CreateBuffer<StructuralConflictWorld>();
        using var entered = new CountdownEvent(1);
        using var release = new ManualResetEventSlim(false);
        var handle = default(JobHandle);
        var scheduled = false;

        try
        {
            handle = StaticQuerySystem.HoldFirstReadQuery<StructuralConflictWorld>(entered, release);
            scheduled = true;
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "The query never entered its callback.");

            // The callback is parked and does not access component storage while the caller mutates it.
            if (buffered)
            {
                buffer.Destroy(entity);
                buffer.Spawn<EntityWithQueryComponents>();
                buffer.Replay();
            }
            else
            {
                global::StarEcs.Ecs.Destroy(entity);
                global::StarEcs.Ecs.Spawn<StructuralConflictWorld, EntityWithQueryComponents>();
            }

            Assert.IsFalse(entity.IsAlive);
            Assert.AreEqual(1, ArchetypeState<StructuralConflictWorld, EntityWithQueryComponents>.ActiveCount);
        }
        finally
        {
            release.Set();
            if (scheduled)
            {
                handle.Complete();
            }

            // Drain any commands retained by the old permission rejection so the red test cleans up.
            buffer.Replay();
        }
    }

    [TestMethod]
    public void Empty_query_returns_default_without_touching_component_permissions()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<EmptyWorld>();
        using var entered = new CountdownEvent(1);
        using var release = new ManualResetEventSlim(false);
        var componentPermission = ComponentArray<EmptyWorld, EntityWithQueryComponents, FirstQueryComponent>.Permission;
        var structuralPermission = ArchetypeState<EmptyWorld, EntityWithQueryComponents>.StructuralPermission;
        Assert.AreEqual(0, componentPermission.TryEnterWrite());

        try
        {
            var handle = StaticQuerySystem.HoldFirstReadQuery<EmptyWorld>(entered, release);
            Assert.AreEqual(default(JobHandle), handle);
            Assert.AreEqual(1L, entered.CurrentCount);
            Assert.AreEqual(0, structuralPermission.TryEnterWrite(), "The empty query retained structural permission.");
            structuralPermission.ExitWrite();
        }
        finally
        {
            componentPermission.ExitWrite();
        }
    }

    [TestMethod]
    public void Managed_reference_component_supports_read_and_write_queries()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ManagedWorld>();
        var entity = global::StarEcs.Ecs.Spawn<ManagedWorld, EntityWithQueryComponents>();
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
        var entity = global::StarEcs.Ecs.Spawn<InstanceWorld, EntityWithQueryComponents>();
        using var entered = new CountdownEvent(1);
        using var release = new ManualResetEventSlim(false);
        var scheduled = ScheduleInstanceQuery(entered, release);

        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "The instance query never entered its callback.");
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

        var target = scheduled.Target.Target as InstanceQuerySystem;
        Assert.IsNotNull(target);
        Assert.AreEqual(1, target.Calls);
        Assert.AreEqual(1, entity.Get<FirstQueryComponent>().Value);
    }

    [TestMethod]
    public void Callback_failure_is_retained_by_the_handle_and_surfaced_by_the_world()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<FailureWorld>();
        for (var id = 0; id < 2; id++)
        {
            var entity = global::StarEcs.Ecs.Spawn<FailureWorld, EntityWithQueryComponents>();
            entity.Get<FirstQueryComponent>().Id = id;
        }

        var handle = StaticQuerySystem.ThrowWhenIdMatchesQuery<FailureWorld>(1);
        var observed = false;
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing query never completed.");

            AggregateException? worldFailure = null;
            try
            {
                global::StarEcs.Ecs.Spawn<FailureWorld, EntityWithQueryComponents>();
            }
            catch (AggregateException exception)
            {
                worldFailure = exception;
            }

            var handleFailure = Assert.ThrowsExactly<AggregateException>(handle.Complete);
            observed = true;
            Assert.IsNotNull(worldFailure);
            Assert.IsInstanceOfType<QueryCallbackException>(worldFailure.InnerExceptions.Single());
            Assert.AreSame(worldFailure.InnerExceptions.Single(), handleFailure.InnerExceptions.Single());
            Assert.IsTrue(global::StarEcs.Ecs.Spawn<FailureWorld, EntityWithQueryComponents>().IsAlive);
        }
        finally
        {
            if (!observed)
            {
                handle.Complete();
            }
        }
    }

    private static ScheduledInstanceQuery ScheduleInstanceQuery(CountdownEvent entered, ManualResetEventSlim release)
    {
        var target = new InstanceQuerySystem(entered, release);
        var handle = target.HoldQuery<InstanceWorld>();
        return new(handle, new WeakReference(target));
    }

    private readonly record struct ScheduledInstanceQuery(JobHandle Handle, WeakReference Target);
}
