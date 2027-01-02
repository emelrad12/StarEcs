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
    private readonly struct FailingDisposeWorld : IWorld;
    private readonly struct DrainRaceWorld : IWorld;
    private readonly struct ClosedGroupWorld : IWorld;
    private readonly struct FailureRetentionWorld : IWorld;
    private readonly struct GenerationWorld : IWorld;
    private readonly struct RangeFailureWorld : IWorld;
    private readonly struct PendingFailureWorld : IWorld;
    private readonly struct UntrackedCommitFailureWorld : IWorld;
    private readonly struct TrackedCommitFailureWorld : IWorld;
    private readonly struct DisposalWaitWorld : IWorld;
    private readonly struct MultipleDisposalFailureWorld : IWorld;
    private readonly struct OtherDisposalWorld : IWorld;
    private readonly struct OwnerPublicationWorld : IWorld;
    private readonly struct BufferFailureWorld : IWorld;
    private readonly struct ReceiptFailureWorld : IWorld;
    private readonly struct DisposalAccessWorld : IWorld;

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
        entered.Wait(TestContext.CancellationToken);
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
            consumersStarted.Wait(TestContext.CancellationToken);
        }
        finally
        {
            release.Set();
            Task.WaitAll([consumer, drain], TestContext.CancellationToken);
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
            blockedRangeStarted.Wait(TestContext.CancellationToken);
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
        // The first index past the throwing chunk, which the same range would run next.
        Assert.IsFalse(processed.ContainsKey(skippedEnd));
        Assert.IsTrue(processed.ContainsKey(itemCount - 1));
    }

    [TestMethod]
    public void Next_world_operation_surfaces_an_unobserved_failure_once()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<PendingFailureWorld>();
        var state = new CallbackJob<PendingFailureWorld>((_, _) => throw new TestJobException(0));
        var handle = Schedule(state, 0, 1);
        SpinWait.SpinUntil(() => handle.IsCompleted);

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
        SpinWait.SpinUntil(() => handle.IsCompleted);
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
        SpinWait.SpinUntil(() => handle.IsCompleted);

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
        SpinWait.SpinUntil(() => handle.IsCompleted);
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
        var finishedBeforeDisposal = false;
        var jobs = WorldState<DisposalAccessWorld>.Jobs;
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
                finishedBeforeDisposal = handle.IsCompleted;
            }
            catch (Exception exception)
            {
                disposalFailure = exception;
            }
        });

        started.Wait(TestContext.CancellationToken);
        disposalThread.Start();
        try
        {
            jobs.WaitUntilClosed();
            // Time for a disposal that does not wait to return. On a busy computer it may not be enough, and then such a mistake goes unnoticed, but nothing fails without one.
            Assert.IsFalse(disposalThread.Join(TimeSpan.FromMilliseconds(50)), "Disposal did not wait for its outstanding job.");
            Assert.IsFalse(handle.IsCompleted);
        }
        finally
        {
            release.Set();
            disposalThread.Join();
            handle.Complete();
        }

        Assert.IsNull(disposalFailure);
        Assert.IsTrue(finishedBeforeDisposal, "Disposal did not wait for its outstanding job.");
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
            started.Wait(TestContext.CancellationToken);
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
        var target = ScheduleIntoClosedGroup();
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
        firstStarted.Wait(TestContext.CancellationToken);
        var secondHandle = Schedule(secondState, 0, 1);
        releaseFirst.Set();
        SpinWait.SpinUntil(() => firstHandle.IsCompleted && secondHandle.IsCompleted);

        var exception = Assert.ThrowsExactly<AggregateException>(() => WorldState<MultipleDisposalFailureWorld>.Jobs.Complete());
        firstHandle.Complete();
        secondHandle.Complete();
        Assert.AreSequenceEqual(new Exception[] { firstFailure, secondFailure }, exception.InnerExceptions.ToArray(), SequenceOrder.InAnyOrder);
    }

    [TestMethod]
    public void Owner_thread_can_publish_a_job()
    {
        using var world = global::StarEcs.Ecs.CreateWorld<OwnerPublicationWorld>();
        // Enough indices that the job is cut into a range for every thread, which the owner publishes through its own queues.
        var runs = new int[4_096];
        var state = new CallbackJob<OwnerPublicationWorld>((start, end) =>
        {
            for (var index = start; index < end; index++) Interlocked.Increment(ref runs[index]);
        });

        var handle = EcsTestHost.RunOnOwner(() => Schedule(state, 0, runs.Length));
        handle.Complete();

        Assert.AreSequenceEqual(Enumerable.Repeat(1, runs.Length), runs);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ScheduleIntoClosedGroup()
    {
        var target = new object();
        var weak = new WeakReference(target);
        var job = new CallbackJob<ClosedGroupWorld>((_, _) => GC.KeepAlive(target));
        var group = Scheduler.CreateJobGroup();
        group.CompleteAndClose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => Scheduler.ScheduleRange(group, job, 0, 1));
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
