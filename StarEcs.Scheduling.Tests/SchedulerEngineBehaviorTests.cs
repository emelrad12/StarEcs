using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SchedulerEngineBehaviorTests
{
    [TestMethod]
    public void DirectPublicationWakesAWaitingWorker()
    {
        Scheduler.Initialize();
        try
        {
            var engine = Scheduler.Engine;
            Assert.IsTrue(SpinWait.SpinUntil(() => engine.IsWorkerWaiting(0), TimeSpan.FromSeconds(10)));
            var before = engine.GetWorkerWakeSignalCount(0);
            var group = Scheduler.CreateJobGroup();
            var visits = new int[2];
            Scheduler.ScheduleRange(group, new CountJob(visits), 0, visits.Length, JobWeightHint.Huge).Complete();
            CollectionAssert.AreEqual(new[] { 1, 1 }, visits);
            Assert.IsGreaterThan(before, engine.GetWorkerWakeSignalCount(0));
            group.CompleteAndClose();
        }
        finally { Scheduler.Dispose(); }
    }

    [TestMethod]
    public void IdleWorkerRequestDonatesAnUntouchedTail()
    {
        Scheduler.Initialize();
        try
        {
            var group = Scheduler.CreateJobGroup();
            var initialRanges = Scheduler.Engine.WorkerCount;
            var visits = new int[initialRanges * 256];
            var calls = new int[1];
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var handle = Scheduler.ScheduleRange(group, new BlockingFirstBlockJob(visits, calls, started, release), 0, visits.Length);
            try
            {
                Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10)));
                Scheduler.Engine.RequestSteal();
            }
            finally { release.Set(); }

            handle.Complete();
            Assert.IsGreaterThan(initialRanges, calls[0]);
            CollectionAssert.AreEqual(Enumerable.Repeat(1, visits.Length).ToArray(), visits);
            group.CompleteAndClose();
        }
        finally { Scheduler.Dispose(); }
    }

    private readonly record struct CountJob(int[] Visits) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++) Interlocked.Increment(ref Visits[index]);
        }
    }

    private readonly record struct BlockingFirstBlockJob(int[] Visits, int[] Calls, ManualResetEventSlim Started, ManualResetEventSlim Release) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            Interlocked.Increment(ref Calls[0]);
            if (start == 0)
            {
                Started.Set();
                Release.Wait();
            }

            for (var index = start; index < end; index++) Interlocked.Increment(ref Visits[index]);
        }
    }
}
