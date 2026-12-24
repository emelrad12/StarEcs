using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public partial class SchedulerEngineTest
{
    [TestClass]
    public sealed class Donation
    {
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
                var handle = Scheduler.ScheduleRange(group, new BlockingFirstBlockJob(visits, calls, new int[1], Environment.CurrentManagedThreadId, started, release), 0, visits.Length);
                try
                {
                    Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
                    Scheduler.Engine.RequestSteal();
                }
                finally { release.Set(); }

                handle.Complete();
                Assert.IsGreaterThan(initialRanges, calls[0]);
                Assert.AreSequenceEqual(Enumerable.Repeat(1, visits.Length).ToArray(), visits);
                group.CompleteAndClose();
            }
            finally { Scheduler.Dispose(); }
        }

        /// <summary>
        /// A range keeps a tail of fewer than two poll intervals when a steal is requested. A Small job (8 µs) over 8,000 indices starts with 5 ranges of 1,600
        /// and polls every 1,000 indices, so every range runs as two blocks and has 600 indices left at its poll: 10 calls in all, where a donated tail would
        /// add more.
        /// </summary>
        [TestMethod]
        public void RequestWithLessThanTwoPollIntervalsLeftKeepsTheTail()
        {
            Scheduler.Initialize();
            try
            {
                if (Scheduler.Engine.WorkerCount < 4)
                {
                    Assert.Inconclusive("A Small job over 8,000 indices needs five threads to start with five ranges.");
                }

                var group = Scheduler.CreateJobGroup();
                var visits = new int[8_000];
                var calls = new int[1];
                using var started = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                var job = new BlockingFirstBlockJob(visits, calls, new int[1], Environment.CurrentManagedThreadId, started, release);
                var handle = Scheduler.ScheduleRange(group, job, 0, visits.Length, JobWeightHint.Small);
                try
                {
                    Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
                    Scheduler.Engine.RequestSteal();
                }
                finally { release.Set(); }

                handle.Complete();
                group.CompleteAndClose();
                Assert.AreEqual(10, calls[0]);
                Assert.AreSequenceEqual(Enumerable.Repeat(1, visits.Length).ToArray(), visits);
            }
            finally { Scheduler.Dispose(); }
        }

        /// <summary>Holds the first block a worker runs until released; the scheduling thread runs its own range without stopping.</summary>
        private readonly record struct BlockingFirstBlockJob(int[] Visits, int[] Calls, int[] Blocked, int Owner, ManualResetEventSlim Started, ManualResetEventSlim Release) : IRangeJob
        {
            public void ExecuteRange(int start, int end)
            {
                Interlocked.Increment(ref Calls[0]);
                if (Environment.CurrentManagedThreadId != Owner && Interlocked.Exchange(ref Blocked[0], 1) == 0)
                {
                    Started.Set();
                    Release.Wait();
                }

                for (var index = start; index < end; index++) Interlocked.Increment(ref Visits[index]);
            }
        }

        public TestContext TestContext { get; set; }
    }
}
