using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Scheduling.Tests;

public class JobGroupTest
{
    private const int JobLength = 64;

    [TestClass]
    public sealed class Complete
    {
        [TestMethod]
        public void Complete_ManySmallJobsInFlight_WaitsForEveryJob() => SchedulerScenario.Run(group =>
        {
            const int rounds = 20;
            const int jobsPerRound = 1_000;
            var visits = new int[JobLength];
            var handles = new JobHandle[jobsPerRound];
            for (var round = 1; round <= rounds; round++)
            {
                for (var job = 0; job < jobsPerRound; job++)
                {
                    handles[job] = Scheduler.ScheduleRange(group, new CountJob(visits), 0, JobLength);
                }

                group.Complete();
                Assert.IsTrue(handles.All(static handle => handle.IsCompleted));
                Assert.AreSequenceEqual(Enumerable.Repeat(round * jobsPerRound, JobLength).ToArray(), visits);
            }
        });

        [TestMethod]
        public void Complete_FailedJob_ReportsTheFailureOnce() => SchedulerScenario.Run(group =>
        {
            var handle = Scheduler.ScheduleRange(group, new ThrowJob(), 0, JobLength);

            Assert.ThrowsExactly<AggregateException>(group.Complete);
            group.Complete();
            handle.Complete();
        });

        [TestMethod]
        public void Complete_JobWithSeveralFailedRanges_ReportsEveryExceptionOnce() => SchedulerScenario.Run(group =>
        {
            var thrown = new ConcurrentBag<Exception>();
            var handle = Scheduler.ScheduleRange(group, new RecordedThrowJob(thrown), 0, JobLength, JobWeightHint.Huge);

            var failure = Assert.ThrowsExactly<AggregateException>(group.Complete);
            Assert.IsGreaterThan(1, thrown.Count);
            Assert.AreSequenceEqual(thrown.ToArray(), failure.InnerExceptions.ToArray(), SequenceOrder.InAnyOrder);
            group.Complete();
            handle.Complete();
        });
    }

    [TestClass]
    public sealed class ThrowPendingFailures
    {
        [TestMethod]
        public void ThrowPendingFailures_FailureAlreadyReportedByTheHandle_DoesNotThrow() => SchedulerScenario.Run(group =>
        {
            var handle = Scheduler.ScheduleRange(group, new ThrowJob(), 0, JobLength);
            Assert.ThrowsExactly<AggregateException>(handle.Complete);

            group.ThrowPendingFailures();
        });

        [TestMethod]
        public void ThrowPendingFailures_SeveralFailedJobs_ReportsEveryFailureOnce() => SchedulerScenario.Run(group =>
        {
            using var gate = new JobGate();
            var handles = Enumerable.Range(0, 3).Select(_ => Scheduler.ScheduleRange(group, new GatedJob(gate), 0, JobLength, JobWeightHint.Huge)).ToArray();
            gate.Fail();
            SpinWait.SpinUntil(() => handles.All(static handle => handle.IsCompleted));

            var failure = Assert.ThrowsExactly<AggregateException>(group.ThrowPendingFailures);
            Assert.HasCount(gate.Entered, failure.InnerExceptions);
            group.ThrowPendingFailures();
            foreach (var handle in handles)
            {
                handle.Complete();
            }
        });
    }

    [TestClass]
    public sealed class CompleteAndClose
    {
        [TestMethod]
        public void CompleteAndClose_JobsStillRunning_ReturnsOnlyAfterEveryJobFinishes() => SchedulerScenario.Run(() =>
        {
            var group = Scheduler.CreateJobGroup();
            using var gate = new JobGate();
            var handles = Enumerable.Range(0, 4).Select(_ => Scheduler.ScheduleRange(group, new GatedJob(gate), 0, JobLength)).ToArray();
            var closing = Task.Run(() =>
            {
                group.CompleteAndClose();
                return handles.All(static handle => handle.IsCompleted);
            }, TestContext.CancellationToken);

            group.WaitUntilClosed();
            Assert.IsFalse(closing.IsCompleted);
            gate.Open();
            Assert.IsTrue(closing.GetAwaiter().GetResult());
        });

        [TestMethod]
        public void CompleteAndClose_WhileWaitingForJobs_RefusesNewJobs() => SchedulerScenario.Run(() =>
        {
            var group = Scheduler.CreateJobGroup();
            using var gate = new JobGate();
            var held = Scheduler.ScheduleRange(group, new GatedJob(gate), 0, JobLength);
            var closing = Task.Run(group.CompleteAndClose, TestContext.CancellationToken);
            var visits = new int[JobLength];
            try
            {
                SpinWait.SpinUntil(() =>
                {
                    try
                    {
                        Scheduler.ScheduleRange(group, new CountJob(visits), 0, JobLength);
                        return false;
                    }
                    catch (ObjectDisposedException)
                    {
                        return true;
                    }
                });
                Assert.IsFalse(closing.IsCompleted);
            }
            finally
            {
                gate.Open();
            }

            closing.Wait(TestContext.CancellationToken);
            Assert.IsTrue(held.IsCompleted);
        });

        [TestMethod]
        public void CompleteAndClose_RangesStillRunning_DisposesThePayloadOnlyAfterThem() => SchedulerScenario.Run(() =>
        {
            var group = Scheduler.CreateJobGroup();
            using var gate = new JobGate();
            var tracker = new PayloadTracker();
            Scheduler.ScheduleRange(group, new TrackedJob(gate, tracker), 0, JobLength);
            SpinWait.SpinUntil(() => gate.Entered > 0);
            var closing = Task.Run(() =>
            {
                group.CompleteAndClose();
                return tracker.Disposals;
            }, TestContext.CancellationToken);

            group.WaitUntilClosed();
            Assert.IsFalse(closing.IsCompleted);
            Assert.AreEqual(0, tracker.Disposals);
            gate.Open();
            Assert.AreEqual(1, closing.GetAwaiter().GetResult());
            Assert.AreEqual(0, tracker.DisposedWhileRunning);
        });

        [TestMethod]
        public void CompleteAndClose_CalledTwice_ThrowsObjectDisposedException() => SchedulerScenario.Run(() =>
        {
            var group = Scheduler.CreateJobGroup();
            group.CompleteAndClose();

            Assert.ThrowsExactly<ObjectDisposedException>(group.CompleteAndClose);
        });

        public TestContext TestContext { get; set; }
    }

    private sealed class PayloadTracker
    {
        internal int Running;
        internal int Disposals;
        internal int DisposedWhileRunning;
    }

    /// <summary>Counts its running ranges and records a disposal that happens while any of them still runs.</summary>
    private readonly record struct TrackedJob(JobGate Gate, PayloadTracker Tracker) : IRangeJob, IDisposable
    {
        public void ExecuteRange(int start, int end)
        {
            Interlocked.Increment(ref Tracker.Running);
            try
            {
                Gate.Enter();
            }
            finally
            {
                Interlocked.Decrement(ref Tracker.Running);
            }
        }

        public void Dispose()
        {
            if (Volatile.Read(ref Tracker.Running) != 0)
            {
                Interlocked.Increment(ref Tracker.DisposedWhileRunning);
            }

            Interlocked.Increment(ref Tracker.Disposals);
        }
    }
}
