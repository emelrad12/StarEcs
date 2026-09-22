using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SchedulerContractTests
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
}
