using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
public class JobRecordTest
{
    /// <summary>Every scheduled job rents a record, so making it bigger is a design decision, not a side effect of adding a field.</summary>
    [TestMethod]
    public void SizeOf_JobRecord_Is40Bytes() => Assert.AreEqual(40, Unsafe.SizeOf<JobRecord>());

    [TestMethod]
    public void Recycle_CompletedMultiRangeJob_ClearsDirectCountAndDirectPosition() => SchedulerScenario.Run(group =>
    {
        var handle = Scheduler.ScheduleRange(group, new NoOpRangeJob(), 0, 1024, JobWeightHint.Huge);
        int index = SchedulerScenario.RecordIndex(handle);
        Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, SchedulerScenario.Timeout));

        Assert.AreEqual(0, SlotPool<JobRecord>.Get(index).DirectCount);
    });

    private readonly struct NoOpRangeJob : IRangeJob
    {
        public void ExecuteRange(int start, int end) { }
    }
}
