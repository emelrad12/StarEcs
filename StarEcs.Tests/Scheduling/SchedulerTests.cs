using StarEcs.Scheduling;
using ProductionScheduler = StarEcs.Scheduling.Scheduler;

namespace StarEcs.Tests.Scheduling;

[TestClass]
[DoNotParallelize]
public sealed unsafe class SchedulerTests
{
    private static void BlockUntilReleased(int start, int end, nint context)
    {
        var state = (int*)context;
        Interlocked.Increment(ref state[0]);
        while (Volatile.Read(ref state[1]) == 0)
        {
            Thread.Yield();
        }
    }

    private static void CountRange(int start, int end, nint context)
    {
        Interlocked.Add(ref *(int*)context, end - start);
    }

    private static void CaptureInlineExecution(int start, int end, nint context)
    {
        var state = (int*)context;
        state[0] += end - start;
        state[1] = Environment.CurrentManagedThreadId;
    }

    private static void ThrowForFirstTwoJobs(int start, int end, nint context)
    {
        if (start < 2)
        {
            throw new InvalidOperationException($"Expected fault {start}.");
        }

        Interlocked.Add(ref *(int*)context, end - start);
    }

    private static void BlockEveryRange(int start, int end, nint context)
    {
        var state = (int*)context;
        Interlocked.Increment(ref state[0]);
        Interlocked.Add(ref state[2], end - start);
        while (Volatile.Read(ref state[1]) == 0)
        {
            Thread.Yield();
        }
    }

    private static void RecordStealableRange(int start, int end, nint context)
    {
        var state = (int*)context;
        Interlocked.Increment(ref state[3]);
        for (var index = start; index < end; index++)
        {
            Interlocked.Increment(ref state[5 + index]);
        }

        if (start == 0)
        {
            Volatile.Write(ref state[0], 1);
            while (Volatile.Read(ref state[1]) == 0)
            {
                Thread.Yield();
            }
        }

        if (end == 16)
        {
            Volatile.Write(ref state[2], 1);
        }

        if ((start == 4 && end == 6) || (start == 6 && end == 8))
        {
            Volatile.Write(ref state[4], 1);
        }
    }

