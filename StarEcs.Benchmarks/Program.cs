using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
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

        using var benchmarkLock = BenchmarkLock.Acquire(BenchmarkLock.DefaultPath);
        var fast = args.Contains("--fast");
        args = [.. args.Where(arg => arg != "--fast")];
        if (args.Length == 0)
        {
            args = ["--filter", "*"];
        }

        var table = new BenchmarkTableEventProcessor();
        var config = ManualConfig.CreateEmpty()
            .AddColumnProvider(DefaultColumnProviders.Instance)
            .AddLogger(NullLogger.Instance)
            .AddAnalyser(DefaultConfig.Instance.GetAnalysers().ToArray())
            .AddValidator(DefaultConfig.Instance.GetValidators().ToArray())
            .AddEventProcessor(table)
            .HideColumns("Job", "OutlierMode")
            .WithSummaryStyle(SummaryStyle.Default.WithRatioStyle(RatioStyle.Trend))
            .WithOptions(ConfigOptions.JoinSummary | ConfigOptions.DisableLogFile);
        if (fast)
        {
            config.AddJob(BenchmarkJobs.FastMutator);
        }

        var summary = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config).Single();
        if (summary.HasCriticalValidationErrors)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, summary.ValidationErrors));
        }

        foreach (var report in summary.Reports)
        {
            _ = report.ResultStatistics ?? throw new InvalidOperationException($"Benchmark {report.BenchmarkCase.DisplayInfo} produced no statistics.");
        }

        table.ValidateComplete();
    }
}
