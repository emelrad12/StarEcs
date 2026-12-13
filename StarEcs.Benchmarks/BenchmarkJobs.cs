using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;

namespace StarEcs.Benchmarks;

/// <summary>
/// Runtime settings every benchmark job uses, so a result does not depend on how far the runtime's adaptive optimizations got (entity tags spec C22). The
/// game keeps the runtime's defaults, including dynamic PGO.
/// </summary>
/// <remarks>
/// BenchmarkDotNet measures in a child process that runs its own generated project, which does not get this project's runtimeconfig settings, so the
/// settings travel as environment variables. The project file sets the first two as well, for <c>--validate-workloads</c>, which runs in this process.
/// </remarks>
internal static class BenchmarkJobs
{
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
        .WithFixedCodeGeneration());
}

/// <summary>Warms up to steady state and measures many invocations per iteration, for comparisons the quick job's two invocations cannot settle (C21).</summary>
public sealed class SteadyStateConfig : ManualConfig
{
    public SteadyStateConfig() => AddJob(Job.Default.WithStrategy(RunStrategy.Throughput).WithWarmupCount(5).WithIterationCount(15).WithFixedCodeGeneration());
}
