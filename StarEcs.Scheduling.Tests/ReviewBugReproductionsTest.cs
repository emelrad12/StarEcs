using System.Collections;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ReviewBugReproductionsTest
{
    private static readonly ProfilerName ReproRules = SchedulerProfiler.RegisterName("Repro.Rules");

    [TestMethod]
    public void CreateConcurrentWakeWorkers_WithDirectAndConcurrentOnlyWorkers_IncludesDirectWorkersForOffProducerWork() => SchedulerScenario.Run(() =>
    {
        var workersField = typeof(SchedulerEngine).GetField("_workers", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var createMethod = typeof(SchedulerEngine).GetMethod("CreateConcurrentWakeWorkers", BindingFlags.NonPublic | BindingFlags.Static)!;
        var workers = (SchedulerWorker[])workersField.GetValue(Scheduler.Engine)!;
        if (workers.Length < 2) Assert.Inconclusive("Requires at least 2 workers.");

        var wakeWorkers = (SchedulerWorker[])createMethod.Invoke(null, [workers, 1, workers.Length - 1, true])!;

        CollectionAssert.Contains(wakeWorkers, workers[0]);
    });

    [TestMethod]
    public void Recycle_CompletedMultiRangeJob_ClearsDirectCountAndDirectPosition() => SchedulerScenario.Run(group =>
    {
        var handle = Scheduler.ScheduleRange(group, new NoOpRangeJob(), 0, 1024, JobWeightHint.Huge);
        int index = SchedulerScenario.RecordIndex(handle);
        Assert.IsTrue(SpinWait.SpinUntil(() => handle.IsCompleted, SchedulerScenario.Timeout));

        Assert.AreEqual(0, SlotPool<JobRecord>.Get(index).DirectCount);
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

    [TestMethod]
    public void CompletePayload_DisposableJobStruct_DoesNotBoxStruct() => SchedulerScenario.Run(SchedulerThreadingMode.SingleThreaded, group =>
    {
        Scheduler.ScheduleRange(group, new DisposableNoOpJob(), 0, 1, JobWeightHint.Tiny).Complete();

        var before = GC.GetAllocatedBytesForCurrentThread();
        Scheduler.ScheduleRange(group, new DisposableNoOpJob(), 0, 1, JobWeightHint.Tiny).Complete();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(0, allocated);
    });

    [TestMethod]
    public void CaptureTicks_AfterStoppingLiveModeWithIdleWorkers_DoesNotOverflowOneEventCaptureWithPreSessionIdleEvent() => SchedulerScenario.Run(group =>
    {
        SchedulerProfiler.StartLive();
        Scheduler.ScheduleRange(group, new SpinningRangeJob(), 0, 256, JobWeightHint.Huge).Complete();
        Thread.Sleep(30);
        SchedulerProfiler.StopLive();

        var captureHandle = SchedulerProfiler.CaptureTicks(ReproRules, ticks: 1, eventsPerWorker: 1);
        SchedulerProfiler.MarkTickStart(ReproRules, 1);

        var jobHandle = Scheduler.ScheduleRange(group, new SingleRangeWorkerJob(), 0, 2, JobWeightHint.Huge);
        Assert.IsTrue(SpinWait.SpinUntil(() => jobHandle.IsCompleted, SchedulerScenario.Timeout));
        try
        {
            jobHandle.Complete();
        }
        catch (AggregateException)
        {
        }

        SchedulerProfiler.MarkTickEnd(ReproRules, 1);

        var capture = captureHandle.GetCapture();
        Assert.IsNotEmpty(capture.Lanes);
    });

    [TestMethod]
    public void ReadLive_CursorWithNameCountAboveCurrentCount_ClampsSoNewNamesAreReturned() => SchedulerScenario.Run(() =>
    {
        SchedulerProfiler.StartLive();
        var first = SchedulerProfiler.ReadLive(new ProfileCursor([], 0, NameCount: 60_000));
        SchedulerProfiler.RegisterName("Repro.AfterOutOfBoundsCursor");
        var second = SchedulerProfiler.ReadLive(first.Next);

        CollectionAssert.Contains(second.NewNames.ToArray(), "Repro.AfterOutOfBoundsCursor");
    });

    [TestMethod]
    public void OnSchedulerStopped_WhileControlCapturingBeforeSessionPublished_ResetsControlToOff()
    {
        FieldInfo controlField = typeof(SchedulerProfiler).GetField("s_control", BindingFlags.NonPublic | BindingFlags.Static)!;
        FieldInfo captureField = typeof(SchedulerProfiler).GetField("s_capture", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.IsNull(captureField.GetValue(null));

        controlField.SetValue(null, 5);
        try
        {
            SchedulerProfiler.OnSchedulerStopped();
            Assert.IsFalse(SchedulerProfiler.IsCapturing);
        }
        finally
        {
            controlField.SetValue(null, 0);
        }
    }

    private readonly struct NoOpRangeJob : IRangeJob
    {
        public void ExecuteRange(int start, int end) { }
    }

    private readonly struct DisposableNoOpJob : IRangeJob, IDisposable
    {
        public void ExecuteRange(int start, int end) { }

        public void Dispose() { }
    }

    private readonly struct SpinningRangeJob : IRangeJob
    {
        public void ExecuteRange(int start, int end) => Thread.SpinWait(2_000);
    }

    private readonly struct SingleRangeWorkerJob : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            if (start == 1)
            {
                Thread.SpinWait(500);
            }
        }
    }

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
