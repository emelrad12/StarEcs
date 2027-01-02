using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

/// <summary>
/// The scheduler profiler against a real scheduler. Jobs are long enough that their later ranges run on workers; the calling
/// thread initialized the scheduler, so what it runs is on the main lane, the last one.
/// </summary>
public class SchedulerProfilerTest
{
    private const int Indices = 256;

    private static readonly ProfilerName TestSpan = SchedulerProfiler.RegisterName("Test.Span");
    private static readonly ProfilerName TestRules = SchedulerProfiler.RegisterName("Test.Rules");
    private static readonly ProfilerName OtherRules = SchedulerProfiler.RegisterName("Test.OtherRules");

    /// <summary>Runs a job whose ranges spin long enough to be spread over the workers, and returns how many of its ranges ran on a worker.</summary>
    private static int RunWorkerJob(JobGroup group, bool openSpans = false)
    {
        var onWorker = new int[1];
        Scheduler.ScheduleRange(group, new WorkerJob(onWorker, openSpans), 0, Indices).Complete();
        return onWorker[0];
    }

    private static Dictionary<int, string> Names(ProfileWindow window) =>
        window.NewNames.Select((name, index) => (Id: window.FirstNameId + index, Name: name)).ToDictionary(static pair => pair.Id, static pair => pair.Name);

    private static IEnumerable<(int Lane, ProfileEvent Event)> EventsNamed(ProfileWindow window, string name, ProfileEventKind kind)
    {
        var names = Names(window);
        return window.Lanes.SelectMany((events, lane) => events.Select(profileEvent => (Lane: lane, Event: profileEvent)))
            .Where(pair => pair.Event.Kind == kind && names.GetValueOrDefault(pair.Event.NameId) == name);
    }

    private static IEnumerable<ProfileEvent> EventsNamed(ProfileCapture capture, string name, ProfileEventKind kind) =>
        capture.Lanes.SelectMany(static lane => lane.ToArray()).Where(profileEvent => profileEvent.Kind == kind && capture.Names[profileEvent.NameId] == name);

    [TestClass]
    public sealed class LiveTest
    {
        [TestMethod]
        public void ReadLive_JobRangesRanOnWorkers_RecordsRangeEventsNamedAfterTheJob() => SchedulerScenario.Run(group =>
        {
            SchedulerProfiler.StartLive();

            // On a busy computer the main thread may run every range before a worker gets any time.
            while (RunWorkerJob(group) == 0) { }

            var window = SchedulerProfiler.ReadLive(ProfileCursor.Start);

            // The last lane is the main thread's, the others are the workers'.
            Assert.Contains(range => range.Lane < window.Lanes.Count - 1, EventsNamed(window, "Test.WorkerJob", ProfileEventKind.Range).ToArray());
        });

        [TestMethod]
        public void ReadLive_JobOfOneRangeRanOnTheMainThread_RecordsItOnTheLastLane() => SchedulerScenario.Run(group =>
        {
            SchedulerProfiler.StartLive();

            Scheduler.ScheduleRange(group, new CallerJob(), 0, 1, JobWeightHint.Tiny).Complete();
            var window = SchedulerProfiler.ReadLive(ProfileCursor.Start);

            Assert.HasCount(Scheduler.CurrentEngine!.WorkerCount + 1, window.Lanes);
            var ranges = EventsNamed(window, "Test.CallerJob", ProfileEventKind.Range).ToArray();
            Assert.HasCount(1, ranges);
            Assert.AreEqual(window.Lanes.Count - 1, ranges[0].Lane);
        });

