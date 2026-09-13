using StarEcs.Scheduling;
using ProductionScheduler = StarEcs.Scheduling.Scheduler;

namespace StarEcs.Benchmarks.Workloads;

internal static class FrameScenarioValidator
{
    private const int MinimumStages = 6;
    private const int MinimumJobsPerFrame = 4_096;
    private const int MaximumStateSizeInBytes = 8 * 1_024 * 1_024;
    private const int ExpectedSystemCount = 40;

    internal static void ValidateAll()
    {
        var kinds = Enum.GetValues<FrameScenarioKind>();
        if (kinds.Length != 5)
        {
            throw new InvalidOperationException($"Expected exactly five frame scenarios, found {kinds.Length}.");
        }

        var callbacks = new HashSet<nint>();
        var systemCount = 0;
        foreach (var kind in kinds)
        {
            systemCount += Validate(kind, callbacks);
        }

        if (systemCount != ExpectedSystemCount)
        {
            throw new InvalidOperationException(
                $"Expected {ExpectedSystemCount} ECS systems across the scenarios, found {systemCount}.");
        }

        Console.WriteLine($"Validated {systemCount} distinct ECS systems across {kinds.Length} scenarios.");
    }

    private static int Validate(FrameScenarioKind kind, HashSet<nint> callbacks)
    {
        var reference = FrameScenarioFactory.Create(kind);
        ValidateDefinition(reference);

        foreach (var stage in reference.Stages)
        {
            if (!callbacks.Add(stage.ExecuteAddress))
            {
                throw new InvalidOperationException(
                    $"{kind} system {stage.Name} reuses another scenario's callback.");
            }
        }

        using var singleThreaded = new ProductionScheduler(SchedulerFeatures.SingleThreaded);
        FrameRunner.Run(singleThreaded, reference);
        var expectedHash = reference.StateHash();

        var candidate = FrameScenarioFactory.Create(kind);
        const SchedulerFeatures features = SchedulerFeatures.Direct | SchedulerFeatures.Concurrent;
        using var scheduler = new ProductionScheduler(
            features,
            workerCount: Math.Min(4, Environment.ProcessorCount));
        FrameRunner.Run(scheduler, candidate);

        var actualHash = candidate.StateHash();
        if (actualHash != expectedHash)
        {
            throw new InvalidOperationException(
                $"{kind} produced 0x{actualHash:X16} with {features}; expected 0x{expectedHash:X16}.");
        }

        Console.WriteLine(
            $"{kind}: {reference.Stages.Length} systems, {reference.JobsPerFrame:N0} jobs/frame, " +
            $"{reference.StateSizeInBytes / 1_024.0:N1} KiB state, hash 0x{expectedHash:X16}");
        return reference.Stages.Length;
    }

    private static void ValidateDefinition(FrameScenario scenario)
    {
        if (scenario.Stages.Length < MinimumStages)
        {
            throw new InvalidOperationException(
                $"{scenario.Kind} has {scenario.Stages.Length} systems; expected at least {MinimumStages}.");
        }

        if (scenario.JobsPerFrame < MinimumJobsPerFrame)
        {
            throw new InvalidOperationException(
                $"{scenario.Kind} has only {scenario.JobsPerFrame} jobs per frame.");
        }

        if (scenario.StateSizeInBytes is <= 0 or > MaximumStateSizeInBytes)
        {
            throw new InvalidOperationException(
                $"{scenario.Kind} state is {scenario.StateSizeInBytes:N0} bytes; expected 1-{MaximumStateSizeInBytes:N0}.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var callbacks = new HashSet<nint>();
        foreach (var stage in scenario.Stages)
        {
            if (!names.Add(stage.Name))
            {
                throw new InvalidOperationException($"{scenario.Kind} repeats system name {stage.Name}.");
            }

            if (!callbacks.Add(stage.ExecuteAddress))
            {
                throw new InvalidOperationException(
                    $"{scenario.Kind} reuses the callback for {stage.Name}; each system must model distinct work.");
            }
        }
    }
}
