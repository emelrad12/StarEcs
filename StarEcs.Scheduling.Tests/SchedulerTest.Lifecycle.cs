using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Scheduling.Tests;

public partial class SchedulerTest
{
    [TestClass]
    public sealed class Lifecycle
    {
        [TestMethod]
        public void SchedulerCanRestartButOldGroupsCannotSubmit()
        {
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            Assert.ThrowsExactly<InvalidOperationException>(Scheduler.Initialize);
            var group = Scheduler.CreateJobGroup();
            group.CompleteAndClose();
            Scheduler.Dispose();

            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            try
            {
                Assert.ThrowsExactly<ObjectDisposedException>(() => Scheduler.ScheduleRange(group, new EmptyJob(), 0, 1));
            }
            finally { Scheduler.Dispose(); }
        }

        [TestMethod]
        public void ShutdownRequiresInitializingThread()
        {
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            try
            {
#pragma warning disable MSTEST0064 // Awaiting could resume on another thread, and only this one may dispose the scheduler afterwards.
                Assert.ThrowsExactly<InvalidOperationException>(() => Task.Run(Scheduler.Dispose, TestContext.CancellationToken).GetAwaiter().GetResult());
#pragma warning restore MSTEST0064
            }
            finally { Scheduler.Dispose(); }
        }

        [TestMethod]
        public void ShutdownReportsAbandonedDefaultGroupFailureAndAllowsRestart()
        {
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            Scheduler.ParallelForAsync(0, 1, _ => throw new InvalidOperationException("Expected failure."));
            Assert.ThrowsExactly<AggregateException>(Scheduler.Dispose);
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            Scheduler.Dispose();
        }

        private readonly record struct EmptyJob : IRangeJob
        {
            public void ExecuteRange(int start, int end) { }
        }

        public TestContext TestContext { get; set; }
    }
}
