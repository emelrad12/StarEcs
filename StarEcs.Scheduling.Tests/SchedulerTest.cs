using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public partial class SchedulerTest
{
    [TestClass]
    public sealed class ScheduleRange
    {
        [TestMethod]
        public void ScheduleRange_PayloadPoolFull_ThrowsNamingTheJobTypeAndRecovers() => SchedulerScenario.Run(group =>
        {
            var rented = PoolScenario.RentAll<PayloadFillerJob>();
            try
            {
                var failure = Assert.ThrowsExactly<InvalidOperationException>(() => Scheduler.ScheduleRange(group, new PayloadFillerJob(), 0, 1));
                Assert.Contains(nameof(PayloadFillerJob), failure.Message);
                Assert.Contains(SlotPool<PayloadFillerJob>.Capacity.ToString(CultureInfo.InvariantCulture), failure.Message);
            }
            finally
            {
                PoolScenario.ReturnAll<PayloadFillerJob>(rented);
            }

            Scheduler.ScheduleRange(group, new PayloadFillerJob(), 0, 1).Complete();
        });

        [TestMethod]
        public void ScheduleRange_RecordPoolFull_ThrowsNamingTheJobTypeAndRecovers() => SchedulerScenario.Run(group =>
        {
            var rented = PoolScenario.RentAll<JobRecord>();
            try
            {
                var failure = Assert.ThrowsExactly<InvalidOperationException>(() => Scheduler.ScheduleRange(group, new RecordFillerJob(), 0, 1));
                Assert.Contains(nameof(RecordFillerJob), failure.Message);
                Assert.Contains(SlotPool<JobRecord>.Capacity.ToString(CultureInfo.InvariantCulture), failure.Message);
            }
            finally
            {
                PoolScenario.ReturnAll<JobRecord>(rented);
            }

            Scheduler.ScheduleRange(group, new RecordFillerJob(), 0, 1).Complete();
            Assert.HasCount(SlotPool<RecordFillerJob>.Capacity, PoolScenario.ReturnAll<RecordFillerJob>(PoolScenario.RentAll<RecordFillerJob>()));
        });

        [TestMethod]
        public void ScheduleRange_WorkQueueFullOnAnotherThread_PublisherRunsTheRangesItselfAndEveryIndexRunsOnce() => SchedulerScenario.Run(group =>
        {
            var workerCount = Scheduler.Engine.WorkerCount;
            using var gate = new JobGate();
            // One range more than the workers: this thread runs one through the gate, and every worker is held by another.
            var blocker = Scheduler.ScheduleRange(group, new GatedJob(gate), 0, workerCount + 1, JobWeightHint.Huge);
            var jobLength = workerCount * 2;
            var jobCount = (SchedulerEngine.ConcurrentQueueCapacity / workerCount) + 8;
            var visits = new int[jobCount * jobLength];
            var handles = new JobHandle[jobCount];
            var publisher = new PublisherRecord();
            try
            {
                Assert.IsTrue(SpinWait.SpinUntil(() => gate.Entered == workerCount, SchedulerScenario.Timeout), "The workers did not all reach the gate.");
                SchedulerScenario.OnThreads(1, _ =>
                {
                    publisher.ThreadId = Environment.CurrentManagedThreadId;
                    for (var job = 0; job < jobCount; job++)
                    {
                        handles[job] = Scheduler.ScheduleRange(group, new RecordingJob(visits, job * jobLength, publisher), 0, jobLength, JobWeightHint.Huge);
                    }
                });
            }
            finally
            {
                gate.Open();
            }

            blocker.Complete();
            foreach (var handle in handles)
            {
                handle.Complete();
            }

            // Its own first range of each job is two indices; anything beyond that it ran because the queue was full.
            Assert.IsGreaterThan(jobCount * 2, publisher.Visits);
            Assert.AreSequenceEqual(Enumerable.Repeat(1, visits.Length).ToArray(), visits);
        });

        [TestMethod]
        public void ScheduleRange_JobWithOneInitialRange_RunsOnTheCallingThreadBeforeReturning() => SchedulerScenario.Run(group =>
        {
            var publisher = new PublisherRecord { ThreadId = Environment.CurrentManagedThreadId };
            var visits = new int[10];

            var handle = Scheduler.ScheduleRange(group, new RecordingJob(visits, 0, publisher), 0, visits.Length, JobWeightHint.Tiny);

            Assert.IsTrue(handle.IsCompleted);
            Assert.AreEqual(1, publisher.RangesRun);
            Assert.AreSequenceEqual(Enumerable.Repeat(1, visits.Length).ToArray(), visits);
            handle.Complete();
        });

        [TestMethod]
        public void ScheduleRange_FailingJobWithOneInitialRange_ReturnsAHandleThatReportsTheFailure() => SchedulerScenario.Run(group =>
        {
            var handle = Scheduler.ScheduleRange(group, new ThrowJob(), 0, 1);

            Assert.IsTrue(handle.IsCompleted);
            Assert.ThrowsExactly<AggregateException>(handle.Complete);
        });

        [TestMethod]
        public void ScheduleRange_HugeJobOverMoreIndicesThanThreads_RunsOneRangeHereAndOneOnEveryWorker() => SchedulerScenario.Run(group =>
        {
            using var gate = new JobGate();
            var workerCount = Scheduler.Engine.WorkerCount;

            var handle = Scheduler.ScheduleRange(group, new GatedJob(gate), 0, 10 * (workerCount + 1), JobWeightHint.Huge);

            Assert.IsTrue(SpinWait.SpinUntil(() => gate.Entered == workerCount, SchedulerScenario.Timeout), "The ranges did not all start on workers.");
            Assert.IsFalse(SpinWait.SpinUntil(() => gate.Entered > workerCount, TimeSpan.FromMilliseconds(50)), "More ranges started than there are workers.");
            Assert.IsFalse(handle.IsCompleted);
            gate.Open();
            handle.Complete();
        });

        [TestMethod]
        public void ScheduleRange_NoWeight_IsSplitAsHuge() => SchedulerScenario.Run(group =>
        {
            using var gate = new JobGate();
            var workerCount = Scheduler.Engine.WorkerCount;

            var handle = Scheduler.ScheduleRange(group, new GatedJob(gate), 0, 10 * (workerCount + 1));

            Assert.IsTrue(SpinWait.SpinUntil(() => gate.Entered == workerCount, SchedulerScenario.Timeout), "Not every worker got a range.");
            gate.Open();
            handle.Complete();
        });

        [TestMethod]
        public void ScheduleRange_SplitJob_RunsItsFirstRangeOnTheCallingThreadBeforeReturning() => SchedulerScenario.Run(group =>
        {
            var caller = Environment.CurrentManagedThreadId;
            var visits = new int[1_000];
            var visitors = new int[visits.Length];

            var handle = Scheduler.ScheduleRange(group, new VisitorJob(visits, visitors), 0, visits.Length, JobWeightHint.Huge);

            Assert.AreEqual(caller, Volatile.Read(ref visitors[0]), "The calling thread did not run the first index before returning.");
            handle.Complete();
            Assert.AreSequenceEqual(Enumerable.Repeat(1, visits.Length).ToArray(), visits);
        });

        [TestMethod]
        public void Complete_RangesInTheMailboxesOfBusyWorkers_RunOnTheWaitingSchedulingThread() => SchedulerScenario.Run(group =>
        {
            var workerCount = Scheduler.Engine.WorkerCount;
            if (Scheduler.Engine.DirectWorkerCount < 3)
            {
                Assert.Inconclusive("This machine has fewer than three direct workers.");
            }

            using var gate = new JobGate();
            var blocker = Scheduler.ScheduleRange(group, new GatedJob(gate), 0, workerCount + 1, JobWeightHint.Huge);
            Assert.IsTrue(SpinWait.SpinUntil(() => gate.Entered == workerCount, SchedulerScenario.Timeout), "The workers did not all reach the gate.");
            var visits = new int[4];
            var watchdogFired = false;
            using var completed = new ManualResetEventSlim();
            var watchdog = Task.Run(() =>
            {
                if (!completed.Wait(TimeSpan.FromSeconds(5), TestContext.CancellationToken))
                {
                    Volatile.Write(ref watchdogFired, true);
                    gate.Open();
                }
            }, TestContext.CancellationToken);

            // Four ranges: this thread runs the first, and the other three go to the mailboxes of workers held at the gate.
            Scheduler.ScheduleRange(group, new CountJob(visits), 0, visits.Length, JobWeightHint.Huge).Complete();
            completed.Set();
            watchdog.Wait(TestContext.CancellationToken);
            gate.Open();
            blocker.Complete();

            Assert.IsFalse(Volatile.Read(ref watchdogFired), "The waiting thread left the mailbox ranges to the held workers.");
            Assert.AreSequenceEqual([1, 1, 1, 1], visits);
        });

        [TestMethod]
        public void ScheduleRange_UndefinedWeight_ThrowsBeforeScheduling() => SchedulerScenario.Run(group =>
        {
            var visits = new int[1];

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Scheduler.ScheduleRange(group, new CountJob(visits), 0, 1, (JobWeightHint)42));
            Assert.AreEqual(0, visits[0]);
        });

        private sealed class PublisherRecord
        {
            internal int ThreadId;
            internal int RangesRun;
            internal int Visits;
        }

        /// <summary>Counts the visits of its own slice of <paramref name="Visits"/>, and the ranges its publishing thread ran.</summary>
        private readonly record struct RecordingJob(int[] Visits, int Offset, PublisherRecord Publisher) : IRangeJob
        {
            public void ExecuteRange(int start, int end)
            {
                if (Environment.CurrentManagedThreadId == Volatile.Read(ref Publisher.ThreadId))
                {
                    Interlocked.Increment(ref Publisher.RangesRun);
                    Interlocked.Add(ref Publisher.Visits, end - start);
                }

                for (var index = start; index < end; index++)
                {
                    Interlocked.Increment(ref Visits[Offset + index]);
                }
            }
        }

        /// <summary>Counts each index's visits and records the thread that visited it.</summary>
        private readonly record struct VisitorJob(int[] Visits, int[] Visitors) : IRangeJob
        {
            public void ExecuteRange(int start, int end)
            {
                for (var index = start; index < end; index++)
                {
                    Interlocked.Increment(ref Visits[index]);
                    Volatile.Write(ref Visitors[index], Environment.CurrentManagedThreadId);
                }
            }
        }

        private readonly record struct PayloadFillerJob : IRangeJob
        {
            public void ExecuteRange(int start, int end) { }
        }

        private readonly record struct RecordFillerJob : IRangeJob
        {
            public void ExecuteRange(int start, int end) { }
        }

        public TestContext TestContext { get; set; }
    }

    [TestClass]
    public sealed class ParallelForAsync
    {
        [TestMethod]
        public void ParallelForAsync_NoWeight_IsSplitAsHuge() => SchedulerScenario.Run(() =>
        {
            using var gate = new JobGate();
            var workerCount = Scheduler.Engine.WorkerCount;

            var handle = Scheduler.ParallelForAsync(0, 10 * (workerCount + 1), _ => gate.Enter());

            Assert.IsTrue(SpinWait.SpinUntil(() => gate.Entered >= workerCount, SchedulerScenario.Timeout), "Not every worker got a range.");
            gate.Open();
            handle.Complete();
        });

        [TestMethod]
        public void ParallelForAsync_TinyWeightOverFewIndices_RunsOnTheCallingThreadBeforeReturning() => SchedulerScenario.Run(() =>
        {
            var caller = Environment.CurrentManagedThreadId;
            var elsewhere = 0;

            var handle = Scheduler.ParallelForAsync(0, 100, _ => Interlocked.Add(ref elsewhere, Environment.CurrentManagedThreadId == caller ? 0 : 1), JobWeightHint.Tiny);

            Assert.IsTrue(handle.IsCompleted);
            Assert.AreEqual(0, elsewhere);
        });
    }

    [TestClass]
    public sealed class ParallelForEachAsync
    {
        [TestMethod]
        public void ParallelForEachAsync_LazyEnumerableWithTinyWeight_RunsOnTheCallingThreadBeforeReturning() => SchedulerScenario.Run(() =>
        {
            var caller = Environment.CurrentManagedThreadId;
            var elsewhere = 0;
            var visits = 0;
            var items = Enumerable.Range(0, 4).Where(static _ => true);

            var handle = Scheduler.ParallelForEachAsync(items, _ =>
            {
                Interlocked.Increment(ref visits);
                Interlocked.Add(ref elsewhere, Environment.CurrentManagedThreadId == caller ? 0 : 1);
            }, JobWeightHint.Tiny);

            Assert.IsTrue(handle.IsCompleted);
            Assert.AreEqual(4, visits);
            Assert.AreEqual(0, elsewhere);
        });

        [TestMethod]
        public void ParallelForEachAsync_WhenDefaultGroupThrowsPendingFailure_DisposesSourceEnumerator() => SchedulerScenario.Run(() =>
        {
            var failingHandle = Scheduler.ParallelForAsync(0, 1, static _ => throw new InvalidOperationException("pending"));
            Assert.IsTrue(SpinWait.SpinUntil(() => failingHandle.IsCompleted, SchedulerScenario.Timeout));

            var tracking = new TrackingEnumerable();
            Assert.ThrowsExactly<AggregateException>(() => Scheduler.ParallelForEachAsync(tracking, static _ => { }));
            Assert.IsTrue(tracking.EnumeratorDisposed);
        });

        private sealed class TrackingEnumerable : IEnumerable<int>
        {
            internal bool EnumeratorDisposed { get; private set; }

            public IEnumerator<int> GetEnumerator() => new TrackingEnumerator(this);

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            private sealed class TrackingEnumerator(TrackingEnumerable owner) : IEnumerator<int>
            {
                public int Current => 0;

                object IEnumerator.Current => Current;

                public bool MoveNext() => false;

                public void Reset() { }

                public void Dispose() => owner.EnumeratorDisposed = true;
            }
        }
    }

    [TestClass]
    public sealed class Initialize
    {
        [TestMethod]
        public void Initialize_FromSeveralThreadsAtOnce_OnlyOneSucceeds()
        {
            const int threadCount = 8;
            for (var iteration = 0; iteration < 50; iteration++)
            {
                var initialized = 0;
                var refused = 0;
                using var start = new Barrier(threadCount);
                using var attempted = new Barrier(threadCount);
                SchedulerScenario.OnThreads(threadCount, _ =>
                {
                    var won = false;
                    start.SignalAndWait(TestContext.CancellationToken);
                    try
                    {
                        Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
                        won = true;
                        Interlocked.Increment(ref initialized);
                    }
                    catch (InvalidOperationException)
                    {
                        Interlocked.Increment(ref refused);
                    }

                    attempted.SignalAndWait(TestContext.CancellationToken);
                    if (won)
                    {
                        Scheduler.Dispose();
                    }
                });

                Assert.AreEqual(1, initialized, $"Iteration {iteration}.");
                Assert.AreEqual(threadCount - 1, refused, $"Iteration {iteration}.");
            }
        }

        public TestContext TestContext { get; set; }
    }

    [TestClass]
    public sealed class CreateJobGroup
    {
        [TestMethod]
        public void CreateJobGroup_FromSeveralThreadsAtOnce_KeepsDisposeRefusedUntilEveryGroupCloses() => SchedulerScenario.OnOwnThread(() =>
        {
            const int threadCount = 8;
            const int groupsPerThread = 100;
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            var groups = new JobGroup[threadCount * groupsPerThread];
            SchedulerScenario.OnThreads(threadCount, number =>
            {
                for (var group = 0; group < groupsPerThread; group++)
                {
                    groups[(number * groupsPerThread) + group] = Scheduler.CreateJobGroup();
                }
            });

            Assert.ThrowsExactly<InvalidOperationException>(Scheduler.Dispose);
            SchedulerScenario.OnThreads(threadCount, number =>
            {
                for (var group = 0; group < groupsPerThread; group++)
                {
                    groups[(number * groupsPerThread) + group].CompleteAndClose();
                }
            });

            Scheduler.Dispose();
        });
    }

    [TestClass]
    public sealed class Dispose
    {
        [TestMethod]
        public void Dispose_RacingWithCreateJobGroup_NeverLeavesAnOpenGroupOnAStoppedScheduler() => SchedulerScenario.OnOwnThread(() =>
        {
            for (var iteration = 0; iteration < 200; iteration++)
            {
                Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
                using var start = new Barrier(2);
                JobGroup? created = null;
                var creator = Task.Run(() =>
                {
                    start.SignalAndWait(TestContext.CancellationToken);
                    try
                    {
                        created = Scheduler.CreateJobGroup();
                    }
                    catch (InvalidOperationException)
                    {
                        // The scheduler stopped first.
                    }
                }, TestContext.CancellationToken);
                start.SignalAndWait(TestContext.CancellationToken);
                var disposed = false;
                try
                {
                    Scheduler.Dispose();
                    disposed = true;
                }
                catch (InvalidOperationException)
                {
                    // The group was created first.
                }

                Assert.IsTrue(creator.Wait(SchedulerScenario.Timeout, TestContext.CancellationToken));
                if (disposed)
                {
                    Assert.IsNull(created, $"Iteration {iteration}: a group was created on a stopped scheduler.");
                    continue;
                }

                Assert.IsNotNull(created, $"Iteration {iteration}: disposal was refused without an open group.");
                created.CompleteAndClose();
                Scheduler.Dispose();
            }
        });

        public TestContext TestContext { get; set; }
    }

    [TestClass]
    public sealed unsafe class QueueDetached
    {
        [TestMethod]
        public void QueueDetached_MultiThreaded_RunsOnAWorkerThread() => SchedulerScenario.Run(() =>
        {
            var record = new DetachedRecord();
            var handle = GCHandle.Alloc(record);
            try
            {
                Scheduler.QueueDetached(&DetachedRecord.Run, GCHandle.ToIntPtr(handle));

                Assert.IsTrue(SpinWait.SpinUntil(() => record.Runs == 1, SchedulerScenario.Timeout), "No thread ran the item.");
                Assert.AreNotEqual(Environment.CurrentManagedThreadId, record.ThreadId);
                Assert.IsTrue(record.OnWorker);
            }
            finally
            {
                handle.Free();
            }
        });

        [TestMethod]
        public void QueueDetached_SingleThreaded_RunsOnTheCallingThreadBeforeReturning() => SchedulerScenario.Run(SchedulerThreadingMode.SingleThreaded, () =>
        {
            var record = new DetachedRecord();
            var handle = GCHandle.Alloc(record);
            try
            {
                Scheduler.QueueDetached(&DetachedRecord.Run, GCHandle.ToIntPtr(handle));

                Assert.AreEqual(1, record.Runs);
                Assert.AreEqual(Environment.CurrentManagedThreadId, record.ThreadId);
            }
            finally
            {
                handle.Free();
            }
        });

        [TestMethod]
        public void QueueDetached_QueueFull_RunsOnTheCallingThread() => SchedulerScenario.Run(group =>
        {
            var workerCount = Scheduler.Engine.WorkerCount;
            using var gate = new JobGate();
            // One range more than the workers: this thread runs one through the gate, and every worker is held by another.
            var blocker = Scheduler.ScheduleRange(group, new GatedJob(gate), 0, workerCount + 1, JobWeightHint.Huge);
            var fillers = new DetachedRecord();
            var record = new DetachedRecord();
            var fillersHandle = GCHandle.Alloc(fillers);
            var recordHandle = GCHandle.Alloc(record);
            try
            {
                Assert.IsTrue(SpinWait.SpinUntil(() => gate.Entered == workerCount, SchedulerScenario.Timeout), "The workers did not all reach the gate.");
                for (var item = 0; item < SchedulerEngine.ConcurrentQueueCapacity; item++)
                {
                    Scheduler.QueueDetached(&DetachedRecord.Run, GCHandle.ToIntPtr(fillersHandle));
                }

                Scheduler.QueueDetached(&DetachedRecord.Run, GCHandle.ToIntPtr(recordHandle));

                Assert.AreEqual(1, record.Runs);
                Assert.AreEqual(Environment.CurrentManagedThreadId, record.ThreadId);
            }
            finally
            {
                gate.Open();
                blocker.Complete();
                Assert.IsTrue(SpinWait.SpinUntil(() => fillers.Runs == SchedulerEngine.ConcurrentQueueCapacity, SchedulerScenario.Timeout), "Queued items did not all run.");
                fillersHandle.Free();
                recordHandle.Free();
            }
        });

        [TestMethod]
        public void QueueDetached_NotInitialized_Throws()
        {
            static void QueueWithoutScheduler() => Scheduler.QueueDetached(&DetachedRecord.Run, 0);

            SchedulerScenario.OnOwnThread(() => Assert.ThrowsExactly<InvalidOperationException>(QueueWithoutScheduler));
        }

        /// <summary>Counts the runs of a detached item, and where the last one ran.</summary>
        private sealed class DetachedRecord
        {
            private int _runs;
            private int _threadId;
            private int _onWorker;

            internal int Runs => Volatile.Read(ref _runs);

            internal int ThreadId => Volatile.Read(ref _threadId);

            internal bool OnWorker => Volatile.Read(ref _onWorker) != 0;

            internal static void Run(nint context)
            {
                var record = (DetachedRecord)GCHandle.FromIntPtr(context).Target!;
                Volatile.Write(ref record._threadId, Environment.CurrentManagedThreadId);
                Volatile.Write(ref record._onWorker, Scheduler.CurrentEngine is { } engine && SchedulerWorker.IsWorkerOf(engine) ? 1 : 0);
                Interlocked.Increment(ref record._runs);
            }
        }
    }
}