        [TestMethod]
        public void ReadLive_MainThreadWaitedForAJob_RecordsTheWaitOnTheLastLane() => SchedulerScenario.Run(group =>
        {
            SchedulerProfiler.StartLive();
            ProfileWindow window;
            (int Lane, ProfileEvent Event)[] waits;

            // On a busy computer the worker may be done before the main thread looks, which then has nothing to wait for.
            do
            {
                using var workerEntered = new ManualResetEventSlim();
                using var mainWaits = new ManualResetEventSlim();
                var handle = Scheduler.ScheduleRange(group, new HeldByWorkersJob(workerEntered, mainWaits), 0, 2);
                mainWaits.Set();
                handle.Complete();
                window = SchedulerProfiler.ReadLive(ProfileCursor.Start);
                waits = EventsNamed(window, "Test.HeldByWorkersJob", ProfileEventKind.Wait).ToArray();
            }
            while (waits.Length == 0);

            Assert.HasCount(1, waits);
            Assert.AreEqual(window.Lanes.Count - 1, waits[0].Lane);
        });

        [TestMethod]
        public void ReadLive_SpanOnAThreadThatIsNeitherMainNorAWorker_RecordsNothingForIt() => SchedulerScenario.Run(() =>
        {
            SchedulerProfiler.StartLive();

            SchedulerScenario.OnThreads(1, static _ => SchedulerProfiler.Span(TestSpan).Dispose());
            var window = SchedulerProfiler.ReadLive(ProfileCursor.Start);

            Assert.IsEmpty(EventsNamed(window, "Test.Span", ProfileEventKind.Span).ToArray());
        });

        [TestMethod]
        public void ReadLive_SpanOnTheMainThreadOfADisposedScheduler_RecordsNothingForIt() => SchedulerScenario.OnOwnThread(() =>
        {
            Scheduler.Initialize();
            Scheduler.Dispose();
            using var isLive = new ManualResetEventSlim();
            using var spanEnded = new ManualResetEventSlim();
            ProfileWindow? window = null;
            var next = Task.Run(() => SchedulerScenario.Run(() =>
            {
                SchedulerProfiler.StartLive();
                isLive.Set();
                spanEnded.Wait(TestContext.CancellationToken);
                window = SchedulerProfiler.ReadLive(ProfileCursor.Start);
            }), TestContext.CancellationToken);

            isLive.Wait(TestContext.CancellationToken);
            SchedulerProfiler.Span(TestSpan).Dispose();
            spanEnded.Set();
            next.GetAwaiter().GetResult();

            Assert.IsEmpty(EventsNamed(window!, "Test.Span", ProfileEventKind.Span).ToArray());
        });

        [TestMethod]
        public void ReadLive_SpanOpenedInsideAWorkerRange_IsNestedOneLevelDeeperInsideTheRange() => SchedulerScenario.Run(group =>
        {
            SchedulerProfiler.StartLive();

            RunWorkerJob(group, openSpans: true);
            var window = SchedulerProfiler.ReadLive(ProfileCursor.Start);

            var ranges = EventsNamed(window, "Test.WorkerJob", ProfileEventKind.Range).ToArray();
            var spans = EventsNamed(window, "Test.Span", ProfileEventKind.Span).ToArray();
            Assert.IsNotEmpty(spans);
            foreach (var span in spans)
            {
                Assert.Contains(range => range.Lane == span.Lane && range.Event.Start <= span.Event.Start && range.Event.End >= span.Event.End
                    && range.Event.Depth + 1 == span.Event.Depth, ranges, "A span is not nested in a range of its worker.");
            }
        });

        [TestMethod]
        public void ReadLive_WorkerWaitedForAJob_RecordsAWaitNamedAfterThatJob() => SchedulerScenario.Run(group =>
        {
            SchedulerProfiler.StartLive();

            // On a busy computer the main thread may do all the work, or a worker may find its inner job done. The test ends once a worker's wait was recorded.
            ProfileWindow window;
            do
            {
                Scheduler.ScheduleRange(group, new OuterJob(group), 0, 2).Complete();
                window = SchedulerProfiler.ReadLive(ProfileCursor.Start);
            }
            while (!EventsNamed(window, "Test.InnerJob", ProfileEventKind.Wait).Any(wait => wait.Lane < window.Lanes.Count - 1));
        });

