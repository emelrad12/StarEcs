using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Tests.Ecs;
using StarEcs.UpdateFixtures;

namespace StarEcs.Tests.Updates;

/// <summary>
/// Ticks share the process-wide scheduler, and a thread waiting for any job runs queued work, which may be another test's update method. Tests here check
/// which threads run methods, so they run alone.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class UpdateRuntimeTest
{
    [TestMethod]
    public void Stage_phases_run_before_manager_in_and_after_in_order()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        using var runtime = UpdateRuntime.CreateFromTypes(
            [typeof(BaseStage), typeof(BeforeStage), typeof(InStage), typeof(AfterStage)], [typeof(PhaseManager)], rules);
        var context = new UpdateContext();
        context.Set(new ConcurrentQueue<string>());

        runtime.RunTick(rules, context);

        Assert.AreSequenceEqual(["before", "base", "in", "after"], context.Get<ConcurrentQueue<string>>().ToArray());
    }

    [TestMethod]
    public async Task Methods_in_one_stage_run_concurrently()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(ConcurrentMethodManager)], rules);
        using var gate = new UpdateGate(2);
        var context = new UpdateContext();
        context.Set(gate);

        Task tick = StartTick(runtime, rules, context);
        try { Assert.IsTrue(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken)); }
        finally { gate.Release.Set(); }
        await tick;
    }

    [TestMethod]
    public async Task Independent_base_stages_run_concurrently()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage), typeof(OtherConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage), typeof(OtherConcurrentStage)], [typeof(IndependentStageManager)], rules);
        using var gate = new UpdateGate(2);
        var context = new UpdateContext();
        context.Set(gate);

        Task tick = StartTick(runtime, rules, context);
        try { Assert.IsTrue(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken)); }
        finally { gate.Release.Set(); }
        await tick;
    }

    [TestMethod]
    public void RunTick_OneStage_RunsMethodOnCallingThread()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(ThreadRecordingManager)], rules);
        var context = new UpdateContext();
        context.Set(new ConcurrentQueue<int>());

        runtime.RunTick(rules, context);

        Assert.AreSequenceEqual(new[] { Environment.CurrentManagedThreadId }, context.Get<ConcurrentQueue<int>>().ToArray());
    }

    [TestMethod]
    public void RunTick_ChainedStages_RunEveryMethodOnCallingThread()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        using var runtime = UpdateRuntime.CreateFromTypes(
            [typeof(BaseStage), typeof(BeforeStage), typeof(InStage), typeof(AfterStage)], [typeof(PhaseThreadManager)], rules);
        var context = new UpdateContext();
        context.Set(new ConcurrentQueue<int>());

        runtime.RunTick(rules, context);

        int caller = Environment.CurrentManagedThreadId;
        Assert.AreSequenceEqual(new[] { caller, caller, caller, caller }, context.Get<ConcurrentQueue<int>>().ToArray());
    }

    [TestMethod]
    public async Task RunTick_TwoMethodsInOneStage_CallingThreadRunsOneAndAWorkerRunsTheOther()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(ConcurrentMethodManager)], rules);
        using var gate = new UpdateGate(2);
        var context = new UpdateContext();
        context.Set(gate);
        int caller = 0;

        Task tick = Task.Run(() =>
        {
            caller = Environment.CurrentManagedThreadId;
            runtime.RunTick(rules, context);
        }, TestContext.CancellationToken);
        try { Assert.IsTrue(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken)); }
        finally { gate.Release.Set(); }
        await tick;

        int[] threads = gate.Threads.ToArray();
        Assert.HasCount(2, threads);
        Assert.ContainsSingle(thread => thread == caller, threads);
        Assert.AreNotEqual(threads[0], threads[1]);
        Assert.AreEqual(1, gate.WorkerEntries);
    }

    [TestMethod]
    public void RunTick_WideStage_NoMethodRunsOnAThreadPoolThread()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(WideRecordingManager)], rules);
        var context = new UpdateContext();
        var poolThreads = new ConcurrentQueue<bool>();
        context.Set(poolThreads);

        RunOnOwnThread(() =>
        {
            for (int tick = 0; tick < 100; tick++) runtime.RunTick(rules, context);
        });

        Assert.HasCount(100 * WideRecordingManager.MethodCount, poolThreads);
        Assert.DoesNotContain(onPool => onPool, poolThreads, "An update method ran on a .NET thread-pool thread.");
    }

    [TestMethod]
    public void RunTick_MethodWaitsForAQueryWhileOtherMethodsAreQueued_Completes()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(QueryWaitingManager)], rules);
        var context = new UpdateContext();
        var counter = new QueryCounter();
        context.Set(counter);

        RunOnOwnThread(() =>
        {
            for (int tick = 0; tick < 200; tick++) runtime.RunTick(rules, context);
        });

        Assert.AreEqual(200L * QueryWaitingManager.MethodCount * QueryWaitingManager.Indices, counter.Visits);
    }

    [TestMethod]
    public void RunTick_SteadyState_AllocatesNothingOnCallingThread()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        using var runtime = UpdateRuntime.CreateFromTypes(
            [typeof(BaseStage), typeof(BeforeStage), typeof(InStage), typeof(AfterStage)], [typeof(EmptyPhaseManager)], rules);
        var context = new UpdateContext();
        for (int tick = 0; tick < 100; tick++) runtime.RunTick(rules, context);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int tick = 0; tick < 100; tick++) runtime.RunTick(rules, context);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(0L, allocated);
    }

    [TestMethod]
    public async Task RunTick_TwoMethodsFail_ThrowsBothFailures()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(TwoFailuresManager)], rules);
        using var gate = new UpdateGate(2);
        var context = new UpdateContext();
        context.Set(gate);

        Task tick = StartTick(runtime, rules, context);
        try { Assert.IsTrue(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken)); }
        finally { gate.Release.Set(); }
        AggregateException failure = await Assert.ThrowsExactlyAsync<AggregateException>(() => tick);

        Assert.AreSequenceEqual(["first failed", "second failed"], failure.InnerExceptions.Select(inner => inner.Message).ToArray(), SequenceOrder.InAnyOrder);
    }

    [TestMethod]
    public async Task After_descendant_of_before_stage_may_overlap_the_target()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        using var runtime = UpdateRuntime.CreateFromTypes(
            [typeof(BaseStage), typeof(BeforeStage), typeof(AfterBeforeStage)], [typeof(OverlapManager)], rules);
        using var gate = new UpdateGate(2);
        var context = new UpdateContext();
        context.Set(gate);

        Task tick = StartTick(runtime, rules, context);
        try { Assert.IsTrue(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken)); }
        finally { gate.Release.Set(); }
        await tick;
    }

    [TestMethod]
    public void Stage_with_two_relations_executes_once_after_both_bases()
    {
        var rules = new UpdatesRules(typeof(JoinBaseA), typeof(JoinBaseB));
        using var runtime = UpdateRuntime.CreateFromTypes(
            [typeof(JoinBaseA), typeof(JoinBaseB), typeof(JoinStage)], [typeof(JoinManager)], rules);
        var context = new UpdateContext();
        context.Set(new ConcurrentQueue<string>());

        runtime.RunTick(rules, context);

        Assert.AreSequenceEqual(["A", "B", "join"], context.Get<ConcurrentQueue<string>>().ToArray(), SequenceOrder.InAnyOrder);
        Assert.AreEqual("join", context.Get<ConcurrentQueue<string>>().Last());
    }

    [TestMethod]
    public void Profile_waiting_for_unrequested_base_is_rejected_at_startup()
    {
        var rules = new UpdatesRules(typeof(JoinBaseA));
        Assert.ThrowsExactly<InvalidOperationException>(() => UpdateRuntime.CreateFromTypes(
            [typeof(JoinBaseA), typeof(JoinBaseB), typeof(JoinStage)], [typeof(JoinManager)], rules));
    }

    [TestMethod]
    public void Related_stage_cannot_be_requested_as_a_base()
    {
        var rules = new UpdatesRules(typeof(BeforeStage));
        Assert.ThrowsExactly<InvalidOperationException>(() => UpdateRuntime.CreateFromTypes([typeof(BaseStage), typeof(BeforeStage)], [], rules));
    }

    [TestMethod]
    public void Missing_relation_target_is_rejected_at_startup()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        Assert.ThrowsExactly<InvalidOperationException>(() => UpdateRuntime.CreateFromTypes([typeof(BaseStage), typeof(OrphanStage)], [], rules));
    }

    [TestMethod]
    public void Relation_cycle_is_rejected_at_startup()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        Assert.ThrowsExactly<InvalidOperationException>(() => UpdateRuntime.CreateFromTypes([typeof(BaseStage), typeof(CycleA), typeof(CycleB)], [], rules));
    }

    [TestMethod]
    public void Duplicate_relation_is_rejected_at_startup()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        Assert.ThrowsExactly<InvalidOperationException>(() => UpdateRuntime.CreateFromTypes([typeof(BaseStage), typeof(DuplicateRelationStage)], [], rules));
    }

    [TestMethod]
    public void Invalid_update_signature_is_rejected_at_startup()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        Assert.ThrowsExactly<InvalidOperationException>(() => UpdateRuntime.CreateFromTypes([typeof(BaseStage)], [typeof(InvalidSignatureManager)], rules));
    }

    [TestMethod]
    public void Update_method_targeting_an_undeclared_stage_is_rejected_at_startup()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        Assert.ThrowsExactly<InvalidOperationException>(() => UpdateRuntime.CreateFromTypes([typeof(BaseStage)], [typeof(MissingStageManager)], rules));
    }

    [TestMethod]
    public void CreateFromTypes_UpdatesInNullStage_ThrowsNamingTheMethod()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() =>
            UpdateRuntime.CreateFromTypes([typeof(BaseStage)], [typeof(NullStageManager)], rules));
        Assert.Contains(nameof(NullStageManager), failure.Message);
    }

    [TestMethod]
    public void Inherited_update_method_is_rejected_at_startup()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        Assert.ThrowsExactly<InvalidOperationException>(() => UpdateRuntime.CreateFromTypes([typeof(BaseStage)], [typeof(InheritedUpdateManager)], rules));
    }

    [TestMethod]
    public async Task Overlapping_tick_is_rejected()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(BlockingManager)], rules);
        using var gate = new UpdateGate(1);
        var context = new UpdateContext();
        context.Set(gate);

        Task first = StartTick(runtime, rules, context);
        try
        {
            Assert.IsTrue(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
            Assert.ThrowsExactly<InvalidOperationException>(() => runtime.RunTick(rules, new UpdateContext()));
        }
        finally { gate.Release.Set(); }
        await first;
    }

    [TestMethod]
    public async Task Runtime_cannot_be_disposed_during_a_tick()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(BlockingManager)], rules);
        using var gate = new UpdateGate(1);
        var context = new UpdateContext();
        context.Set(gate);

        Task tick = StartTick(runtime, rules, context);
        try
        {
            Assert.IsTrue(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken));
            Assert.ThrowsExactly<InvalidOperationException>(runtime.Dispose);
        }
        finally { gate.Release.Set(); }
        await tick;
        runtime.Dispose();
    }

    [TestMethod]
    public void Dispose_Twice_ThrowsNamingTheRuntime()
    {
        var runtime = UpdateRuntime.CreateFromTypes([], []);
        runtime.Dispose();

        var failure = Assert.ThrowsExactly<ObjectDisposedException>(runtime.Dispose);

        Assert.AreEqual(typeof(UpdateRuntime).FullName, failure.ObjectName);
    }

    [TestMethod]
    public void RunTick_AfterDispose_ThrowsNamingTheRuntime()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [], rules);
        runtime.Dispose();

        var failure = Assert.ThrowsExactly<ObjectDisposedException>(() => runtime.RunTick(rules, new UpdateContext()));

        Assert.AreEqual(typeof(UpdateRuntime).FullName, failure.ObjectName);
    }

    [TestMethod]
    public async Task Failure_finishes_started_work_and_skips_in_stage()
    {
        var rules = new UpdatesRules(typeof(FailureStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(FailureStage), typeof(FailureInStage)], [typeof(FailingManager)], rules);
        using var gate = new UpdateGate(2);
        var context = new UpdateContext();
        context.Set(gate);

        Task tick = StartTick(runtime, rules, context);
        try { Assert.IsTrue(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken)); }
        finally { gate.Release.Set(); }

        Exception? failure = null;
        try { await tick; }
        catch (Exception exception) { failure = exception; }
        Assert.IsNotNull(failure);
        Assert.AreEqual(1, gate.Finished);
        Assert.AreEqual(0, gate.InStageCalls);
    }

    [TestMethod]
    public void Create_ClassWithUpdatesInMethodButMissingIsManager_ThrowsInvalidOperationException()
    {
        Assembly[] assemblies = SchemaAssemblies.Load("""
            [IsStage] public sealed class S;
            public sealed class ForgottenAttrManager
            {
                public ForgottenAttrManager(ManagerBag b) { }
                [UpdatesIn(typeof(S))] private void Tick(UpdateContext c) { }
            }
            """);
        var discovered = UpdateRuntime.Discover(assemblies);
        var stageType = assemblies[0].GetType("S", throwOnError: true)!;

        Assert.ThrowsExactly<InvalidOperationException>(() =>
        {
            using var runtime = UpdateRuntime.CreateFromTypes(discovered.Stages, discovered.Managers, new UpdatesRules(stageType));
        });
    }

    [TestMethod]
    public void Discovery_finds_stage_and_manager_in_another_loaded_assembly()
    {
        var declarations = UpdateRuntime.Discover([typeof(ModStage).Assembly]);
        Assert.Contains(typeof(ModStage), declarations.Stages);
        Assert.Contains(typeof(ModManager), declarations.Managers);
    }

    [TestMethod]
    public void Manager_from_another_assembly_runs_in_its_stage()
    {
        var rules = new UpdatesRules(typeof(ModStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ModStage)], [typeof(ModManager)], rules);
        var context = new UpdateContext();

        runtime.RunTick(rules, context);

        Assert.IsTrue(context.TryGet<ModMarker>(out _));
    }

    /// <summary>
    /// A captured tick carries its tick and stage markers. Other tests' ticks and jobs may land in the same capture, so only this
    /// profile's names are checked.
    /// </summary>
    [TestMethod]
    public void RunTick_WhileCaptured_MarksTheTickAndEachStage()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        using var runtime = UpdateRuntime.CreateFromTypes(
            [typeof(BaseStage), typeof(BeforeStage), typeof(InStage), typeof(AfterStage)], [typeof(PhaseManager)], rules);
        var context = new UpdateContext();
        context.Set(new ConcurrentQueue<string>());
        var handle = SchedulerProfiler.CaptureTicks(rules.ProfilerName, 1, 10_000);

        runtime.RunTick(rules, context);

        var capture = handle.GetCapture();
        var markers = capture.Markers.ToArray();
        var ticks = markers.Where(marker => marker.NameId == rules.ProfilerName.Id && marker.Kind is ProfileMarkerKind.TickStart or ProfileMarkerKind.TickEnd).ToArray();
        Assert.AreSequenceEqual(new[] { ProfileMarkerKind.TickStart, ProfileMarkerKind.TickEnd }, ticks.Select(static marker => marker.Kind).ToArray());
        Assert.AreEqual("BaseStage", capture.Names[rules.ProfilerName.Id]);
        Assert.AreEqual(1, ticks[0].Value);
        string[] stages = ["BeforeStage", "BaseStage", "InStage", "AfterStage"];
        foreach (var kind in new[] { ProfileMarkerKind.StageStart, ProfileMarkerKind.StageEnd })
        {
            var named = markers.Where(marker => marker.Kind == kind).Select(marker => capture.Names[marker.NameId]).ToArray();
            Assert.ContainsAll(stages, named);
        }
    }

    /// <summary>
    /// This tick runs on a thread that did not initialize the scheduler and so has no profiler lane: of two methods that must run at once only the one a
    /// worker runs is recorded. Other tests' methods may land in the same capture, so only this manager's names are counted.
    /// </summary>
    [TestMethod]
    public async Task RunTick_WhileCaptured_RecordsTheUpdateMethodAWorkerRuns()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(ConcurrentMethodManager)], rules);
        using var gate = new UpdateGate(2);
        var context = new UpdateContext();
        context.Set(gate);
        var handle = SchedulerProfiler.CaptureTicks(rules.ProfilerName, 1, 10_000);

        Task tick = StartTick(runtime, rules, context);
        try { Assert.IsTrue(gate.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.CancellationToken)); }
        finally { gate.Release.Set(); }
        await tick;

        var capture = handle.GetCapture();
        string[] recorded = capture.Lanes.SelectMany(static lane => lane.ToArray())
            .Where(static profileEvent => profileEvent.Kind == ProfileEventKind.UpdateMethod)
            .Select(profileEvent => capture.Names[profileEvent.NameId])
            .Where(static name => name.StartsWith("ConcurrentMethodManager.", StringComparison.Ordinal))
            .ToArray();
        Assert.HasCount(1, recorded);
        Assert.Contains(recorded[0], ["ConcurrentMethodManager.First", "ConcurrentMethodManager.Second"]);
    }

    [TestMethod]
    public void RunTick_OnTheMainThreadWhileCaptured_RecordsItsUpdateMethodsOnTheMainLane()
    {
        var rules = new UpdatesRules(typeof(BaseStage));
        using var runtime = UpdateRuntime.CreateFromTypes(
            [typeof(BaseStage), typeof(BeforeStage), typeof(InStage), typeof(AfterStage)], [typeof(PhaseThreadManager)], rules);
        var context = new UpdateContext();
        context.Set(new ConcurrentQueue<int>());

        var capture = CaptureTickOnMain(runtime, rules, context);

        string[] recorded = MainLane(capture, ProfileEventKind.UpdateMethod).Where(static name => name.StartsWith("PhaseThreadManager.", StringComparison.Ordinal)).ToArray();
        Assert.AreSequenceEqual(["PhaseThreadManager.Before", "PhaseThreadManager.Base", "PhaseThreadManager.In", "PhaseThreadManager.After"], recorded);
    }

    /// <summary>Whichever thread runs the second method, it is not finished when the main thread has run the first.</summary>
    [TestMethod]
    public void RunTick_MainThreadWaitsForTheTicksOtherMethods_RecordsAWaitNamedAfterTheProfile()
    {
        var rules = new UpdatesRules(typeof(ConcurrentStage));
        using var runtime = UpdateRuntime.CreateFromTypes([typeof(ConcurrentStage)], [typeof(SlowOffMainManager)], rules);
        using var mainFinished = new ManualResetEventSlim();
        var context = new UpdateContext();
        context.Set(mainFinished);

        var capture = CaptureTickOnMain(runtime, rules, context);

        Assert.AreSequenceEqual(["ConcurrentStage"], MainLane(capture, ProfileEventKind.Wait));
    }

    private static ProfileCapture CaptureTickOnMain(UpdateRuntime runtime, UpdatesRules rules, UpdateContext context) => Ecs.EcsTestHost.RunOnOwner(() =>
    {
        var handle = SchedulerProfiler.CaptureTicks(rules.ProfilerName, 1, 10_000);
        runtime.RunTick(rules, context);
        return handle.GetCapture();
    });

    /// <summary>The names of the main lane's events of one kind, in time order.</summary>
    private static string[] MainLane(ProfileCapture capture, ProfileEventKind kind) =>
        capture.Lanes[^1].ToArray().Where(profileEvent => profileEvent.Kind == kind).Select(profileEvent => capture.Names[profileEvent.NameId]).ToArray();

    /// <summary>Runs a tick on a thread of its own: the ticking thread runs a method itself, so a test that holds methods on a gate must not tick on its own thread.</summary>
    private static Task StartTick(UpdateRuntime runtime, UpdatesRules rules, UpdateContext context) => Task.Run(() => runtime.RunTick(rules, context));

    /// <summary>Runs <paramref name="action"/> on a new thread that is neither a scheduler worker nor a .NET pool thread, and rethrows its failure.</summary>
    private static void RunOnOwnThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        }) { IsBackground = true };
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(60)), "The ticks did not finish in time.");
        if (failure is not null) throw new AggregateException(failure);
    }

    [IsStage] private sealed class BaseStage;
    [IsStageThatUpdatesBefore(typeof(BaseStage))] private sealed class BeforeStage;
    [IsStageThatUpdatesIn(typeof(BaseStage))] private sealed class InStage;
    [IsStageThatUpdatesAfter(typeof(BaseStage))] private sealed class AfterStage;
    [IsStageThatUpdatesAfter(typeof(BeforeStage))] private sealed class AfterBeforeStage;
    [IsStage] private sealed class ConcurrentStage;
    [IsStage] private sealed class OtherConcurrentStage;
    [IsStage] private sealed class JoinBaseA;
    [IsStage] private sealed class JoinBaseB;
    [IsStageThatUpdatesAfter(typeof(JoinBaseA))]
    [IsStageThatUpdatesAfter(typeof(JoinBaseB))]
    private sealed class JoinStage;
    [IsStageThatUpdatesAfter(typeof(UnknownStage))] private sealed class OrphanStage;
    [IsStageThatUpdatesAfter(typeof(BaseStage))]
    [IsStageThatUpdatesAfter(typeof(BaseStage))]
    private sealed class DuplicateRelationStage;
    private sealed class UnknownStage;
    [IsStageThatUpdatesAfter(typeof(CycleB))] private sealed class CycleA;
    [IsStageThatUpdatesAfter(typeof(CycleA))] private sealed class CycleB;
    [IsStage] private sealed class FailureStage;
    [IsStageThatUpdatesIn(typeof(FailureStage))] private sealed class FailureInStage;

    [IsManager]
    private sealed class PhaseManager
    {
        public PhaseManager(ManagerBag managers) { }
        [UpdatesIn(typeof(BeforeStage))] private void Before(UpdateContext context) => context.Get<ConcurrentQueue<string>>().Enqueue("before");
        [UpdatesIn(typeof(BaseStage))] private void Base(UpdateContext context) => context.Get<ConcurrentQueue<string>>().Enqueue("base");
        [UpdatesIn(typeof(InStage))] private void In(UpdateContext context) => context.Get<ConcurrentQueue<string>>().Enqueue("in");
        [UpdatesIn(typeof(AfterStage))] private void After(UpdateContext context) => context.Get<ConcurrentQueue<string>>().Enqueue("after");
    }

    [IsManager]
    private sealed class PhaseThreadManager
    {
        public PhaseThreadManager(ManagerBag managers) { }
        [UpdatesIn(typeof(BeforeStage))] private void Before(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(BaseStage))] private void Base(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(InStage))] private void In(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(AfterStage))] private void After(UpdateContext context) => Record(context);
        private static void Record(UpdateContext context) => context.Get<ConcurrentQueue<int>>().Enqueue(Environment.CurrentManagedThreadId);
    }

    [IsManager]
    private sealed class EmptyPhaseManager
    {
        public EmptyPhaseManager(ManagerBag managers) { }
        [UpdatesIn(typeof(BeforeStage))] private void Before(UpdateContext context) { }
        [UpdatesIn(typeof(BaseStage))] private void Base(UpdateContext context) { }
        [UpdatesIn(typeof(InStage))] private void In(UpdateContext context) { }
        [UpdatesIn(typeof(AfterStage))] private void After(UpdateContext context) { }
    }

    [IsManager]
    private sealed class ThreadRecordingManager
    {
        public ThreadRecordingManager(ManagerBag managers) { }
        [UpdatesIn(typeof(ConcurrentStage))] private void Update(UpdateContext context) => context.Get<ConcurrentQueue<int>>().Enqueue(Environment.CurrentManagedThreadId);
    }

    [IsManager]
    private sealed class TwoFailuresManager
    {
        public TwoFailuresManager(ManagerBag managers) { }

        [UpdatesIn(typeof(ConcurrentStage))]
        private void First(UpdateContext context)
        {
            context.Get<UpdateGate>().EnterAndWait();
            throw new InvalidOperationException("first failed");
        }

        [UpdatesIn(typeof(ConcurrentStage))]
        private void Second(UpdateContext context)
        {
            context.Get<UpdateGate>().EnterAndWait();
            throw new InvalidOperationException("second failed");
        }
    }

    [IsManager]
    private sealed class ConcurrentMethodManager
    {
        public ConcurrentMethodManager(ManagerBag managers) { }
        [UpdatesIn(typeof(ConcurrentStage))] private void First(UpdateContext context) => context.Get<UpdateGate>().EnterAndWait();
        [UpdatesIn(typeof(ConcurrentStage))] private void Second(UpdateContext context) => context.Get<UpdateGate>().EnterAndWait();
    }

    [IsManager]
    private sealed class SlowOffMainManager
    {
        public SlowOffMainManager(ManagerBag managers) { }
        [UpdatesIn(typeof(ConcurrentStage))] private void First(UpdateContext context) => Run(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void Second(UpdateContext context) => Run(context);

        private static void Run(UpdateContext context)
        {
            var mainFinished = context.Get<ManualResetEventSlim>();
            if (!StarEcs.Scheduling.SchedulerWorker.IsWorkerOf(StarEcs.Scheduling.Scheduler.CurrentEngine!))
            {
                mainFinished.Set();
                return;
            }

            mainFinished.Wait();
            Thread.Sleep(100);
        }
    }

    [IsManager]
    private sealed class WideRecordingManager
    {
        public const int MethodCount = 8;
        public WideRecordingManager(ManagerBag managers) { }
        [UpdatesIn(typeof(ConcurrentStage))] private void M0(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M1(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M2(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M3(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M4(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M5(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M6(UpdateContext context) => Record(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M7(UpdateContext context) => Record(context);
        private static void Record(UpdateContext context) => context.Get<ConcurrentQueue<bool>>().Enqueue(Thread.CurrentThread.IsThreadPoolThread);
    }

    /// <summary>Every method runs a parallel loop and waits for it, so waiting methods may pick up the stage's other queued methods.</summary>
    [IsManager]
    private sealed class QueryWaitingManager
    {
        public const int MethodCount = 8;
        public const int Indices = 256;
        public QueryWaitingManager(ManagerBag managers) { }
        [UpdatesIn(typeof(ConcurrentStage))] private void M0(UpdateContext context) => Query(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M1(UpdateContext context) => Query(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M2(UpdateContext context) => Query(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M3(UpdateContext context) => Query(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M4(UpdateContext context) => Query(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M5(UpdateContext context) => Query(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M6(UpdateContext context) => Query(context);
        [UpdatesIn(typeof(ConcurrentStage))] private void M7(UpdateContext context) => Query(context);

        private static void Query(UpdateContext context)
        {
            QueryCounter counter = context.Get<QueryCounter>();
            StarEcs.Scheduling.Scheduler.ParallelFor(0, Indices, _ => Interlocked.Increment(ref counter.Visits));
        }
    }

    private sealed class QueryCounter
    {
        public long Visits;
    }

    [IsManager]
    private sealed class IndependentStageManager
    {
        public IndependentStageManager(ManagerBag managers) { }
        [UpdatesIn(typeof(ConcurrentStage))] private void First(UpdateContext context) => context.Get<UpdateGate>().EnterAndWait();
        [UpdatesIn(typeof(OtherConcurrentStage))] private void Second(UpdateContext context) => context.Get<UpdateGate>().EnterAndWait();
    }

    [IsManager]
    private sealed class OverlapManager
    {
        public OverlapManager(ManagerBag managers) { }
        [UpdatesIn(typeof(BaseStage))] private void Base(UpdateContext context) => context.Get<UpdateGate>().EnterAndWait();
        [UpdatesIn(typeof(AfterBeforeStage))] private void Tail(UpdateContext context) => context.Get<UpdateGate>().EnterAndWait();
    }

    [IsManager]
    private sealed class JoinManager
    {
        public JoinManager(ManagerBag managers) { }
        [UpdatesIn(typeof(JoinBaseA))] private void A(UpdateContext context) => context.Get<ConcurrentQueue<string>>().Enqueue("A");
        [UpdatesIn(typeof(JoinBaseB))] private void B(UpdateContext context) => context.Get<ConcurrentQueue<string>>().Enqueue("B");
        [UpdatesIn(typeof(JoinStage))] private void Join(UpdateContext context) => context.Get<ConcurrentQueue<string>>().Enqueue("join");
    }

    [IsManager]
    private sealed class BlockingManager
    {
        public BlockingManager(ManagerBag managers) { }
        [UpdatesIn(typeof(ConcurrentStage))] private void Update(UpdateContext context) => context.Get<UpdateGate>().EnterAndWait();
    }

    [IsManager]
    private sealed class FailingManager
    {
        public FailingManager(ManagerBag managers) { }
        [UpdatesIn(typeof(FailureStage))]
        private void Fail(UpdateContext context)
        {
            context.Get<UpdateGate>().EnterAndWait();
            throw new InvalidOperationException("update failed");
        }

        [UpdatesIn(typeof(FailureStage))]
        private void Finish(UpdateContext context)
        {
            var gate = context.Get<UpdateGate>();
            gate.EnterAndWait();
            Interlocked.Increment(ref gate.Finished);
        }

        [UpdatesIn(typeof(FailureInStage))]
        private void In(UpdateContext context) => Interlocked.Increment(ref context.Get<UpdateGate>().InStageCalls);
    }

    [IsManager]
    private sealed class InvalidSignatureManager
    {
        public InvalidSignatureManager(ManagerBag managers) { }
        [UpdatesIn(typeof(BaseStage))] private int Update(UpdateContext context) => 0;
    }

    [IsManager]
    private sealed class MissingStageManager
    {
        public MissingStageManager(ManagerBag managers) { }
        [UpdatesIn(typeof(UnknownStage))] private void Update(UpdateContext context) { }
    }

    [IsManager]
    private sealed class NullStageManager
    {
        public NullStageManager(ManagerBag managers) { }
        [UpdatesIn(null!)] private void Update(UpdateContext context) { }
    }

    private class UpdateManagerBase
    {
        [UpdatesIn(typeof(BaseStage))] protected void Update(UpdateContext context) { }
    }

    [IsManager]
    private sealed class InheritedUpdateManager : UpdateManagerBase
    {
        public InheritedUpdateManager(ManagerBag managers) { }
    }

    private sealed class UpdateGate(int count) : IDisposable
    {
        public CountdownEvent Entered { get; } = new(count);
        public ManualResetEventSlim Release { get; } = new(false);
        public int Finished;
        public int InStageCalls;
        public ConcurrentQueue<int> Threads { get; } = new();
        public int WorkerEntries;

        public void EnterAndWait()
        {
            Threads.Enqueue(Environment.CurrentManagedThreadId);
            if (StarEcs.Scheduling.Scheduler.CurrentEngine is { } engine && StarEcs.Scheduling.SchedulerWorker.IsWorkerOf(engine)) Interlocked.Increment(ref WorkerEntries);
            Entered.Signal();
            Release.Wait();
        }

        public void Dispose()
        {
            Entered.Dispose();
            Release.Dispose();
        }
    }

    public TestContext TestContext { get; set; }
}
