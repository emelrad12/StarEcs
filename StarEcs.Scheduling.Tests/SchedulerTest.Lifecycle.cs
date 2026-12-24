using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public partial class SchedulerTest
{
    [TestClass]
    public sealed class Lifecycle
    {
        [TestMethod]
        public void OpenGroupPreventsShutdownAndCanBeClosed()
        {
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            var group = Scheduler.CreateJobGroup();
            Assert.ThrowsExactly<InvalidOperationException>(Scheduler.Dispose);
            group.CompleteAndClose();
            Scheduler.Dispose();
        }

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

        [TestMethod]
        public void ClosingGroupWaitsForAcceptedRange()
        {
            Scheduler.Initialize();
            try
            {
                var group = Scheduler.CreateJobGroup();
                using var started = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                var handle = Scheduler.ScheduleRange(group, new BlockingJob(started, release, Environment.CurrentManagedThreadId), 0, 2, JobWeightHint.Huge);
                Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
                var closing = Task.Run(group.CompleteAndClose, TestContext.CancellationToken);
                Assert.IsFalse(closing.Wait(TimeSpan.FromMilliseconds(20), TestContext.CancellationToken));
                release.Set();
                Assert.IsTrue(closing.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
                handle.Complete();
                Assert.IsTrue(handle.IsCompleted);
            }
            finally { Scheduler.Dispose(); }
        }

        private readonly record struct EmptyJob : IRangeJob
        {
            public void ExecuteRange(int start, int end) { }
        }

        /// <summary>Holds every range a worker runs until released; the scheduling thread's own range passes.</summary>
        private readonly record struct BlockingJob(ManualResetEventSlim Started, ManualResetEventSlim Release, int Owner) : IRangeJob
        {
            public void ExecuteRange(int start, int end)
            {
                if (Environment.CurrentManagedThreadId == Owner)
                {
                    return;
                }

                Started.Set();
                Release.Wait();
            }
        }

        public TestContext TestContext { get; set; }
    }
}