        [TestMethod]
        public void ReadLive_WorkersIdledAfterWork_RecordsSpinningAndSleeping() => SchedulerScenario.Run(group =>
        {
            SchedulerProfiler.StartLive();

            RunWorkerJob(group);

            // The test ends once both were recorded.
            var kinds = new HashSet<ProfileEventKind>();
            while (!kinds.IsSupersetOf([ProfileEventKind.Spinning, ProfileEventKind.Sleeping]))
            {
                kinds.UnionWith(SchedulerProfiler.ReadLive(ProfileCursor.Start).Lanes.SelectMany(static events => events).Select(static profileEvent => profileEvent.Kind));
                Thread.Sleep(1);
            }
        });

        [TestMethod]
        public void ReadLive_WithThePreviousReadsCursor_ReturnsOnlyNewerEvents() => SchedulerScenario.Run(group =>
        {
            SchedulerProfiler.StartLive();
            RunWorkerJob(group);
            var first = SchedulerProfiler.ReadLive(ProfileCursor.Start);

            var second = SchedulerProfiler.ReadLive(first.Next);

            Assert.IsNotEmpty(EventsNamed(first, "Test.WorkerJob", ProfileEventKind.Range).ToArray());
            Assert.IsEmpty(second.NewNames);
            Assert.DoesNotContain(static profileEvent => profileEvent.Kind == ProfileEventKind.Range, second.Lanes.SelectMany(static events => events));
        });

        [TestMethod]
        public void ReadLive_MarkersDuringLiveMode_ReturnsThem() => SchedulerScenario.Run(() =>
        {
            SchedulerProfiler.StartLive();

            SchedulerProfiler.MarkTickStart(TestRules, 7);
            SchedulerProfiler.MarkStage(TestSpan, start: true);
            SchedulerProfiler.MarkStage(TestSpan, start: false);
            SchedulerProfiler.MarkTickEnd(TestRules, 7);
            var window = SchedulerProfiler.ReadLive(ProfileCursor.Start);

            Assert.AreSequenceEqual(
                new[] { ProfileMarkerKind.TickStart, ProfileMarkerKind.StageStart, ProfileMarkerKind.StageEnd, ProfileMarkerKind.TickEnd },
                window.Markers.Select(static marker => marker.Kind).ToArray());
            Assert.AreEqual(7, window.Markers[0].Value);
        });

        [TestMethod]
        public void ReadLive_SingleThreadedScheduler_HasOnlyTheMainLane() => SchedulerScenario.Run(SchedulerThreadingMode.SingleThreaded, group =>
        {
            SchedulerProfiler.StartLive();

            RunWorkerJob(group);
            var window = SchedulerProfiler.ReadLive(ProfileCursor.Start);

            Assert.HasCount(1, window.Lanes);
            Assert.HasCount(1, EventsNamed(window, "Test.WorkerJob", ProfileEventKind.Range).ToArray());
        });

        [TestMethod]
        public void ReadLive_LiveModeOff_Throws() => SchedulerScenario.Run(() =>
        {
            SchedulerProfiler.StartLive();
            SchedulerProfiler.StopLive();

            Assert.ThrowsExactly<InvalidOperationException>(() => SchedulerProfiler.ReadLive(ProfileCursor.Start));
        });

        [TestMethod]
        public void StartLive_AlreadyLive_Throws() => SchedulerScenario.Run(() =>
        {
            SchedulerProfiler.StartLive();

            Assert.ThrowsExactly<InvalidOperationException>(SchedulerProfiler.StartLive);
        });

        [TestMethod]
        public void StartLive_WhileACaptureRuns_Throws() => SchedulerScenario.Run(() =>
        {
            SchedulerProfiler.CaptureTicks(TestRules, 1, 16);

            Assert.ThrowsExactly<InvalidOperationException>(SchedulerProfiler.StartLive);
        });

        [TestMethod]
        public void StartLive_SchedulerNotRunning_Throws() => Assert.ThrowsExactly<InvalidOperationException>(SchedulerProfiler.StartLive);

        [TestMethod]
        public void StopLive_LiveModeOff_Throws() => SchedulerScenario.Run(() => Assert.ThrowsExactly<InvalidOperationException>(SchedulerProfiler.StopLive));

