using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
[DoNotParallelize]
public sealed class JobHandleAwaitTests
{
    [TestMethod]
    public void UnfinishedHandleCanBeAwaitedWithoutBecomingATask()
    {
        Scheduler.Initialize();
        try
        {
            var group = Scheduler.CreateJobGroup();
            using var release = new ManualResetEventSlim();
            var handle = Scheduler.ScheduleRange(group, new WaitJob(release), 0, 1);
            var copy = handle;
            var awaiter = handle.GetAwaiter();
            Assert.IsFalse(awaiter.IsCompleted);
            using var resumed = new ManualResetEventSlim();
            awaiter.OnCompleted(resumed.Set);
            release.Set();
            Assert.IsTrue(resumed.Wait(TimeSpan.FromSeconds(10)));
            awaiter.GetResult();
            Assert.ThrowsExactly<ObjectDisposedException>(copy.Complete);
            group.CompleteAndClose();
        }
        finally { Scheduler.Dispose(); }
    }

    [TestMethod]
    public void CompletedHandleCanBeAwaitedAndReportsFailure()
    {
        Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
        try
        {
            var group = Scheduler.CreateJobGroup();
            var handle = Scheduler.ScheduleRange(group, new ThrowJob(), 0, 1);
            Assert.ThrowsExactly<AggregateException>(() => Task.Run(async () => await handle).GetAwaiter().GetResult());
            group.CompleteAndClose();
        }
        finally { Scheduler.Dispose(); }
    }

    private readonly record struct WaitJob(ManualResetEventSlim Release) : IRangeJob
    {
        public void ExecuteRange(int start, int end) => Release.Wait();
    }

    private readonly record struct ThrowJob : IRangeJob
    {
        public void ExecuteRange(int start, int end) => throw new InvalidOperationException("Expected failure.");
    }
}