    [TestMethod]
    public void AtLeastOneFeatureMustBeEnabled()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new ProductionScheduler(SchedulerFeatures.None, workerCount: 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new ProductionScheduler((SchedulerFeatures)8, workerCount: 1));
    }

    [TestMethod]
    public void SingleThreadedCannotBeCombinedWithQueueModes()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new ProductionScheduler(SchedulerFeatures.SingleThreaded | SchedulerFeatures.Direct));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new ProductionScheduler(SchedulerFeatures.SingleThreaded | SchedulerFeatures.Concurrent));
    }

    [TestMethod]
    public void SingleThreadedExecutesInlineWithoutWorkers()
    {
        using var scheduler = new ProductionScheduler(SchedulerFeatures.SingleThreaded, workerCount: 8);
        var state = stackalloc int[2];
        var remainingJobs = 2;

        Assert.IsTrue(scheduler.TrySchedule(10, 13, &CaptureInlineExecution, (nint)state, &remainingJobs));
        Assert.AreEqual(3, state[0]);
        Assert.AreEqual(Environment.CurrentManagedThreadId, state[1]);
        Assert.AreEqual(1, remainingJobs);
        Assert.AreEqual(0, scheduler.WorkerCount);
        Assert.AreEqual(0, scheduler.DirectWorkerCount);
        Assert.AreEqual(0, scheduler.ConcurrentOnlyWorkerCount);

        Assert.IsTrue(scheduler.TrySchedule(13, 15, &CaptureInlineExecution, (nint)state, &remainingJobs));
        scheduler.Complete(&remainingJobs);

        Assert.AreEqual(5, state[0]);
        Assert.AreEqual(0, remainingJobs);
    }

    [TestMethod]
    public void SingleThreadedReportsCallbackFailuresFromComplete()
    {
        using var scheduler = new ProductionScheduler(SchedulerFeatures.SingleThreaded);
        var remainingJobs = 1;

        Assert.IsTrue(scheduler.TrySchedule(0, 1, &ThrowForFirstTwoJobs, 0, &remainingJobs));
        var remainingJobsAddress = (nint)(&remainingJobs);
        var exception = Assert.ThrowsExactly<AggregateException>(
            () => scheduler.Complete((int*)remainingJobsAddress));

        Assert.AreEqual(0, remainingJobs);
        Assert.HasCount(1, exception.InnerExceptions);
    }

    [TestMethod]
    public void JobStealPollIntervalMustBePositive()
    {
        using var scheduler = new ProductionScheduler(SchedulerFeatures.Concurrent, workerCount: 1);
        var executed = 0;
        var context = (nint)(&executed);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => scheduler.RunRange(0, 1, &CountRange, context, stealPollInterval: 0));
        Assert.AreEqual(0, executed);
    }

    [TestMethod]
    public void RunRangeStartsAtMostOneRangePerWorker()
    {
        using var scheduler = new ProductionScheduler(
            SchedulerFeatures.Concurrent,
            workerCount: 4);
        var state = stackalloc int[3];
        new Span<int>(state, 3).Clear();
        var stateAddress = (nint)state;
        Exception? producerFailure = null;
        var producer = new Thread(() =>
        {
            try
            {
                scheduler.RunRange(
                    0,
                    400,
                    &BlockEveryRange,
                    stateAddress,
                    stealPollInterval: int.MaxValue);
            }
            catch (Exception exception)
            {
                producerFailure = exception;
            }
        });

        producer.Start();
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(
                () => Volatile.Read(ref state[0]) == scheduler.WorkerCount,
                TimeSpan.FromSeconds(2)));
            Assert.AreEqual(scheduler.WorkerCount, Volatile.Read(ref state[0]));
        }
        finally
        {
            Volatile.Write(ref state[1], 1);
            Assert.IsTrue(producer.Join(TimeSpan.FromSeconds(10)));
        }

        Assert.IsNull(producerFailure);
        Assert.AreEqual(400, state[2]);
    }

    [TestMethod]
    public void RunRangePollsAtSuppliedIntervalAndDonatesRemainingTail()
    {
        using var scheduler = new ProductionScheduler(
            SchedulerFeatures.Concurrent,
            workerCount: 2);
        var state = stackalloc int[21];
        new Span<int>(state, 21).Clear();
        var stateAddress = (nint)state;
        Exception? producerFailure = null;
        var producer = new Thread(() =>
        {
            try
            {
                scheduler.RunRange(0, 16, &RecordStealableRange, stateAddress, stealPollInterval: 4);
            }
            catch (Exception exception)
            {
                producerFailure = exception;
            }
        });

        producer.Start();
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(
                () => Volatile.Read(ref state[0]) != 0 && Volatile.Read(ref state[2]) != 0,
                TimeSpan.FromSeconds(2)));
            Assert.IsTrue(SpinWait.SpinUntil(
                () => scheduler.IsWorkerWaiting(0) || scheduler.IsWorkerWaiting(1),
                TimeSpan.FromSeconds(2)));
        }
        finally
        {
            Volatile.Write(ref state[1], 1);
            Assert.IsTrue(producer.Join(TimeSpan.FromSeconds(10)));
        }

        Assert.IsNull(producerFailure);
        Assert.AreEqual(1, state[4], "The unfinished half-range was not donated.");
        for (var index = 0; index < 16; index++)
        {
            Assert.AreEqual(1, state[5 + index], $"Index {index} did not execute exactly once.");
        }
    }

    [TestMethod]
    public void RunRangeReportsFailuresAndCanRunAgain()
    {
        using var scheduler = new ProductionScheduler(
            SchedulerFeatures.Concurrent,
            workerCount: 2);
        var successfulRanges = 0;
        var successfulRangesAddress = (nint)(&successfulRanges);

        var exception = Assert.ThrowsExactly<AggregateException>(
            () => scheduler.RunRange(0, 4, &ThrowForFirstTwoJobs, successfulRangesAddress));

        Assert.HasCount(1, exception.InnerExceptions);
        Assert.AreEqual(2, successfulRanges);

        var executed = 0;
        scheduler.RunRange(0, 4, &CountRange, (nint)(&executed));
        Assert.AreEqual(4, executed);
    }

    [TestMethod]
    public void DirectMailboxUsesAlignedSlots()
    {
        Assert.AreEqual(40, sizeof(SchedulerWorkItem));
        Assert.AreEqual(40, sizeof(DirectJobSlot));
        using var storage = new DirectMailboxStorage(workerCount: 3, queueCapacity: 8);

        var firstWorkerAddress = storage.GetWorkerSlice(0).StartAddress;
        for (var workerIndex = 0; workerIndex < storage.WorkerCount; workerIndex++)
        {
            var workerAddress = storage.GetWorkerSlice(workerIndex).StartAddress;
            Assert.AreEqual((nuint)0, workerAddress % DirectMailboxStorage.CacheLineSizeInBytes);
            Assert.AreEqual(
                firstWorkerAddress + ((nuint)workerIndex * storage.WorkerStrideInBytes),
                workerAddress);
        }

        var remainingJobs = 1;
        var dispatcher = new DirectRoundRobinDispatcher(storage);
        Assert.IsTrue(dispatcher.TryEnqueue(
            new(0, 1, &CountRange, 0, &remainingJobs, stealPollInterval: 7),
            out _));
        Assert.IsTrue(storage.GetWorkerSlice(0).TryDequeue(out var item));
        Assert.AreEqual(7, item.StealPollInterval);
    }

    [TestMethod]
    public void DirectMailboxCapacityMustBeAPowerOfTwo()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new DirectMailboxStorage(workerCount: 1, queueCapacity: 12));
    }

    [TestMethod]
    public void DirectConsumerScansPastEmptySlotsAfterAProducerCollision()
    {
        using var storage = new DirectMailboxStorage(workerCount: 1, queueCapacity: 4);
        var dispatcher = new DirectRoundRobinDispatcher(storage);
        var consumer = storage.GetWorkerSlice(0);
        var remainingJobs = 5;

        for (var index = 0; index < 4; index++)
        {
            Assert.IsTrue(dispatcher.TryEnqueue(
                new(index, index + 1, &CountRange, 0, &remainingJobs),
                out _));
        }

        Assert.IsFalse(dispatcher.TryEnqueue(new(4, 5, &CountRange, 0, &remainingJobs), out _));
        Assert.IsTrue(consumer.TryDequeue(out var first));
        Assert.IsTrue(consumer.TryDequeue(out var second));
        Assert.AreEqual(0, first.Start);
        Assert.AreEqual(1, second.Start);

        Assert.IsTrue(dispatcher.TryEnqueue(new(99, 100, &CountRange, 0, &remainingJobs), out _));

        Assert.IsTrue(consumer.TryDequeue(out var third));
        Assert.IsTrue(consumer.TryDequeue(out var fourth));
        Assert.IsTrue(consumer.TryDequeue(out var wrapped));
        Assert.AreEqual(2, third.Start);
        Assert.AreEqual(3, fourth.Start);
        Assert.AreEqual(99, wrapped.Start);
        Assert.IsFalse(consumer.TryDequeue(out _));
    }

    [TestMethod]
    public void DirectOnlyPreservesMailboxBackpressure()
    {
        var scheduler = new ProductionScheduler(
            SchedulerFeatures.Direct,
            workerCount: 1,
            directQueueCapacity: 1);
        var blockingState = stackalloc int[2];
        var remainingJobs = 2;
        var executed = 0;

        try
        {
            Assert.IsTrue(scheduler.TrySchedule(0, 1, &BlockUntilReleased, (nint)blockingState, &remainingJobs));
            Assert.IsTrue(SpinWait.SpinUntil(
                () => Volatile.Read(ref blockingState[0]) == 1,
                TimeSpan.FromSeconds(2)));

            Assert.IsTrue(scheduler.TrySchedule(1, 2, &CountRange, (nint)(&executed), &remainingJobs));
            Assert.IsFalse(scheduler.TrySchedule(2, 3, &CountRange, (nint)(&executed), &remainingJobs));
            Assert.AreEqual(0, scheduler.PendingConcurrentJobCount);

            Volatile.Write(ref blockingState[1], 1);
            scheduler.Complete(&remainingJobs);

            Assert.AreEqual(0, remainingJobs);
            Assert.AreEqual(1, executed);
        }
        finally
        {
            Volatile.Write(ref blockingState[1], 1);
            scheduler.Dispose();
        }
    }

    [TestMethod]
    public void DirectFeatureAllowsOnlyTheCreatingThreadToPublish()
    {
        using var scheduler = new ProductionScheduler(SchedulerFeatures.Direct, workerCount: 1);
        Exception? producerFailure = null;

        var producer = new Thread(() =>
        {
            var remainingJobs = 1;
            try
            {
                scheduler.TrySchedule(0, 1, &CountRange, 0, &remainingJobs);
            }
            catch (Exception exception)
            {
                producerFailure = exception;
            }
        });

        producer.Start();
        Assert.IsTrue(producer.Join(TimeSpan.FromSeconds(10)));
        Assert.IsInstanceOfType<InvalidOperationException>(producerFailure);
    }

    [TestMethod]
    public void DirectPublicationWakesItsWaitingWorker()
    {
        using var scheduler = new ProductionScheduler(SchedulerFeatures.Direct, workerCount: 1);
        Assert.IsTrue(SpinWait.SpinUntil(
            () => scheduler.IsWorkerWaiting(0),
            TimeSpan.FromSeconds(2)));
        var wakeSignalsBefore = scheduler.GetWorkerWakeSignalCount(0);
        var remainingJobs = 1;
        var executed = 0;

        Assert.IsTrue(scheduler.TrySchedule(0, 1, &CountRange, (nint)(&executed), &remainingJobs));
        scheduler.Complete(&remainingJobs);

        Assert.AreEqual(wakeSignalsBefore + 1, scheduler.GetWorkerWakeSignalCount(0));
        Assert.AreEqual(1, executed);
    }

    [TestMethod]
    public void ConcurrentOnlyAllowsAnotherThreadToProduceAndComplete()
    {
        using var scheduler = new ProductionScheduler(SchedulerFeatures.Concurrent, workerCount: 2);
        var executed = 0;
        Exception? producerFailure = null;

        var producer = new Thread(() =>
        {
            var remainingJobs = 1_000;
            var localExecuted = 0;

            try
            {
                for (var index = 0; index < 1_000; index++)
                {
                    if (!scheduler.TrySchedule(
                            index,
                            index + 1,
                            &CountRange,
                            (nint)(&localExecuted),
                            &remainingJobs))
                    {
                        throw new InvalidOperationException("Concurrent scheduling unexpectedly rejected a job.");
                    }
                }

                scheduler.Complete(&remainingJobs);
                executed = localExecuted;
            }
            catch (Exception exception)
            {
                producerFailure = exception;
            }
        });

        producer.Start();
        Assert.IsTrue(producer.Join(TimeSpan.FromSeconds(10)));
        Assert.IsNull(producerFailure);
        Assert.AreEqual(1_000, executed);
        Assert.AreEqual(0, scheduler.DirectWorkerCount);
        Assert.AreEqual(2, scheduler.WorkerCount);
    }

    [TestMethod]
    public void ConcurrentOnlyCanCompleteWithoutWorkers()
    {
        using var scheduler = new ProductionScheduler(SchedulerFeatures.Concurrent, workerCount: -1);
        var remainingJobs = 500;
        var executed = 0;

        for (var index = 0; index < 500; index++)
        {
            Assert.IsTrue(scheduler.TrySchedule(
                index,
                index + 1,
                &CountRange,
                (nint)(&executed),
                &remainingJobs));
        }

        scheduler.Complete(&remainingJobs);

        Assert.AreEqual(0, remainingJobs);
        Assert.AreEqual(500, executed);
    }

    [TestMethod]
    public void CombinedModeUsesDirectBeforeConcurrentOverflow()
    {
        var scheduler = new ProductionScheduler(
            SchedulerFeatures.Direct | SchedulerFeatures.Concurrent,
            workerCount: 1,
            directQueueCapacity: 1);
        var blockingState = stackalloc int[2];
        var remainingJobs = 3;
        var executed = 0;

        try
        {
            Assert.IsTrue(scheduler.TrySchedule(0, 1, &BlockUntilReleased, (nint)blockingState, &remainingJobs));
            Assert.IsTrue(SpinWait.SpinUntil(
                () => Volatile.Read(ref blockingState[0]) == 1,
                TimeSpan.FromSeconds(2)));

            Assert.IsTrue(scheduler.TrySchedule(1, 2, &CountRange, (nint)(&executed), &remainingJobs));
            Assert.AreEqual(0, scheduler.PendingConcurrentJobCount);

            Assert.IsTrue(scheduler.TrySchedule(2, 3, &CountRange, (nint)(&executed), &remainingJobs));
            Assert.AreEqual(1, scheduler.PendingConcurrentJobCount);

            Volatile.Write(ref blockingState[1], 1);
            scheduler.Complete(&remainingJobs);

            Assert.AreEqual(0, remainingJobs);
            Assert.AreEqual(2, executed);
        }
        finally
        {
            Volatile.Write(ref blockingState[1], 1);
            scheduler.Dispose();
        }
    }

    [TestMethod]
    public void MultipleCompletionCountersCanBeInFlight()
    {
        const int batchCount = 10;
        const int jobsPerBatch = 100;
        using var scheduler = new ProductionScheduler(
            SchedulerFeatures.Direct | SchedulerFeatures.Concurrent,
            workerCount: 4);
        var remainingJobs = stackalloc int[batchCount];
        var executed = 0;

        for (var batch = 0; batch < batchCount; batch++)
        {
            remainingJobs[batch] = jobsPerBatch;
            for (var job = 0; job < jobsPerBatch; job++)
            {
                Assert.IsTrue(scheduler.TrySchedule(
                    job,
                    job + 1,
                    &CountRange,
                    (nint)(&executed),
                    &remainingJobs[batch]));
            }
        }

        for (var batch = 0; batch < batchCount; batch++)
        {
            scheduler.Complete(&remainingJobs[batch]);
            Assert.AreEqual(0, remainingJobs[batch]);
        }

        Assert.AreEqual(batchCount * jobsPerBatch, executed);
    }

    [TestMethod]
    public void CompleteAggregatesFailuresAfterAllJobsFinish()
    {
        using var scheduler = new ProductionScheduler(
            SchedulerFeatures.Direct | SchedulerFeatures.Concurrent,
            workerCount: 2,
            directQueueCapacity: 1);
        var remainingJobs = 3;
        var successfulJobs = 0;

        for (var index = 0; index < 3; index++)
        {
            Assert.IsTrue(scheduler.TrySchedule(
                index,
                index + 1,
                &ThrowForFirstTwoJobs,
                (nint)(&successfulJobs),
                &remainingJobs));
        }

        var remainingJobsAddress = (nint)(&remainingJobs);
        var exception = Assert.ThrowsExactly<AggregateException>(
            () => scheduler.Complete((int*)remainingJobsAddress));

        Assert.AreEqual(0, remainingJobs);
        Assert.AreEqual(1, successfulJobs);
        Assert.HasCount(2, exception.InnerExceptions);
    }
}