        [TestMethod]
        public void Dispose_WhileLive_TurnsLiveModeOff()
        {
            SchedulerScenario.Run(SchedulerProfiler.StartLive);

            Assert.IsFalse(SchedulerProfiler.IsLive);
        }

        [TestMethod]
        public void ReadLive_WithMaxTotalEventsCap_LimitsReturnedEventsAndCountsSkippedAsLost() => SchedulerScenario.Run(group =>
        {
            SchedulerProfiler.StartLive();
            RunWorkerJob(group, openSpans: true);

            var window = SchedulerProfiler.ReadLive(ProfileCursor.Start, maxTotalEvents: 4);

            Assert.IsLessThanOrEqualTo(4, window.Lanes.Sum(static lane => lane.Length));
            Assert.IsGreaterThan(0L, window.LostEvents.Sum());
        });

        [TestMethod]
        public void StartLiveStopLiveAndReadLive_ConcurrentCallers_NeverThrowNullReferenceOrLeaveSessionDisabled() => SchedulerScenario.Run(group =>
        {
            using var stop = new CancellationTokenSource();
            var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        SchedulerProfiler.ReadLive(ProfileCursor.Start);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }, TestContext.CancellationToken)).ToArray();

            for (var round = 0; round < 50; round++)
            {
                SchedulerProfiler.StartLive();
                RunWorkerJob(group);
                var window = SchedulerProfiler.ReadLive(ProfileCursor.Start);
                Assert.IsNotEmpty(EventsNamed(window, "Test.WorkerJob", ProfileEventKind.Range).ToArray());
                SchedulerProfiler.StopLive();
            }

