using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs.Jobs;

[TestClass]
public sealed class PermissionTests
{
    private readonly struct PermissionWorld;

    [TestMethod]
    public void Many_readers_may_share_a_gate()
    {
        var gate = new PermissionGate();

        Assert.AreEqual(0, gate.TryEnterRead());
        Assert.AreEqual(1, gate.TryEnterRead());

        gate.ExitRead();
        gate.ExitRead();
        Assert.AreEqual(0, gate.TryEnterWrite());
        gate.ExitWrite();
    }

    [TestMethod]
    public void Reader_conflicts_with_a_writer_until_release()
    {
        var gate = new PermissionGate();
        Assert.AreEqual(0, gate.TryEnterWrite());

        Assert.AreEqual(-1, gate.TryEnterRead());

        gate.ExitWrite();
        Assert.AreEqual(0, gate.TryEnterRead());
        gate.ExitRead();
    }

    [TestMethod]
    public void Writer_conflicts_with_readers_until_release()
    {
        var gate = new PermissionGate();
        Assert.AreEqual(0, gate.TryEnterRead());
        Assert.AreEqual(1, gate.TryEnterRead());

        Assert.AreEqual(2, gate.TryEnterWrite());

        gate.ExitRead();
        Assert.AreEqual(1, gate.TryEnterWrite());
        gate.ExitRead();
        Assert.AreEqual(0, gate.TryEnterWrite());
        gate.ExitWrite();
    }

    [TestMethod]
    public void Writer_conflicts_with_another_writer_until_release()
    {
        var gate = new PermissionGate();
        Assert.AreEqual(0, gate.TryEnterWrite());
        Assert.AreEqual(-1, gate.TryEnterWrite());

        gate.ExitWrite();
        Assert.AreEqual(0, gate.TryEnterWrite());
        gate.ExitWrite();
    }

    [TestMethod]
    public void Composite_acquisition_releases_earlier_gates_after_a_conflict()
    {
        var first = new PermissionGate();
        var blocked = new PermissionGate();
        var last = new PermissionGate();
        Assert.AreEqual(0, blocked.TryEnterWrite());
        var requests = new[]
        {
            PermissionRequest.Read<PermissionWorld, StorageArchetype, ScalarComponent>(first),
            PermissionRequest.Read<PermissionWorld, StorageArchetype, ManagedReferenceComponent>(blocked),
            PermissionRequest.Write<PermissionWorld, StorageArchetype, ScalarComponent>(last),
        };

        try
        {
            Assert.ThrowsExactly<EcsPermissionException>(() => PermissionSet.Acquire(requests));
            Assert.AreEqual(0, first.TryEnterWrite());
            first.ExitWrite();
            Assert.AreEqual(0, last.TryEnterWrite());
            last.ExitWrite();
        }
        finally
        {
            blocked.ExitWrite();
        }
    }

    [TestMethod]
    public void Permission_exception_reports_the_failed_request()
    {
        var gate = new PermissionGate();
        Assert.AreEqual(0, gate.TryEnterRead());
        var request = PermissionRequest.Write<PermissionWorld, StorageArchetype, ScalarComponent>(gate);

        try
        {
            var exception = Assert.ThrowsExactly<EcsPermissionException>(() => PermissionSet.Acquire([request]));
            Assert.AreEqual(typeof(PermissionWorld), exception.WorldType);
            Assert.AreEqual(typeof(StorageArchetype), exception.ArchetypeType);
            Assert.AreEqual(typeof(ScalarComponent), exception.ComponentType);
            Assert.AreEqual(EcsPermissionAccess.Write, exception.RequestedAccess);
            Assert.AreEqual(1, exception.ObservedState);
        }
        finally
        {
            gate.ExitRead();
        }
    }

    [TestMethod]
    public void Structural_permission_exception_has_no_component_type()
    {
        var gate = new PermissionGate();
        Assert.AreEqual(0, gate.TryEnterWrite());
        var request = PermissionRequest.StructuralRead<PermissionWorld, StorageArchetype>(gate);

        try
        {
            var exception = Assert.ThrowsExactly<EcsPermissionException>(() => PermissionSet.Acquire([request]));
            Assert.IsNull(exception.ComponentType);
            Assert.AreEqual(EcsPermissionAccess.Read, exception.RequestedAccess);
            Assert.AreEqual(-1, exception.ObservedState);
        }
        finally
        {
            gate.ExitWrite();
        }
    }
}

