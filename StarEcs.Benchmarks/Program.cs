using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace StarEcs.Benchmarks;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args is ["--validate-workloads"])
        {
            BenchmarkValidator.ValidateAll();
            return;
        }

        if (args.Length == 0)
        {
            args = ["--filter", "*"];
        }

        var config = ManualConfig.CreateEmpty()
            .AddColumnProvider(DefaultColumnProviders.Instance)
            .AddLogger(NullLogger.Instance)
            .AddAnalyser(DefaultConfig.Instance.GetAnalysers().ToArray())
            .AddValidator(DefaultConfig.Instance.GetValidators().ToArray())
            .HideColumns("Job", "OutlierMode")
            .AddJob(Job.Default
                .WithStrategy(RunStrategy.Monitoring)
                .WithLaunchCount(1)
                .WithWarmupCount(1)
                .WithIterationCount(2)
                .WithInvocationCount(1)
                .WithUnrollFactor(1))
            .WithSummaryStyle(SummaryStyle.Default.WithRatioStyle(RatioStyle.Trend))
            .WithOptions(ConfigOptions.JoinSummary | ConfigOptions.DisableLogFile);
        var summary = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config).Single();
        if (summary.HasCriticalValidationErrors)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, summary.ValidationErrors));
        }

        var meanColumn = summary.Table.Columns.Single(column => column.Header == "Mean");
        var results = summary.Reports.Select((report, index) =>
        {
            BenchmarkSchedulerMode? schedulerMode = report.BenchmarkCase.Parameters[nameof(EcsUsageBenchmarks.SchedulerMode)] is BenchmarkSchedulerMode mode ? mode : null;
            var statistics = report.ResultStatistics ?? throw new InvalidOperationException($"Benchmark {report.BenchmarkCase.DisplayInfo} produced no statistics.");
            return new BenchmarkResult(
                report.BenchmarkCase.Descriptor.Type.Name,
                report.BenchmarkCase.Descriptor.WorkloadMethod.Name,
                schedulerMode,
                meanColumn.Content[index],
                statistics.Mean);
        }).ToArray();
        Console.WriteLine(BenchmarkTable.Format(results));
    }
}
