using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs.Jobs;

[TestClass]
public sealed class JobHandleTests
{
    private readonly struct ImmediateWorld : IWorld;
    private readonly struct MultipleRangeWorld : IWorld;
    private readonly struct LastRangeWorld : IWorld;
    private readonly struct HelpingWorld : IWorld;
    private readonly struct RetainedFailureWorld : IWorld;
    private readonly struct ConsumedWorld : IWorld;
    private readonly struct ConcurrentCompletionWorld : IWorld;
    private readonly struct AbandonedWorld : IWorld;
    private readonly struct FailingDisposeWorld : IWorld;
    private readonly struct DrainRaceWorld : IWorld;
    private readonly struct InactiveWorld : IWorld;
    private readonly struct FailureRetentionWorld : IWorld;
    private readonly struct GenerationWorld : IWorld;
    private readonly struct RangeFailureWorld : IWorld;
    private readonly struct AggregateFailureWorld : IWorld;
    private readonly struct ObservedFailureWorld : IWorld;
    private readonly struct PendingFailureWorld : IWorld;
    private readonly struct DisposalWaitWorld : IWorld;
    private readonly struct DisposalFailureWorld : IWorld;
    private readonly struct MultipleDisposalFailureWorld : IWorld;
    private readonly struct OtherDisposalWorld : IWorld;
    private readonly struct OwnerPublicationWorld : IWorld;
    private readonly struct NonOwnerPublicationWorld : IWorld;
    private readonly struct BufferFailureWorld : IWorld;
    private readonly struct ReceiptFailureWorld : IWorld;
    private readonly struct DisposalAccessWorld : IWorld;