            stop.Cancel();
            Task.WaitAll(readers, TestContext.CancellationToken);
        });

        [TestMethod]
        public void ReadLive_CursorWithNameCountAboveCurrentCount_ClampsSoNewNamesAreReturned() => SchedulerScenario.Run(() =>
        {
            SchedulerProfiler.StartLive();
            var first = SchedulerProfiler.ReadLive(new ProfileCursor([], 0, NameCount: 60_000));
            SchedulerProfiler.RegisterName("Test.AfterOutOfBoundsCursor");
            var second = SchedulerProfiler.ReadLive(first.Next);

            Assert.Contains("Test.AfterOutOfBoundsCursor", second.NewNames.ToArray());
        });

        public TestContext TestContext { get; set; }
    }

    [TestClass]
    public sealed class CaptureTest
    {
        [TestMethod]
        public void CaptureTicks_AfterItsTicks_CompletesWithTheirMarkersAndSortedLanes() => SchedulerScenario.Run(group =>
        {
            var handle = SchedulerProfiler.CaptureTicks(TestRules, 2, 100_000);

            for (var tick = 1; tick <= 3; tick++)
            {
                SchedulerProfiler.MarkTickStart(TestRules, tick);
                RunWorkerJob(group);
                SchedulerProfiler.MarkTickEnd(TestRules, tick);
                Assert.AreEqual(tick >= 2, handle.IsComplete);
            }

            var capture = handle.GetCapture();
            Assert.AreSequenceEqual(new long[] { 1, 1, 2, 2 }, capture.Markers.ToArray().Select(static marker => marker.Value).ToArray());
            Assert.IsNotEmpty(EventsNamed(capture, "Test.WorkerJob", ProfileEventKind.Range).ToArray());
            foreach (var lane in capture.Lanes)
            {
                var starts = lane.ToArray().Select(static profileEvent => profileEvent.Start).ToArray();
                Assert.AreSequenceEqual(starts.Order().ToArray(), starts);
            }

            Assert.IsFalse(SchedulerProfiler.IsCapturing);
        });

        [TestMethod]
        public void CaptureTicks_TicksOfOtherRules_DoNotStartOrCompleteIt() => SchedulerScenario.Run(() =>
        {
            var handle = SchedulerProfiler.CaptureTicks(TestRules, 1, 1_000);

            SchedulerProfiler.MarkTickStart(OtherRules, 1);
            SchedulerProfiler.MarkTickEnd(OtherRules, 1);
            Assert.IsFalse(handle.IsComplete);
            SchedulerProfiler.MarkTickStart(TestRules, 2);
            SchedulerProfiler.MarkTickStart(OtherRules, 3);
            SchedulerProfiler.MarkTickEnd(OtherRules, 3);
            SchedulerProfiler.MarkTickEnd(TestRules, 2);

            var markers = handle.GetCapture().Markers.ToArray();
            Assert.AreSequenceEqual(new long[] { 2, 3, 3, 2 }, markers.Select(static marker => marker.Value).ToArray());
        });

        [TestMethod]
        public void GetCapture_BeforeTheLastTickEnds_Throws() => SchedulerScenario.Run(() =>
        {
            var handle = SchedulerProfiler.CaptureTicks(TestRules, 2, 1_000);
            SchedulerProfiler.MarkTickStart(TestRules, 1);
            SchedulerProfiler.MarkTickEnd(TestRules, 1);

            Assert.ThrowsExactly<InvalidOperationException>(() => handle.GetCapture());
        });

        [TestMethod]
        public void CaptureTicks_WhileLive_Throws() => SchedulerScenario.Run(() =>
        {
            SchedulerProfiler.StartLive();

            Assert.ThrowsExactly<InvalidOperationException>(() => SchedulerProfiler.CaptureTicks(TestRules, 1, 16));
        });

        [TestMethod]
        public void CaptureTicks_WhileAnotherCaptureRuns_Throws() => SchedulerScenario.Run(() =>
        {
            SchedulerProfiler.CaptureTicks(TestRules, 1, 16);

            Assert.ThrowsExactly<InvalidOperationException>(() => SchedulerProfiler.CaptureTicks(TestRules, 1, 16));
        });

        [TestMethod]
        public void CaptureTicks_EventSpaceRunsOut_FailsTheCaptureAndReleasesControl() => SchedulerScenario.Run(() =>
        {
            var handle = SchedulerProfiler.CaptureTicks(TestRules, 1, 1);
            var group = Scheduler.CreateJobGroup();

            SchedulerProfiler.MarkTickStart(TestRules, 1);
            for (var job = 0; job < 8; job++)
            {
                try
                {
                    RunWorkerJob(group);
                }
                catch (Exception exception) when (exception is AggregateException or InvalidOperationException)
                {
                    // A range whose event overflowed fails its job as usual; a wait on this thread that overflowed throws here directly.
                }
            }

            try
            {
                group.CompleteAndClose();
            }
            catch (AggregateException)
            {
            }

            Assert.IsTrue(handle.IsComplete);
            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => handle.GetCapture());
            Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
            Assert.IsFalse(SchedulerProfiler.IsCapturing);
        });

        [TestMethod]
        public void Dispose_WhileACaptureRuns_FailsTheCapture()
        {
            ProfileCaptureHandle? handle = null;

            SchedulerScenario.Run(() => handle = SchedulerProfiler.CaptureTicks(TestRules, 1, 16));

            Assert.IsTrue(handle!.IsComplete);
            Assert.ThrowsExactly<InvalidOperationException>(() => handle.GetCapture());
            Assert.IsFalse(SchedulerProfiler.IsCapturing);
        }

        [TestMethod]
        public void CaptureTicks_EventsPerWorkerAboveMax_ThrowsWithoutLeakingControl() => SchedulerScenario.Run(() =>
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SchedulerProfiler.CaptureTicks(TestRules, 1, SchedulerProfiler.MaxCaptureEventsPerWorker + 1));

            Assert.IsFalse(SchedulerProfiler.IsCapturing);
            SchedulerProfiler.StartLive();
            SchedulerProfiler.StopLive();
        });

        [TestMethod]
        public void CaptureTicks_ConcurrentMarkersAtTickEnd_AlwaysIncludesTickEnd() => SchedulerScenario.Run(() =>
        {
            for (var round = 0; round < 20; round++)
            {
                var handle = SchedulerProfiler.CaptureTicks(TestRules, 1, 65_536);
                using var stop = new CancellationTokenSource();
                var markerNoise = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        SchedulerProfiler.MarkStage(TestSpan, start: true);
                        SchedulerProfiler.MarkStage(TestSpan, start: false);
                        Thread.SpinWait(50);
                    }
                }, TestContext.CancellationToken)).ToArray();

                SchedulerProfiler.MarkTickStart(TestRules, round + 1);
                Thread.SpinWait(10_000);
                SchedulerProfiler.MarkTickEnd(TestRules, round + 1);
                stop.Cancel();
                Task.WaitAll(markerNoise, TestContext.CancellationToken);

                var capture = handle.GetCapture();
                var tickMarkers = capture.Markers.ToArray().Where(marker => marker.NameId == TestRules.Id).ToArray();
                Assert.AreSequenceEqual(
                    new[] { ProfileMarkerKind.TickStart, ProfileMarkerKind.TickEnd }, tickMarkers.Select(static marker => marker.Kind).ToArray());
            }
        });

        /// <summary>
        /// The main thread plays the idle worker, and there are no workers: a real one sleeps in periods of its own, any of which may start inside the capture and
        /// take the only space.
        /// </summary>
        [TestMethod]
        public void CaptureTicks_IdleStateOpenedBeforeTheCapture_TakesNoneOfItsEventSpace() => SchedulerScenario.Run(SchedulerThreadingMode.SingleThreaded, () =>
        {
            SchedulerProfiler.StartLive();
            SchedulerProfiler.BeginIdle(ProfileEventKind.Sleeping);
            SchedulerProfiler.StopLive();

            var captureHandle = SchedulerProfiler.CaptureTicks(TestRules, ticks: 1, eventsPerWorker: 1);
            SchedulerProfiler.MarkTickStart(TestRules, 1);
            SchedulerProfiler.EndIdle();
            SchedulerProfiler.Span(TestSpan).Dispose();
            SchedulerProfiler.MarkTickEnd(TestRules, 1);

            var events = captureHandle.GetCapture().Lanes.Single().ToArray();
            Assert.HasCount(1, events);
            Assert.AreEqual(TestSpan.Id, events[0].NameId);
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

        public TestContext TestContext { get; set; }
    }

    [JobName("Test.WorkerJob")]
    private readonly struct WorkerJob(int[] onWorker, bool openSpans) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            if (Thread.CurrentThread.Name?.StartsWith("Scheduler Worker", StringComparison.Ordinal) == true)
            {
                Interlocked.Increment(ref onWorker[0]);
            }

            for (var index = start; index < end; index++)
            {
                if (openSpans)
                {
                    using var span = SchedulerProfiler.Span(TestSpan);
                    Thread.SpinWait(2_000);
                }
                else
                {
                    Thread.SpinWait(2_000);
                }
            }
        }
    }

    [JobName("Test.CallerJob")]
    private readonly struct CallerJob : IRangeJob
    {
        public void ExecuteRange(int start, int end) { }
    }

    /// <summary>
    /// Makes the main thread wait for the job: its first range ends only once a worker is in another one, so it cannot run them all itself, and that worker
    /// stays there for a moment longer than the main thread needs to go and wait, unless the computer is busy.
    /// </summary>
    [JobName("Test.HeldByWorkersJob")]
    private readonly struct HeldByWorkersJob(ManualResetEventSlim workerEntered, ManualResetEventSlim mainWaits) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            if (!SchedulerWorker.IsWorkerOf(Scheduler.CurrentEngine!))
            {
                workerEntered.Wait();
                return;
            }

            workerEntered.Set();
            mainWaits.Wait();
            Thread.Sleep(2);
        }
    }

    /// <summary>Each range schedules an inner job of slow ranges and waits for it, so a range on a worker records a wait.</summary>
    [JobName("Test.OuterJob")]
    private readonly struct OuterJob(JobGroup group) : IRangeJob
    {
        public void ExecuteRange(int start, int end) => Scheduler.ScheduleRange(group, new InnerJob(), 0, 16).Complete();
    }

    [JobName("Test.InnerJob")]
    private readonly struct InnerJob : IRangeJob
    {
        public void ExecuteRange(int start, int end) => Thread.Sleep(2);
    }
}
