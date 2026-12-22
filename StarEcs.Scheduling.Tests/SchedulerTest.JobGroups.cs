using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public partial class SchedulerTest
{
    [TestClass]
    public sealed class JobGroups
    {
        [TestMethod]
        public void SchedulerOnlyRangeJobCompletes()
        {
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            try
            {
                var group = Scheduler.CreateJobGroup();
                var visits = new int[4];
                Scheduler.ScheduleRange(group, new CountJob(visits), 0, 4).Complete();
                CollectionAssert.AreEqual(new[] { 1, 1, 1, 1 }, visits);
                group.CompleteAndClose();
            }
            finally
            {
                Scheduler.Dispose();
            }
        }

        [TestMethod]
        public void GroupsTrackIndependentFailures()
        {
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            try
            {
                var failing = Scheduler.CreateJobGroup();
                var healthy = Scheduler.CreateJobGroup();
                var handle = Scheduler.ScheduleRange(failing, new ThrowJob(), 0, 1);
                Scheduler.ScheduleRange(healthy, new CountJob(new int[1]), 0, 1).Complete();
                healthy.CompleteAndClose();
                Assert.ThrowsExactly<AggregateException>(failing.ThrowPendingFailures);
                handle.Complete();
                failing.CompleteAndClose();
            }
            finally
            {
                Scheduler.Dispose();
            }
        }

        [TestMethod]
        public void GroupClosureCompletesAbandonedHandles()
        {
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            try
            {
                var group = Scheduler.CreateJobGroup();
                var handle = Scheduler.ScheduleRange(group, new CountJob(new int[1]), 0, 1);
                group.CompleteAndClose();
                handle.Complete();
                Assert.IsTrue(handle.IsCompleted);
            }
            finally
            {
                Scheduler.Dispose();
            }
        }

        [TestMethod]
        public void RangeJobCoversEveryIndexAcrossPublishedAndDonatedRanges()
        {
            Scheduler.Initialize();
            try
            {
                var group = Scheduler.CreateJobGroup();
                var visits = new int[16_384];
                Scheduler.ScheduleRange(group, new AtomicCountJob(visits), 0, visits.Length).Complete();
                CollectionAssert.AreEqual(Enumerable.Repeat(1, visits.Length).ToArray(), visits);
                group.CompleteAndClose();
            }
            finally { Scheduler.Dispose(); }
        }

        private readonly record struct CountJob(int[] Visits) : IRangeJob
        {
            public void ExecuteRange(int start, int end)
            {
                for (var index = start; index < end; index++)
                {
                    Visits[index]++;
                }
            }
        }

        private readonly record struct ThrowJob : IRangeJob
        {
            public void ExecuteRange(int start, int end) => throw new InvalidOperationException("Expected job failure.");
        }

        private readonly record struct AtomicCountJob(int[] Visits) : IRangeJob
        {
            public void ExecuteRange(int start, int end)
            {
                for (var index = start; index < end; index++) Interlocked.Increment(ref Visits[index]);
            }
        }
    }
}