[TestClass]
public sealed class JobHandleTests
{
    private readonly struct ImmediateWorld;
    private readonly struct MultipleRangeWorld;
    private readonly struct PermissionReleaseWorld;
    private readonly struct HelpingWorld;
    private readonly struct AsyncWorld;
    private readonly struct AsyncObservationWorld;
    private readonly struct RetainedFailureWorld;
    private readonly struct RangeFailureWorld;
    private readonly struct AggregateFailureWorld;
    private readonly struct ObservedFailureWorld;
    private readonly struct PendingFailureWorld;
    private readonly struct DisposalWaitWorld;
    private readonly struct DisposalFailureWorld;
    private readonly struct MultipleDisposalFailureWorld;
    private readonly struct OtherDisposalWorld;
    private readonly struct OwnerPublicationWorld;
    private readonly struct NonOwnerPublicationWorld;
    private readonly struct BufferFailureWorld;
    private readonly struct ReceiptFailureWorld;
    private readonly struct DisposalAccessWorld;

    [TestMethod]
    public void Default_handle_is_completed_success_without_state()
    {
        var handle = default(JobHandle);

        Assert.IsTrue(handle.IsCompleted);
        handle.Complete();
        Assert.IsTrue(handle.Async().IsCompletedSuccessfully);
    }

    [TestMethod]
    public void Scheduling_returns_while_a_range_is_blocked()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ImmediateWorld>();
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var state = new CallbackJobState<ImmediateWorld>((_, _) =>
        {
            started.Set();
            release.Wait();
        });
        var scheduled = false;
        var handle = default(JobHandle);

