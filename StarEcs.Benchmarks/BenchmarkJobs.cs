using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using Perfolizer.Horology;

namespace StarEcs.Benchmarks;

/// <summary>
/// Runtime settings every benchmark job uses, so a result does not depend on how far the runtime's adaptive optimizations got (entity tags spec C22). The
/// game keeps the runtime's defaults, including dynamic PGO.
/// </summary>
/// <remarks>
/// BenchmarkDotNet measures in a child process that runs its own generated project, which does not get this project's runtimeconfig settings, so the
/// settings travel as environment variables. The project file sets the first two as well, for <c>--validate-workloads</c> and <c>--fast</c>, which run in
/// this process.
/// </remarks>
internal static class BenchmarkJobs
{
    /// <summary>
    /// What <c>--fast</c> applies to every class's job: measure in this process, so BenchmarkDotNet builds and starts no child project, at the quick job's
    /// counts with short iterations. Rough numbers in seconds: earlier cases warm this process's JIT and GC, framework code keeps its ReadyToRun images, and a
    /// steady-state class measures two 100 ms iterations instead of fifteen.
    /// </summary>
    internal static Job FastMutator { get; } = Job.Default
        .WithToolchain(InProcessEmitToolchain.Default)
        .WithWarmupCount(1)
        .WithIterationCount(2)
        .WithIterationTime(TimeInterval.FromMilliseconds(100))
        .DontEnforcePowerPlan()
        .AsMutator();

    internal static Job WithFixedCodeGeneration(this Job job) => job.WithEnvironmentVariables(
        // No profile-guided recompilation.
        new EnvironmentVariable("DOTNET_TieredPGO", "0"),
        // Every method is fully optimized when first compiled: no Tier0 start, no on-stack replacement, no recompilation partway through a run.
        new EnvironmentVariable("DOTNET_TieredCompilation", "0"),
        // Framework code is compiled by the same JIT as ours instead of running its precompiled ReadyToRun images.
        new EnvironmentVariable("DOTNET_ReadyToRun", "0"));
}

/// <summary>
/// The quick job most benchmark classes use: two measured iterations of a single invocation each, after one warmup. Every class names its job, and the
/// global config names none, because BenchmarkDotNet keeps a global job's settings even for a class that declares its own.
/// </summary>
public sealed class QuickJobConfig : ManualConfig
{
    public QuickJobConfig() => AddJob(Job.Default
        .WithStrategy(RunStrategy.Monitoring)
        .WithLaunchCount(1)
        .WithWarmupCount(1)
        .WithIterationCount(2)
        .WithInvocationCount(1)
        .WithUnrollFactor(1)
        .DontEnforcePowerPlan()
        .WithFixedCodeGeneration());
}

/// <summary>
/// A steady state measured in three processes, for benchmarks whose result depends on the process, such as where their arrays were allocated: one
/// process can land on a slow layout and another on a fast one, so the mean covers both (columnar components spec, measurements).
/// </summary>
public sealed class MultiLaunchSteadyStateConfig : ManualConfig
{
    public MultiLaunchSteadyStateConfig() => AddJob(Job.Default.WithStrategy(RunStrategy.Throughput).WithLaunchCount(3).WithWarmupCount(3).WithIterationCount(10)
        .WithIterationTime(TimeInterval.FromMilliseconds(100)).DontEnforcePowerPlan().WithFixedCodeGeneration());
}

/// <summary>
/// Warms up to steady state and measures 100 ms iterations until the relative error is within 2% (6 to 30 iterations), for comparisons the quick job's
/// two invocations cannot settle (C21).
/// </summary>
public sealed class SteadyStateConfig : ManualConfig
{
    public SteadyStateConfig() => AddJob(Job.Default.WithStrategy(RunStrategy.Throughput).WithWarmupCount(2)
        .WithIterationTime(TimeInterval.FromMilliseconds(100)).WithMinIterationCount(6).WithMaxIterationCount(30).WithMaxRelativeError(0.02)
        .DontEnforcePowerPlan().WithFixedCodeGeneration());
}