    [TestMethod]
    public void Job_handles_do_not_contain_managed_references()
    {
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<JobHandle>());
        Assert.AreEqual(sizeof(ulong), Unsafe.SizeOf<JobHandle>());
    }

    [TestMethod]
    [DoNotParallelize]
    public void Completing_a_job_invalidates_all_handle_copies()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ConsumedWorld>();
        var handle = Schedule(new CallbackJob<ConsumedWorld>((_, _) => { }), 0, 1);
        var copy = handle;
        var originalId = Unsafe.As<JobHandle, ulong>(ref handle);
        handle.Complete();

        var next = Schedule(new CallbackJob<ConsumedWorld>((_, _) => { }), 0, 1);
        try
        {
            var replacementId = Unsafe.As<JobHandle, ulong>(ref next);
            Assert.AreEqual((uint)originalId, (uint)replacementId, "The test must exercise the same reused slot.");
            Assert.AreNotEqual(originalId, replacementId);
            Assert.ThrowsExactly<ObjectDisposedException>(copy.Complete);
            Assert.ThrowsExactly<ObjectDisposedException>(() => _ = handle.IsCompleted);
        }
        finally
        {
            next.Complete();
        }
    }

    [TestMethod]
    public void Concurrent_completion_consumes_a_job_exactly_once()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ConcurrentCompletionWorld>();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var handle = Schedule(new CallbackJob<ConcurrentCompletionWorld>((_, _) =>
        {
            entered.Set();
            release.Wait();
        }), 0, 1);
        var completed = 0;
        var expired = 0;
        var failures = new ConcurrentQueue<Exception>();
        var waiters = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
        {
            try
            {
                handle.Complete();
                Interlocked.Increment(ref completed);
            }
            catch (ObjectDisposedException)
            {
                Interlocked.Increment(ref expired);
            }
            catch (Exception exception)
            {
                failures.Enqueue(exception);
            }
        })).ToArray();

        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
            foreach (var waiter in waiters)
            {
                waiter.Start();
            }

            Assert.IsTrue(SpinWait.SpinUntil(() => waiters.All(thread => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0), TimeSpan.FromSeconds(10)));
        }
        finally
        {
            release.Set();
            foreach (var waiter in waiters)
            {
                if ((waiter.ThreadState & ThreadState.Unstarted) == 0)
                {
                    Assert.IsTrue(waiter.Join(TimeSpan.FromSeconds(10)));
                }
            }
        }

        Assert.IsEmpty(failures);
        Assert.AreEqual(1, completed);
        Assert.AreEqual(7, expired);
    }

    [TestMethod]
    public void World_disposal_consumes_abandoned_job_handles()
    {
        var world = global::StarEcs.Ecs.CreateWorld<AbandonedWorld>();
        var handle = Schedule(new CallbackJob<AbandonedWorld>((_, _) => { }), 0, 1);
        world.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(handle.Complete);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = handle.IsCompleted);
    }

    [TestMethod]
    public void Failing_world_disposal_consumes_all_job_handles_before_throwing()
    {
        var world = global::StarEcs.Ecs.CreateWorld<FailingDisposeWorld>();
        using var release = new ManualResetEventSlim();
        var first = Schedule(new CallbackJob<FailingDisposeWorld>((_, _) =>
        {
            release.Wait();
            throw new TestJobException(1);
        }), 0, 1);
        var second = Schedule(new CallbackJob<FailingDisposeWorld>((_, _) =>
        {
            release.Wait();
            throw new TestJobException(2);
        }), 0, 1);
        release.Set();
        var failure = Assert.ThrowsExactly<AggregateException>(world.Dispose);
        Assert.HasCount(2, failure.InnerExceptions);
        Assert.ThrowsExactly<ObjectDisposedException>(first.Complete);
        Assert.ThrowsExactly<ObjectDisposedException>(second.Complete);
        Assert.ThrowsExactly<ObjectDisposedException>(world.Dispose);
    }

    [TestMethod]
    public void World_completion_can_race_with_explicit_completion()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<DrainRaceWorld>();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var consumersStarted = new CountdownEvent(2);
        var handle = Schedule(new CallbackJob<DrainRaceWorld>((_, _) =>
        {
            entered.Set();
            release.Wait();
        }), 0, 1);
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
        var consumer = Task.Run(() =>
        {
            consumersStarted.Signal();
            try
            {
                handle.Complete();
            }
            catch (ObjectDisposedException)
            {
                // World completion is allowed to consume this handle first.
            }
        });
        var drain = Task.Run(() =>
        {
            consumersStarted.Signal();
            WorldState<DrainRaceWorld>.CompleteJobsAndThrowFailures();
        });
        try
        {
            Assert.IsTrue(consumersStarted.Wait(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            release.Set();
            Assert.IsTrue(Task.WaitAll([consumer, drain], TimeSpan.FromSeconds(10)));
        }

        Assert.ThrowsExactly<ObjectDisposedException>(handle.Complete);
    }

    [TestMethod]
    public void Default_handle_is_completed_success_without_state()
    {
        var handle = default(JobHandle);

        Assert.IsTrue(handle.IsCompleted);
        handle.Complete();
    }

    [TestMethod]
    public void Scheduling_returns_while_a_range_is_blocked()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ImmediateWorld>();
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var state = new CallbackJob<ImmediateWorld>((_, _) =>
        {
            started.Set();
            release.Wait();
        });
        var scheduled = false;
        var handle = default(JobHandle);

        try
        {
            handle = Schedule(state, 0, 1);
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
        var state = new CallbackJob<MultipleRangeWorld>((start, end) =>
        {
            Interlocked.Increment(ref rangeCalls);
            for (var index = start; index < end; index++)
            {
                Interlocked.Increment(ref visits[index]);
            }
        });

        var handle = Schedule(state, 0, itemCount);
        handle.Complete();

        Assert.IsGreaterThan(1, rangeCalls);
        foreach (var visitsForItem in visits)
        {
            Assert.AreEqual(1, visitsForItem);
        }
    }

    [TestMethod]
    public void Job_completes_only_after_the_last_range_finishes()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<LastRangeWorld>();
        using var blockedRangeStarted = new ManualResetEventSlim(false);
        using var releaseBlockedRange = new ManualResetEventSlim(false);
        var state = new CallbackJob<LastRangeWorld>((start, _) =>
        {
            if (start == 0)
            {
                blockedRangeStarted.Set();
                releaseBlockedRange.Wait();
            }
        });
        var scheduled = false;
        var handle = default(JobHandle);

        try
        {
            handle = Schedule(state, 0, 4_096);
            scheduled = true;
            Assert.IsTrue(blockedRangeStarted.Wait(TimeSpan.FromSeconds(10)), "The blocked range never started.");
            Assert.IsFalse(handle.IsCompleted);
            releaseBlockedRange.Set();
            handle.Complete();
            scheduled = false;
        }
        finally
        {
            releaseBlockedRange.Set();
            if (scheduled)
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
        var workerCount = Scheduler.Engine.WorkerCount;
        using var workersBlocked = new CountdownEvent(workerCount);
        using var releaseWorkers = new ManualResetEventSlim(false);
        var blocker = new CallbackJob<HelpingWorld>((_, _) =>
        {
            workersBlocked.Signal();
            releaseWorkers.Wait();
        });
        var blockerHandle = Schedule(blocker, 0, workerCount);

        try
        {
            Assert.IsTrue(workersBlocked.Wait(TimeSpan.FromSeconds(10)), "The scheduler workers did not all reach the blocking job.");
            var completingThread = Environment.CurrentManagedThreadId;
            var executionThread = 0;
            var target = new CallbackJob<HelpingWorld>((_, _) => executionThread = Environment.CurrentManagedThreadId);
            var targetHandle = Schedule(target, 0, 1);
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
    public void Failing_completion_releases_the_job_and_invalidates_copies()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<RetainedFailureWorld>();
        var expected = new TestJobException(7);
        var state = new CallbackJob<RetainedFailureWorld>((_, _) => throw expected);
        var firstHandle = Schedule(state, 0, 1);
        var copiedHandle = firstHandle;

        var first = Assert.ThrowsExactly<AggregateException>(firstHandle.Complete);
        Assert.ThrowsExactly<ObjectDisposedException>(copiedHandle.Complete);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = copiedHandle.IsCompleted);
        Assert.AreSame(expected, first.InnerExceptions.Single());
    }

    [TestMethod]
    public void A_throwing_range_stops_while_other_ranges_finish()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<RangeFailureWorld>();
        const int itemCount = 4_096;
        var processed = new ConcurrentDictionary<int, byte>();
        var failedRangeEnd = 0;
        var state = new CallbackJob<RangeFailureWorld>((start, end) =>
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
        var handle = Schedule(state, 0, itemCount);

        Assert.ThrowsExactly<AggregateException>(handle.Complete);
        var skippedEnd = Volatile.Read(ref failedRangeEnd);
        Assert.IsGreaterThan(1, skippedEnd);
        Assert.IsFalse(processed.ContainsKey(1));
        Assert.IsTrue(processed.ContainsKey(itemCount - 1));
    }

    [TestMethod]
    public void Failures_from_several_ranges_are_aggregated()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<AggregateFailureWorld>();
        var state = new CallbackJob<AggregateFailureWorld>((start, _) => throw new TestJobException(start));
        var handle = Schedule(state, 0, 4_096);

        var exception = Assert.ThrowsExactly<AggregateException>(handle.Complete);
        Assert.IsGreaterThan(1, exception.InnerExceptions.Count);
    }

    [TestMethod]
    public void Observing_a_failed_handle_removes_the_world_failure()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ObservedFailureWorld>();
        var state = new CallbackJob<ObservedFailureWorld>((_, _) => throw new TestJobException(0));
        var handle = Schedule(state, 0, 1);

        Assert.ThrowsExactly<AggregateException>(handle.Complete);
        var entity = global::StarEcs.Ecs.Spawn<ObservedFailureWorld, StorageArchetype>();
        Assert.IsTrue(entity.IsAlive);
    }

    [TestMethod]
    public void Next_world_operation_surfaces_an_unobserved_failure_once()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PendingFailureWorld>();
        var state = new CallbackJob<PendingFailureWorld>((_, _) => throw new TestJobException(0));
        var handle = Schedule(state, 0, 1);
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
        var handle = Schedule(new CallbackJob<BufferFailureWorld>((_, _) => throw expected), 0, 1);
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
        var handle = Schedule(new CallbackJob<ReceiptFailureWorld>((_, _) => throw expected), 0, 1);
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
        var handle = Schedule(new CallbackJob<DisposalAccessWorld>((_, _) =>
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
            Assert.ThrowsExactly<ObjectDisposedException>(handle.Complete);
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
        var state = new CallbackJob<DisposalWaitWorld>((_, _) =>
        {
            started.Set();
            release.Wait();
        });
        var handle = Schedule(state, 0, 1);

        var consumed = false;
        try
        {
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10)), "The blocked world job never started.");
            WorldState<OtherDisposalWorld>.CompleteJobsAndThrowFailures();
            Assert.IsFalse(handle.IsCompleted);
            release.Set();
            WorldState<DisposalWaitWorld>.CompleteJobsAndThrowFailures();
            consumed = true;
            Assert.ThrowsExactly<ObjectDisposedException>(() => _ = handle.IsCompleted);
        }
        finally
        {
            release.Set();
            if (!consumed)
            {
                handle.Complete();
            }
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public void Exhausted_generations_retire_the_slot_instead_of_reusing_an_old_id()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<GenerationWorld>();
        var index = SlotPool<JobRecord>.Rent();
        SlotPool<JobRecord>.Get(index).Generation = uint.MaxValue - 1;
        SlotPool<JobRecord>.Return(index);

        var final = Schedule(new CallbackJob<GenerationWorld>((_, _) => { }), 0, 1);
        var finalId = Unsafe.As<JobHandle, ulong>(ref final);
        Assert.AreEqual((uint)(index + 1), (uint)finalId);
        Assert.AreEqual(uint.MaxValue, (uint)(finalId >> 32));
        final.Complete();

        var next = Schedule(new CallbackJob<GenerationWorld>((_, _) => { }), 0, 1);
        try
        {
            var nextId = Unsafe.As<JobHandle, ulong>(ref next);
            Assert.AreNotEqual((uint)finalId, (uint)nextId);
            Assert.ThrowsExactly<ObjectDisposedException>(final.Complete);
        }
        finally
        {
            next.Complete();
        }
    }

    [TestMethod]
    public void Rejected_registration_releases_the_callback_payload()
    {
        var target = ScheduleWithInactiveWorld();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.IsFalse(target.IsAlive, "A rejected job retained its callback payload.");
    }

    [TestMethod]
    public void Consumed_failure_releases_its_exception_references()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<FailureRetentionWorld>();
        var failure = ScheduleAndConsumeFailure();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.IsFalse(failure.IsAlive, "A returned slot retained its job exception.");
    }

    [TestMethod]
    public void World_completion_surfaces_an_unobserved_failure()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<DisposalFailureWorld>();
        var state = new CallbackJob<DisposalFailureWorld>((_, _) => throw new TestJobException(0));
        var handle = Schedule(state, 0, 1);
        Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing job never completed.");

        Assert.ThrowsExactly<AggregateException>(WorldState<DisposalFailureWorld>.CompleteJobsAndThrowFailures);
        Assert.ThrowsExactly<ObjectDisposedException>(handle.Complete);
    }

    [TestMethod]
    public void World_completion_surfaces_every_unobserved_job_failure()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<MultipleDisposalFailureWorld>();
        using var firstStarted = new ManualResetEventSlim(false);
        using var releaseFirst = new ManualResetEventSlim(false);
        var firstFailure = new TestJobException(1);
        var secondFailure = new TestJobException(2);
        var firstState = new CallbackJob<MultipleDisposalFailureWorld>((_, _) =>
        {
            firstStarted.Set();
            releaseFirst.Wait();
            throw firstFailure;
        });
        var secondState = new CallbackJob<MultipleDisposalFailureWorld>((_, _) => throw secondFailure);
        var firstHandle = Schedule(firstState, 0, 1);
        Assert.IsTrue(firstStarted.Wait(TimeSpan.FromSeconds(10)), "The first failing job never started.");
        var secondHandle = Schedule(secondState, 0, 1);
        releaseFirst.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => firstHandle.IsCompleted && secondHandle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing jobs never completed.");

        var exception = Assert.ThrowsExactly<AggregateException>(WorldState<MultipleDisposalFailureWorld>.CompleteJobsAndThrowFailures);
        Assert.ThrowsExactly<ObjectDisposedException>(firstHandle.Complete);
        Assert.ThrowsExactly<ObjectDisposedException>(secondHandle.Complete);
        CollectionAssert.AreEquivalent(new Exception[] { firstFailure, secondFailure }, exception.InnerExceptions.ToArray());
    }

    [TestMethod]
    public void Owner_thread_can_publish_a_job()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<OwnerPublicationWorld>();
        var calls = 0;
        var state = new CallbackJob<OwnerPublicationWorld>((_, _) => Interlocked.Increment(ref calls));

        var handle = EcsTestHost.RunOnOwner(() => Schedule(state, 0, 1));
        handle.Complete();

        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void Non_owner_thread_can_publish_a_job()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<NonOwnerPublicationWorld>();
        var calls = 0;
        var state = new CallbackJob<NonOwnerPublicationWorld>((_, _) => Interlocked.Increment(ref calls));

        var handle = Schedule(state, 0, 1);
        handle.Complete();

        Assert.AreEqual(1, calls);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ScheduleWithInactiveWorld()
    {
        var target = new object();
        var weak = new WeakReference(target);
        var job = new CallbackJob<InactiveWorld>((_, _) => GC.KeepAlive(target));
        Assert.ThrowsExactly<InvalidOperationException>(() => Schedule(job, 0, 1));
        return weak;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ScheduleAndConsumeFailure()
    {
        var expected = new TestJobException(1);
        var weak = new WeakReference(expected);
        var handle = Schedule(new CallbackJob<FailureRetentionWorld>((_, _) => throw expected), 0, 1);
        Assert.ThrowsExactly<AggregateException>(handle.Complete);
        return weak;
    }

    private static JobHandle Schedule<TWorld>(CallbackJob<TWorld> job, int start, int end) where TWorld : struct, IWorld =>
        Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, job, start, end);

    private readonly struct CallbackJob<TWorld> : IRangeJob where TWorld : struct, IWorld
    {
        private readonly Action<int, int> _callback;

        internal CallbackJob(Action<int, int> callback)
        {
            _callback = callback;
        }

        public void ExecuteRange(int start, int end) => _callback(start, end);
    }

    private sealed class TestJobException(int rangeStart) : Exception($"Range {rangeStart} failed.");
}