        try
        {
            handle = JobScheduler.Schedule(state, 0, 1);
            scheduled = true;
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10)), "The scheduled range never started.");
            Assert.IsFalse(handle.IsCompleted);
        }
        finally
        {
            release.Set();
            if (scheduled)
            {
                handle.Complete();
            }
        }
    }

    [TestMethod]
    public void One_job_completes_all_of_its_published_ranges()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<MultipleRangeWorld>();
        const int itemCount = 4_096;
        var visits = new int[itemCount];
        var rangeCalls = 0;
        var state = new CallbackJobState<MultipleRangeWorld>((start, end) =>
        {
            Interlocked.Increment(ref rangeCalls);
            for (var index = start; index < end; index++)
            {
                Interlocked.Increment(ref visits[index]);
            }
        });

        var handle = JobScheduler.Schedule(state, 0, itemCount, stealPollInterval: 1);
        handle.Complete();

        Assert.IsGreaterThan(1, rangeCalls);
        Assert.IsTrue(handle.IsCompleted);
        foreach (var visitsForItem in visits)
        {
            Assert.AreEqual(1, visitsForItem);
        }
    }

    [TestMethod]
    public void Permission_is_released_only_after_the_last_range_finishes()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PermissionReleaseWorld>();
        using var blockedRangeStarted = new ManualResetEventSlim(false);
        using var releaseBlockedRange = new ManualResetEventSlim(false);
        var gate = new PermissionGate();
        Assert.AreEqual(0, gate.TryEnterWrite());
        var permissions = new[] { PermissionRequest.Write<PermissionReleaseWorld, StorageArchetype, ScalarComponent>(gate) };
        var state = new CallbackJobState<PermissionReleaseWorld>((start, _) =>
        {
            if (start == 0)
            {
                blockedRangeStarted.Set();
                releaseBlockedRange.Wait();
            }
        }, permissions);
        var scheduled = false;
        var handle = default(JobHandle);

        try
        {
            handle = JobScheduler.Schedule(state, 0, 4_096);
            scheduled = true;
            Assert.IsTrue(blockedRangeStarted.Wait(TimeSpan.FromSeconds(10)), "The blocked range never started.");
            Assert.AreEqual(-1, gate.TryEnterWrite());
            releaseBlockedRange.Set();
            handle.Complete();
            Assert.AreEqual(0, gate.TryEnterWrite());
            gate.ExitWrite();
        }
        finally
        {
            releaseBlockedRange.Set();
            if (scheduled && !handle.IsCompleted)
            {
                handle.Complete();
            }
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void Complete_executes_work_from_the_global_concurrent_queue()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<HelpingWorld>();
        var workerCount = ProgramState.Scheduler.WorkerCount;
        using var workersBlocked = new CountdownEvent(workerCount);
        using var releaseWorkers = new ManualResetEventSlim(false);
        var blocker = new CallbackJobState<HelpingWorld>((_, _) =>
        {
            workersBlocked.Signal();
            releaseWorkers.Wait();
        });
        var blockerHandle = JobScheduler.Schedule(blocker, 0, workerCount, stealPollInterval: int.MaxValue);

        try
        {
            Assert.IsTrue(workersBlocked.Wait(TimeSpan.FromSeconds(10)), "The scheduler workers did not all reach the blocking job.");
            var completingThread = Environment.CurrentManagedThreadId;
            var executionThread = 0;
            var target = new CallbackJobState<HelpingWorld>((_, _) => executionThread = Environment.CurrentManagedThreadId);
            var targetHandle = JobScheduler.Schedule(target, 0, 1);
            targetHandle.Complete();
            Assert.AreEqual(completingThread, executionThread);
        }
        finally
        {
            releaseWorkers.Set();
            blockerHandle.Complete();
        }
    }

    [TestMethod]
    public void Async_completion_state_is_created_lazily_and_shared()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<AsyncWorld>();
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var state = new CallbackJobState<AsyncWorld>((_, _) =>
        {
            started.Set();
            release.Wait();
        });
        var handle = JobScheduler.Schedule(state, 0, 1);

        try
        {
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10)), "The asynchronous job never started.");
            Assert.IsFalse(state.HasAsyncCompletion);
            var first = handle.Async().AsTask();
            var second = handle.Async().AsTask();
            Assert.IsTrue(state.HasAsyncCompletion);
            Assert.AreSame(first, second);
            release.Set();
            first.GetAwaiter().GetResult();
            Assert.AreSame(first, handle.Async().AsTask());
        }
        finally
        {
            release.Set();
            handle.Complete();
        }
    }

    [TestMethod]
    public void Async_transfers_failure_observation_from_the_world_to_the_shared_task()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<AsyncObservationWorld>();
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var expected = new TestJobException(3);
        var state = new CallbackJobState<AsyncObservationWorld>((_, _) =>
        {
            started.Set();
            release.Wait();
            throw expected;
        });
        var handle = JobScheduler.Schedule(state, 0, 1);

        try
        {
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10)), "The asynchronous job never started.");
            var completion = handle.Async().AsTask();
            release.Set();
            Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)), "The asynchronous job never completed.");

            var entity = global::StarEcs.Ecs.Spawn<AsyncObservationWorld, StorageArchetype>();
            Assert.IsTrue(entity.IsAlive);
            var exception = Assert.ThrowsExactly<AggregateException>(() => completion.GetAwaiter().GetResult());
            Assert.AreSame(expected, exception.InnerExceptions.Single());
        }
        finally
        {
            release.Set();
            Assert.ThrowsExactly<AggregateException>(handle.Complete);
        }
    }

    [TestMethod]
    public void Copied_handles_repeat_the_same_retained_failure()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<RetainedFailureWorld>();
        var expected = new TestJobException(7);
        var state = new CallbackJobState<RetainedFailureWorld>((_, _) => throw expected);
        var firstHandle = JobScheduler.Schedule(state, 0, 1);
        var copiedHandle = firstHandle;

        var first = Assert.ThrowsExactly<AggregateException>(firstHandle.Complete);
        var second = Assert.ThrowsExactly<AggregateException>(copiedHandle.Complete);
        var third = Assert.ThrowsExactly<AggregateException>(() => copiedHandle.Async().AsTask().GetAwaiter().GetResult());
        Assert.AreSame(first, second);
        Assert.AreSame(first, third);
        Assert.AreSame(expected, first.InnerExceptions.Single());
    }

    [TestMethod]
    public void A_throwing_range_stops_while_other_ranges_finish()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<RangeFailureWorld>();
        const int itemCount = 4_096;
        var processed = new ConcurrentDictionary<int, byte>();
        var failedRangeEnd = 0;
        var state = new CallbackJobState<RangeFailureWorld>((start, end) =>
        {
            if (start == 0)
            {
                Volatile.Write(ref failedRangeEnd, end);
                throw new TestJobException(start);
            }

            for (var index = start; index < end; index++)
            {
                processed.TryAdd(index, 0);
            }
        });
        var handle = JobScheduler.Schedule(state, 0, itemCount, stealPollInterval: int.MaxValue);

        Assert.ThrowsExactly<AggregateException>(handle.Complete);
        var skippedEnd = Volatile.Read(ref failedRangeEnd);
        Assert.IsGreaterThan(1, skippedEnd);
        Assert.IsFalse(processed.ContainsKey(1));
        Assert.IsTrue(processed.ContainsKey(skippedEnd));
        Assert.IsTrue(processed.ContainsKey(itemCount - 1));
    }

    [TestMethod]
    public void Failures_from_several_ranges_are_aggregated()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<AggregateFailureWorld>();
        var state = new CallbackJobState<AggregateFailureWorld>((start, _) => throw new TestJobException(start));
        var handle = JobScheduler.Schedule(state, 0, 4_096, stealPollInterval: int.MaxValue);

        var exception = Assert.ThrowsExactly<AggregateException>(handle.Complete);
        Assert.IsGreaterThan(1, exception.InnerExceptions.Count);
    }

    [TestMethod]
    public void Observing_a_failed_handle_removes_the_world_failure()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ObservedFailureWorld>();
        var state = new CallbackJobState<ObservedFailureWorld>((_, _) => throw new TestJobException(0));
        var handle = JobScheduler.Schedule(state, 0, 1);

        Assert.ThrowsExactly<AggregateException>(handle.Complete);
        var entity = global::StarEcs.Ecs.Spawn<ObservedFailureWorld, StorageArchetype>();
        Assert.IsTrue(entity.IsAlive);
    }

    [TestMethod]
    public void Next_world_operation_surfaces_an_unobserved_failure_once()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PendingFailureWorld>();
        var state = new CallbackJobState<PendingFailureWorld>((_, _) => throw new TestJobException(0));
        var handle = JobScheduler.Schedule(state, 0, 1);
        Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing job never completed.");

        Assert.ThrowsExactly<AggregateException>(() => global::StarEcs.Ecs.Spawn<PendingFailureWorld, StorageArchetype>());
        Assert.ThrowsExactly<AggregateException>(handle.Complete);
        var entity = global::StarEcs.Ecs.Spawn<PendingFailureWorld, StorageArchetype>();
        Assert.IsTrue(entity.IsAlive);
    }

    [TestMethod]
    public void Creating_a_buffer_surfaces_an_unobserved_failure()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<BufferFailureWorld>();
        var expected = new TestJobException(0);
        var handle = JobScheduler.Schedule(new CallbackJobState<BufferFailureWorld>((_, _) => throw expected), 0, 1);
        Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)));
        try
        {
            var failure = Assert.ThrowsExactly<AggregateException>(() =>
            {
                using var buffer = global::StarEcs.Ecs.CreateBuffer<BufferFailureWorld>();
            });
            Assert.AreSame(expected, failure.InnerExceptions.Single());
            using var retry = global::StarEcs.Ecs.CreateBuffer<BufferFailureWorld>();
        }
        finally
        {
            Assert.ThrowsExactly<AggregateException>(handle.Complete);
        }
    }

    [TestMethod]
    public void Resolving_a_receipt_surfaces_an_unobserved_failure_without_consuming_the_result()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ReceiptFailureWorld>();
        global::StarEcs.Ecs.SpawnBuffered<ReceiptFailureWorld, StorageArchetype>(out var pending);
        global::StarEcs.Ecs.Replay<ReceiptFailureWorld>();
        var expected = new TestJobException(0);
        var handle = JobScheduler.Schedule(new CallbackJobState<ReceiptFailureWorld>((_, _) => throw expected), 0, 1);
        Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)));
        try
        {
            var failure = Assert.ThrowsExactly<AggregateException>(() => pending.Resolve());
            Assert.AreSame(expected, failure.InnerExceptions.Single());
            Assert.IsTrue(pending.Resolve().IsAlive);
        }
        finally
        {
            Assert.ThrowsExactly<AggregateException>(handle.Complete);
        }
    }

    [TestMethod]
    public void World_disposal_keeps_existing_jobs_world_access_valid_until_they_finish()
    {
        var world = global::StarEcs.Ecs.CreateWorld<DisposalAccessWorld>();
        var entity = global::StarEcs.Ecs.Spawn<DisposalAccessWorld, StorageArchetype>();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Exception? callbackFailure = null;
        Exception? disposalFailure = null;
        var handle = JobScheduler.Schedule(new CallbackJobState<DisposalAccessWorld>((_, _) =>
        {
            started.Set();
            release.Wait();
            try
            {
                Assert.IsTrue(entity.IsAlive);
            }
            catch (Exception exception)
            {
                callbackFailure = exception;
            }
        }), 0, 1);
        var disposalThread = new Thread(() =>
        {
            try
            {
                world.Dispose();
            }
            catch (Exception exception)
            {
                disposalFailure = exception;
            }
        });

        Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10)));
        disposalThread.Start();
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => (disposalThread.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(10)), "Disposal did not wait for its outstanding job.");
            Assert.IsFalse(handle.IsCompleted);
        }
        finally
        {
            release.Set();
            Assert.IsTrue(disposalThread.Join(TimeSpan.FromSeconds(10)));
            handle.Complete();
        }

        Assert.IsNull(disposalFailure);
        Assert.IsNull(callbackFailure, callbackFailure?.ToString());
    }

    [TestMethod]
    public void World_completion_waits_only_for_jobs_from_that_world()
    {
        using var blockedWorld = global::StarEcs.Ecs.CreateWorld<DisposalWaitWorld>();
        using var otherWorld = global::StarEcs.Ecs.CreateWorld<OtherDisposalWorld>();
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var state = new CallbackJobState<DisposalWaitWorld>((_, _) =>
        {
            started.Set();
            release.Wait();
        });
        var handle = JobScheduler.Schedule(state, 0, 1);

        try
        {
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10)), "The blocked world job never started.");
            WorldState<OtherDisposalWorld>.CompleteJobsAndThrowFailures();
            Assert.IsFalse(handle.IsCompleted);
            release.Set();
            WorldState<DisposalWaitWorld>.CompleteJobsAndThrowFailures();
            Assert.IsTrue(handle.IsCompleted);
        }
        finally
        {
            release.Set();
            if (!handle.IsCompleted)
            {
                handle.Complete();
            }
        }
    }

    [TestMethod]
    public void World_completion_surfaces_an_unobserved_failure()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<DisposalFailureWorld>();
        var state = new CallbackJobState<DisposalFailureWorld>((_, _) => throw new TestJobException(0));
        var handle = JobScheduler.Schedule(state, 0, 1);
        Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing job never completed.");

        Assert.ThrowsExactly<AggregateException>(WorldState<DisposalFailureWorld>.CompleteJobsAndThrowFailures);
        Assert.ThrowsExactly<AggregateException>(handle.Complete);
    }

    [TestMethod]
    public void World_completion_surfaces_every_unobserved_job_failure()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<MultipleDisposalFailureWorld>();
        using var firstStarted = new ManualResetEventSlim(false);
        using var releaseFirst = new ManualResetEventSlim(false);
        var firstFailure = new TestJobException(1);
        var secondFailure = new TestJobException(2);
        var firstState = new CallbackJobState<MultipleDisposalFailureWorld>((_, _) =>
        {
            firstStarted.Set();
            releaseFirst.Wait();
            throw firstFailure;
        });
        var secondState = new CallbackJobState<MultipleDisposalFailureWorld>((_, _) => throw secondFailure);
        var firstHandle = JobScheduler.Schedule(firstState, 0, 1);
        Assert.IsTrue(firstStarted.Wait(TimeSpan.FromSeconds(10)), "The first failing job never started.");
        var secondHandle = JobScheduler.Schedule(secondState, 0, 1);
        releaseFirst.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => firstHandle.IsCompleted && secondHandle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing jobs never completed.");

        var exception = Assert.ThrowsExactly<AggregateException>(WorldState<MultipleDisposalFailureWorld>.CompleteJobsAndThrowFailures);
        Assert.ThrowsExactly<AggregateException>(firstHandle.Complete);
        Assert.ThrowsExactly<AggregateException>(secondHandle.Complete);
        CollectionAssert.AreEquivalent(new Exception[] { firstFailure, secondFailure }, exception.InnerExceptions.ToArray());
    }

    [TestMethod]
    public void Owner_thread_can_publish_a_job()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<OwnerPublicationWorld>();
        var calls = 0;
        var state = new CallbackJobState<OwnerPublicationWorld>((_, _) => Interlocked.Increment(ref calls));

        var handle = EcsTestHost.RunOnOwner(() => JobScheduler.Schedule(state, 0, 1));
        handle.Complete();

        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void Non_owner_thread_can_publish_a_job()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<NonOwnerPublicationWorld>();
        var calls = 0;
        var state = new CallbackJobState<NonOwnerPublicationWorld>((_, _) => Interlocked.Increment(ref calls));

        var handle = JobScheduler.Schedule(state, 0, 1);
        handle.Complete();

        Assert.AreEqual(1, calls);
    }

    private sealed class CallbackJobState<TWorld> : JobState<TWorld>
    {
        private readonly Action<int, int> _callback;

        internal CallbackJobState(Action<int, int> callback, PermissionRequest[]? permissions = null)
            : base(permissions ?? [])
        {
            _callback = callback;
        }

        protected override void ExecuteRange(int start, int end) => _callback(start, end);
    }

    private sealed class TestJobException(int rangeStart) : Exception($"Range {rangeStart} failed.");
}
