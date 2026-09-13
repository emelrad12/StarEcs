using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Perfolizer.Mathematics.OutlierDetection;
using StarEcs.Benchmarks.Workloads;
using StarEcs.Scheduling;
using ProductionScheduler = StarEcs.Scheduling.Scheduler;

namespace StarEcs.Benchmarks;

[MemoryDiagnoser]
[MedianColumn]
[MinColumn]
[MaxColumn]
[Outliers(OutlierMode.DontRemove)]
[SimpleJob(RunStrategy.Monitoring, launchCount: 1, warmupCount: 2, iterationCount: 5, invocationCount: 1)]
public class EcsFrameBenchmarks
{
    private FrameScenario _scenario = null!;
    private ProductionScheduler _scheduler = null!;

    [Params(
        FrameScenarioKind.MovementAndPhysics,
        FrameScenarioKind.CrowdedCombat,
        FrameScenarioKind.AgentAi,
        FrameScenarioKind.Economy,
        FrameScenarioKind.RenderPreparation)]
    public FrameScenarioKind Scenario { get; set; }

    [GlobalSetup(Target = nameof(SingleThreaded))]
    public void SetupSingleThreaded()
    {
        Setup(SchedulerFeatures.SingleThreaded);
    }

    [GlobalSetup(Target = nameof(Scheduler))]
    public void SetupScheduler()
    {
        Setup(SchedulerFeatures.Direct | SchedulerFeatures.Concurrent);
    }

    [Benchmark(Baseline = true)]
    public ulong SingleThreaded()
    {
        return FrameRunner.Run(_scheduler, _scenario);
    }

    [Benchmark]
    public ulong Scheduler() => FrameRunner.Run(_scheduler, _scenario);

    [GlobalCleanup]
    public void Cleanup()
    {
        _scheduler.Dispose();
    }

    private void Setup(SchedulerFeatures features)
    {
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        _scenario = FrameScenarioFactory.Create(Scenario);
        _scheduler = new ProductionScheduler(features, Environment.ProcessorCount);

        if (_scheduler.WorkerCount != 0)
        {
            WorkerThreadPriority.SetHighest(_scheduler, _scheduler.WorkerCount);
        }
    }
}
