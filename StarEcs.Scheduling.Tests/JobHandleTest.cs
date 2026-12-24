using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public class JobHandleTest
{
    private const int JobLength = 64;

    [TestClass]
    public sealed class Complete
    {
        [TestMethod]
        public void Complete_ManySmallJobsOneAtATime_EveryJobCompletes() => SchedulerScenario.Run(group =>
        {
            const int jobCount = 20_000;
            var visits = new int[JobLength];
            for (var job = 0; job < jobCount; job++)
            {
                Scheduler.ScheduleRange(group, new CountJob(visits), 0, visits.Length).Complete();
            }

            Assert.AreSequenceEqual(Enumerable.Repeat(jobCount, JobLength).ToArray(), visits);
        });

        [TestMethod]
        public void Complete_ManySmallJobsInBatches_EveryJobCompletes() => SchedulerScenario.Run(group =>
        {
            const int batchCount = 500;
            const int batchSize = 32;
            var visits = new int[JobLength];
            var handles = new JobHandle[batchSize];
            for (var batch = 0; batch < batchCount; batch++)
            {
                for (var job = 0; job < batchSize; job++)
                {
                    handles[job] = Scheduler.ScheduleRange(group, new CountJob(visits), 0, visits.Length);
                }

                for (var job = batchSize - 1; job >= 0; job--)
                {
                    handles[job].Complete();
                }
            }

            Assert.AreSequenceEqual(Enumerable.Repeat(batchCount * batchSize, JobLength).ToArray(), visits);
        });

        [TestMethod]
        public void Complete_CopyOfAFinishedJob_ReturnsAndReportsCompletion() => SchedulerScenario.Run(group =>
        {
            var handle = Scheduler.ScheduleRange(group, new CountJob(new int[JobLength]), 0, JobLength);
            var copy = handle;
            handle.Complete();

            copy.Complete();
            handle.Complete();
            Assert.IsTrue(copy.IsCompleted);
            Assert.IsTrue(handle.IsCompleted);
        });

        [TestMethod]
        public void Complete_FailureAlreadyReportedByTheGroup_DoesNotThrow() => SchedulerScenario.Run(group =>
        {
            var handle = Scheduler.ScheduleRange(group, new ThrowJob(), 0, JobLength);
            Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, SchedulerScenario.Timeout));
            Assert.ThrowsExactly<AggregateException>(group.ThrowPendingFailures);

            handle.Complete();
            Assert.IsTrue(handle.IsCompleted);
        });

        [TestMethod]
        public void Complete_SeveralFailedRanges_ReportsEveryExceptionOnce() => SchedulerScenario.Run(group =>
        {
            var thrown = new ConcurrentBag<Exception>();
            var handle = Scheduler.ScheduleRange(group, new RecordedThrowJob(thrown), 0, JobLength, JobWeightHint.Huge);

            var failure = Assert.ThrowsExactly<AggregateException>(handle.Complete);
            Assert.IsGreaterThan(1, thrown.Count);
            Assert.AreSequenceEqual(thrown.ToArray(), failure.InnerExceptions.ToArray(), SequenceOrder.InAnyOrder);
            handle.Complete();
            group.ThrowPendingFailures();
        });

        [TestMethod]
        public void Complete_FailedJobObservedByManyThreadsAtOnce_ReportsTheFailureOnce() => SchedulerScenario.Run(group =>
        {
            const int iterations = 200;
            const int handleObservers = 6;
            for (var iteration = 0; iteration < iterations; iteration++)
            {
                using var gate = new JobGate();
                var handle = Scheduler.ScheduleRange(group, new GatedJob(gate), 0, JobLength);
                var reports = 0;
                using var start = new Barrier(handleObservers + 2);
                SchedulerScenario.OnThreads(handleObservers + 2, number =>
                {
                    var copy = handle;
                    start.SignalAndWait(TestContext.CancellationToken);
                    try
                    {
                        if (number < handleObservers)
                        {
                            copy.Complete();
                        }
                        else if (number == handleObservers)
                        {
                            SpinWait.SpinUntil(() => copy.IsCompleted);
                            group.ThrowPendingFailures();
                        }
                        else
                        {
                            gate.Fail();
                        }
                    }
                    catch (AggregateException)
                    {
                        Interlocked.Increment(ref reports);
                    }
                });

                Assert.AreEqual(1, reports, $"Iteration {iteration}.");
            }
        });

        [TestMethod]
        public void Complete_OldCopyOfARecycledSlot_ReportsCompletionWithoutTheNewJobsStateOrFailure() => SchedulerScenario.Run(group =>
        {
            var old = Scheduler.ScheduleRange(group, new CountJob(new int[JobLength]), 0, JobLength);
            old.Complete();
            var (next, gate) = ScheduleUntilRecordIsReused(group, SchedulerScenario.RecordIndex(old));
            using (gate)
            {
                // Completing runs any range no worker has started on this thread, which the gate lets through: the job fails only if a worker holds one.
                Assert.IsTrue(SpinWait.SpinUntil(() => gate.Entered > 0, SchedulerScenario.Timeout), "No worker started a range.");
                Assert.IsFalse(next.IsCompleted);
                Assert.IsTrue(old.IsCompleted);
                old.Complete();

                gate.Fail();
                Assert.ThrowsExactly<AggregateException>(next.Complete);
            }

            Assert.IsTrue(old.IsCompleted);
            old.Complete();
        });

        /// <summary>Schedules held jobs, letting each finish, until one lands on the record at <paramref name="recordIndex"/>; that one is returned still held.</summary>
        private static (JobHandle Handle, JobGate Gate) ScheduleUntilRecordIsReused(JobGroup group, int recordIndex)
        {
            for (var attempt = 0; attempt < 2 * SlotPool<JobRecord>.Capacity; attempt++)
            {
                var gate = new JobGate();
                var handle = Scheduler.ScheduleRange(group, new GatedJob(gate), 0, JobLength);
                if (SchedulerScenario.RecordIndex(handle) == recordIndex)
                {
                    return (handle, gate);
                }

                gate.Open();
                handle.Complete();
                gate.Dispose();
            }

            Assert.Fail("The record was never reused.");
            return default;
        }

        public TestContext TestContext { get; set; }
    }
}
