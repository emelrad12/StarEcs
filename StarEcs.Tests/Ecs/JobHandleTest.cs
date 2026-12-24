using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Scheduling;
using StarEcs.TestSupport;
using StarEcs.Tests.Ecs.Storage;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class JobHandleTest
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
    private readonly struct UntrackedCommitFailureWorld : IWorld;
    private readonly struct TrackedCommitFailureWorld : IWorld;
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
    public void Completing_a_job_completes_all_handle_copies()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ConsumedWorld>();
        var handle = Schedule(new CallbackJob<ConsumedWorld>((_, _) => { }), 0, 1);
        var copy = handle;
        handle.Complete();

        copy.Complete();
        handle.Complete();
        Assert.IsTrue(copy.IsCompleted);
        Assert.IsTrue(handle.IsCompleted);
    }

    [TestMethod]
    public void Concurrent_completion_returns_on_every_thread()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ConcurrentCompletionWorld>();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var waiting = new CountdownEvent(8);
        var handle = ScheduleOnWorker<ConcurrentCompletionWorld>(() =>
        {
            entered.Set();
            release.Wait(TestContext.CancellationToken);
        });
        var completed = 0;
        var failures = new ConcurrentQueue<Exception>();
        var waiters = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
        {
            try
            {
                waiting.Signal();
                handle.Complete();
                Interlocked.Increment(ref completed);
            }
            catch (Exception exception)
            {
                failures.Enqueue(exception);
            }
        })).ToArray();

        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
            foreach (var waiter in waiters)
            {
                waiter.Start();
            }

            Assert.IsTrue(waiting.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
            Assert.IsFalse(handle.IsCompleted);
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
        Assert.AreEqual(8, completed);
    }

    [TestMethod]
    public void World_disposal_completes_abandoned_job_handles()
    {
        var world = global::StarEcs.Ecs.CreateWorld<AbandonedWorld>();
        var handle = Schedule(new CallbackJob<AbandonedWorld>((_, _) => { }), 0, 1);
        world.Dispose();

        handle.Complete();
        Assert.IsTrue(handle.IsCompleted);
    }

    [TestMethod]
    public void Failing_world_disposal_reports_each_failure_once_and_completes_the_handles()
    {
        using var world = OffPathWorld.Create<FailingDisposeWorld>();
        using var release = new ManualResetEventSlim();
        var first = ScheduleOnWorker<FailingDisposeWorld>(() =>
        {
            release.Wait(TestContext.CancellationToken);
            throw new TestJobException(1);
        });
        var second = ScheduleOnWorker<FailingDisposeWorld>(() =>
        {
            release.Wait(TestContext.CancellationToken);
            throw new TestJobException(2);
        });
        release.Set();
        var failure = Assert.ThrowsExactly<AggregateException>(world.Lifetime.Dispose);
        Assert.HasCount(2, failure.InnerExceptions);
        first.Complete();
        second.Complete();
        Assert.ThrowsExactly<ObjectDisposedException>(world.Lifetime.Dispose);
    }

    [TestMethod]
    public void World_completion_can_race_with_explicit_completion()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<DrainRaceWorld>();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var consumersStarted = new CountdownEvent(2);
        var handle = ScheduleOnWorker<DrainRaceWorld>(() =>
        {
            entered.Set();
            release.Wait(TestContext.CancellationToken);
        });
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
        var consumer = Task.Run(() =>
        {
            consumersStarted.Signal();
            handle.Complete();
        }, TestContext.CancellationToken);
        var drain = Task.Run(() =>
        {
            consumersStarted.Signal();
            WorldState<DrainRaceWorld>.Jobs.Complete();
        }, TestContext.CancellationToken);
        try
        {
            Assert.IsTrue(consumersStarted.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
        }
        finally
        {
            release.Set();
            Assert.IsTrue(Task.WaitAll([consumer, drain], TimeSpan.FromSeconds(10)));
        }

        handle.Complete();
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
        var scheduled = false;
        var handle = default(JobHandle);

        try
        {
            handle = ScheduleOnWorker<ImmediateWorld>(() =>
            {
                started.Set();
                release.Wait(TestContext.CancellationToken);
            });
            scheduled = true;
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The scheduled range never started.");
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
        // The calling thread runs the first range before scheduling returns, so the range that blocks is the last, which a worker runs.
        var state = new CallbackJob<LastRangeWorld>((_, end) =>
        {
            if (end == 4_096)
            {
                blockedRangeStarted.Set();
                releaseBlockedRange.Wait(TestContext.CancellationToken);
            }
        });
        var scheduled = false;
        var handle = default(JobHandle);

        try
        {
            handle = Schedule(state, 0, 4_096);
            scheduled = true;
            Assert.IsTrue(blockedRangeStarted.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The blocked range never started.");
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
    public void Complete_executes_unstarted_ranges_while_the_workers_are_busy()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<HelpingWorld>();
        var workerCount = Scheduler.Engine.WorkerCount;
        var schedulingThread = Environment.CurrentManagedThreadId;
        using var workersBlocked = new CountdownEvent(workerCount);
        using var releaseWorkers = new ManualResetEventSlim(false);
        // One range for the calling thread, which passes, and one for each worker, which blocks.
        var blocker = new CallbackJob<HelpingWorld>((_, _) =>
        {
            if (Environment.CurrentManagedThreadId == schedulingThread)
            {
                return;
            }

            workersBlocked.Signal();
            releaseWorkers.Wait(TestContext.CancellationToken);
        });
        var blockerHandle = Scheduler.ScheduleRange(WorldState<HelpingWorld>.Jobs, blocker, 0, workerCount + 1, JobWeightHint.Huge);

        try
        {
            Assert.IsTrue(workersBlocked.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The scheduler workers did not all reach the blocking job.");
            var completingThread = Environment.CurrentManagedThreadId;
            var executionThreads = new ConcurrentBag<int>();
            var target = new CallbackJob<HelpingWorld>((_, _) => executionThreads.Add(Environment.CurrentManagedThreadId));
            var targetHandle = Scheduler.ScheduleRange(WorldState<HelpingWorld>.Jobs, target, 0, 2, JobWeightHint.Huge);
            targetHandle.Complete();
            Assert.AreSequenceEqual(new[] { completingThread, completingThread }, executionThreads.ToArray());
        }
        finally
        {
            releaseWorkers.Set();
            blockerHandle.Complete();
        }
    }

    [TestMethod]
    public void Failing_completion_reports_the_failure_once_and_completes_copies()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<RetainedFailureWorld>();
        var expected = new TestJobException(7);
        var state = new CallbackJob<RetainedFailureWorld>((_, _) => throw expected);
        var firstHandle = Schedule(state, 0, 1);
        var copiedHandle = firstHandle;

        var first = Assert.ThrowsExactly<AggregateException>(firstHandle.Complete);
        copiedHandle.Complete();
        Assert.IsTrue(copiedHandle.IsCompleted);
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
        // Medium cuts the items into ranges of a few hundred, each run in steal-poll chunks of dozens: a Huge job over them
        // would poll after every item, leaving no item of the throwing chunk to skip.
        var handle = Schedule(state, 0, itemCount, JobWeightHint.Medium);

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
        var entity = global::StarEcs.Ecs.Spawn<ObservedFailureWorld, StorageArchetype>().Commit();
        Assert.IsTrue(entity.IsAlive);
    }

    [TestMethod]
    public void Next_world_operation_surfaces_an_unobserved_failure_once()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PendingFailureWorld>();
        var state = new CallbackJob<PendingFailureWorld>((_, _) => throw new TestJobException(0));
        var handle = Schedule(state, 0, 1);
        Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing job never completed.");

        Assert.ThrowsExactly<AggregateException>(() => global::StarEcs.Ecs.Spawn<PendingFailureWorld, StorageArchetype>().Commit());
        handle.Complete();
        var entity = global::StarEcs.Ecs.Spawn<PendingFailureWorld, StorageArchetype>().Commit();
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
            handle.Complete();
        }
    }

    [TestMethod]
    public void Untracked_buffered_commit_surfaces_an_unobserved_failure_and_leaves_the_spawn_open() => AssertCommitSurfacesFailure<UntrackedCommitFailureWorld>(tracked: false);

    [TestMethod]
    public void Tracked_buffered_commit_surfaces_an_unobserved_failure_and_leaves_the_spawn_open() => AssertCommitSurfacesFailure<TrackedCommitFailureWorld>(tracked: true);

    private static void AssertCommitSurfacesFailure<TWorld>(bool tracked) where TWorld : struct, IWorld
    {
        using var world = global::StarEcs.Ecs.CreateWorld<TWorld>();
        var expected = new TestJobException(0);
        var spawn = global::StarEcs.Ecs.SpawnBuffered<TWorld, StorageArchetype>();
        var handle = Schedule(new CallbackJob<TWorld>((_, _) => throw expected), 0, 1);
        Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing job never completed.");

        // A lambda cannot capture the spawn, a ref struct, so the exception is caught here.
        AggregateException? failure = null;
        try
        {
            if (tracked) spawn.Commit(out _);
            else spawn.Commit();
        }
        catch (AggregateException exception)
        {
            failure = exception;
        }

        // Committed after the first commit was refused, so the world can be disposed whatever the assertions find.
        if (failure is not null) spawn.Commit();
        global::StarEcs.Ecs.Replay<TWorld>();

        Assert.IsNotNull(failure, "The commit did not report the failed job.");
        Assert.AreSame(expected, failure.InnerExceptions.Single());
        Assert.AreEqual(1, ArchetypeState<TWorld, StorageArchetype>.ActiveCount);
    }

    [TestMethod]
    public void Resolving_a_receipt_surfaces_an_unobserved_failure_without_consuming_the_result()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<ReceiptFailureWorld>();
        global::StarEcs.Ecs.SpawnBuffered<ReceiptFailureWorld, StorageArchetype>().Commit(out var pending);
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
            handle.Complete();
        }
    }

    [TestMethod]
    public void World_disposal_keeps_existing_jobs_world_access_valid_until_they_finish()
    {
        var world = global::StarEcs.Ecs.CreateWorld<DisposalAccessWorld>();
        var entity = global::StarEcs.Ecs.Spawn<DisposalAccessWorld, StorageArchetype>().Commit();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Exception? callbackFailure = null;
        Exception? disposalFailure = null;
        var handle = ScheduleOnWorker<DisposalAccessWorld>(() =>
        {
            started.Set();
            release.Wait(TestContext.CancellationToken);
            try
            {
                Assert.IsTrue(entity.IsAlive);
            }
            catch (Exception exception)
            {
                callbackFailure = exception;
            }
        });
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

        Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
        disposalThread.Start();
        try
        {
            Assert.IsFalse(disposalThread.Join(TimeSpan.FromMilliseconds(50)), "Disposal did not wait for its outstanding job.");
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
        var handle = ScheduleOnWorker<DisposalWaitWorld>(() =>
        {
            started.Set();
            release.Wait(TestContext.CancellationToken);
        });

        var consumed = false;
        try
        {
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The blocked world job never started.");
            WorldState<OtherDisposalWorld>.Jobs.Complete();
            Assert.IsFalse(handle.IsCompleted);
            release.Set();
            WorldState<DisposalWaitWorld>.Jobs.Complete();
            consumed = true;
            Assert.IsTrue(handle.IsCompleted);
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
        var rented = new List<int>(SlotPool<JobRecord>.Capacity);
        while (SlotPool<JobRecord>.TryRent(out var free))
        {
            rented.Add(free);
        }

        var retiring = rented[^1];
        rented.RemoveAt(rented.Count - 1);
        try
        {
            SlotPool<JobRecord>.Get(retiring).Status = (ulong)(uint.MaxValue - 1) << 32;
            SlotPool<JobRecord>.Return(retiring);

            var final = Schedule(new CallbackJob<GenerationWorld>((_, _) => { }), 0, 1);
            var finalId = Unsafe.As<JobHandle, ulong>(ref final);
            Assert.AreEqual((uint)(retiring + 1), (uint)finalId);
            Assert.AreEqual(uint.MaxValue - 1, (uint)(finalId >> 32));
            final.Complete();
            WorldState<GenerationWorld>.Jobs.Complete();

            Assert.IsTrue(final.IsCompleted);
            Assert.IsFalse(SlotPool<JobRecord>.TryRent(out var reused), $"The retired slot {reused} was returned to the pool.");
        }
        finally
        {
            foreach (var index in rented)
            {
                SlotPool<JobRecord>.Return(index);
            }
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

        Assert.ThrowsExactly<AggregateException>(() => WorldState<DisposalFailureWorld>.Jobs.Complete());
        handle.Complete();
    }

    [TestMethod]
    public void World_completion_surfaces_every_unobserved_job_failure()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<MultipleDisposalFailureWorld>();
        using var firstStarted = new ManualResetEventSlim(false);
        using var releaseFirst = new ManualResetEventSlim(false);
        var firstFailure = new TestJobException(1);
        var secondFailure = new TestJobException(2);
        var secondState = new CallbackJob<MultipleDisposalFailureWorld>((_, _) => throw secondFailure);
        var firstHandle = ScheduleOnWorker<MultipleDisposalFailureWorld>(() =>
        {
            firstStarted.Set();
            releaseFirst.Wait(TestContext.CancellationToken);
            throw firstFailure;
        });
        Assert.IsTrue(firstStarted.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The first failing job never started.");
        var secondHandle = Schedule(secondState, 0, 1);
        releaseFirst.Set();
        Assert.IsTrue(SpinWait.SpinUntil(() => firstHandle.IsCompleted && secondHandle.IsCompleted, TimeSpan.FromSeconds(10)), "The failing jobs never completed.");

        var exception = Assert.ThrowsExactly<AggregateException>(() => WorldState<MultipleDisposalFailureWorld>.Jobs.Complete());
        firstHandle.Complete();
        secondHandle.Complete();
        Assert.AreSequenceEqual(new Exception[] { firstFailure, secondFailure }, exception.InnerExceptions.ToArray(), SequenceOrder.InAnyOrder);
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

    private static JobHandle Schedule<TWorld>(CallbackJob<TWorld> job, int start, int end, JobWeightHint weight = JobWeightHint.Huge) where TWorld : struct, IWorld =>
        Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, job, start, end, weight);

    /// <summary>
    /// Schedules <paramref name="callback"/> as a job of two indices with the Huge hint, so that it is cut into two ranges: the calling thread runs the one at index 0
    /// before scheduling returns, and the one at index 1, which alone runs the callback, is published to the workers.
    /// </summary>
    private static JobHandle ScheduleOnWorker<TWorld>(Action callback) where TWorld : struct, IWorld =>
        Scheduler.ScheduleRange(WorldState<TWorld>.Jobs, new CallbackJob<TWorld>((start, _) =>
        {
            if (start == 1)
            {
                callback();
            }
        }), 0, 2, JobWeightHint.Huge);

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

    public TestContext TestContext { get; set; }
}
