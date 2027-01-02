using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public partial class SchedulerTest
{
    [TestClass]
    public sealed class JobGroups
    {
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
    }
}
