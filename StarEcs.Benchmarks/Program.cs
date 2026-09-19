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

        PrintTable(summary.Table);
    }

    private static void PrintTable(SummaryTable table)
    {
        var columns = table.Columns.Where(column => column.NeedToShow).ToArray();
        var widths = columns.Select(column => Math.Max(column.Header.Length, column.Content.Max(value => value.Length))).ToArray();
        PrintRow(columns.Select(column => column.Header), widths);
        PrintRow(widths.Select(width => new string('-', width)), widths);
        for (var row = 0; row < table.FullContent.Length; row++)
        {
            PrintRow(columns.Select(column => column.Content[row]), widths);
        }
    }

    private static void PrintRow(IEnumerable<string> values, int[] widths) => Console.WriteLine($"| {string.Join(" | ", values.Select((value, index) => value.PadRight(widths[index])))} |");
}
