using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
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

        var config = DefaultConfig.Instance.WithSummaryStyle(
            SummaryStyle.Default.WithRatioStyle(RatioStyle.Trend));
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);
    }
}
