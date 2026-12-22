using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
public partial class SchedulerEngineTest
{
    [TestMethod]
    public void AvailableThreads_OnTheSchedulingThread_CountsEveryWorkerAndItself() => SchedulerScenario.Run(() =>
        Assert.AreEqual(Scheduler.Engine.WorkerCount + 1, Scheduler.Engine.AvailableThreads));

    [TestMethod]
    public void AvailableThreads_OnAWorker_CountsOnlyTheWorkers() => SchedulerScenario.Run(group =>
    {
        var seen = new int[1];
        Scheduler.ScheduleRange(group, new AvailableThreadsJob(seen, Environment.CurrentManagedThreadId), 0, 2, JobWeightHint.Huge).Complete();

        Assert.AreEqual(Scheduler.Engine.WorkerCount, seen[0]);
    });

    [TestMethod]
    public void AvailableThreads_SingleThreaded_IsOne() => SchedulerScenario.Run(SchedulerThreadingMode.SingleThreaded, () =>
        Assert.AreEqual(1, Scheduler.Engine.AvailableThreads));

    /// <summary>A worker running one of its ranges records what it sees; the caller's own range waits for that, so the caller cannot reclaim the worker's range first.</summary>
    private readonly record struct AvailableThreadsJob(int[] Seen, int Caller) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            var seen = Seen;
            if (Environment.CurrentManagedThreadId != Caller)
            {
                Volatile.Write(ref seen[0], Scheduler.Engine.AvailableThreads);
                return;
            }

            Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref seen[0]) != 0, SchedulerScenario.Timeout), "No worker ran a range.");
        }
    }
}
