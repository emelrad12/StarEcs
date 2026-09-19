using System.Globalization;

namespace StarEcs.Benchmarks;

internal readonly record struct BenchmarkResult(string Type, string Method, BenchmarkSchedulerMode? SchedulerMode, double MeanNanoseconds);

internal static class BenchmarkTable
{
    private static readonly int[] Widths = [24, 32, 18, 16];

    internal static string Header { get; } = string.Join(Environment.NewLine,
        FormatRow(["Type", "Method", "Mean Single Thread", "Parallel Speedup"]),
        FormatRow(Widths.Select(width => new string('-', width))));

    internal static string FormatMean(double nanoseconds)
    {
        var (value, unit) = nanoseconds switch
        {
            >= 1_000_000_000 => (nanoseconds / 1_000_000_000, "s"),
            >= 1_000_000 => (nanoseconds / 1_000_000, "ms"),
            >= 1_000 => (nanoseconds / 1_000, "µs"),
            _ => (nanoseconds, "ns"),
        };
        var rounded = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        return $"{value.ToString(rounded < 10 ? "0.0" : "0", CultureInfo.InvariantCulture)} {unit}";
    }

    internal static string? TryFormatRow(IReadOnlyList<BenchmarkResult> results, bool expectsParallel)
    {
        var single = results.Where(result => result.SchedulerMode is null or BenchmarkSchedulerMode.SingleThreaded).ToArray();
        var parallel = results.Where(result => result.SchedulerMode == BenchmarkSchedulerMode.Parallel).ToArray();
        if (single.Length > 1 || parallel.Length > 1)
        {
            throw new InvalidOperationException($"Benchmark {results[0].Type}.{results[0].Method} has {single.Length} single-threaded and {parallel.Length} parallel results.");
        }

        if (single.Length == 0 || expectsParallel && parallel.Length == 0)
        {
            return null;
        }

        var speedup = parallel.Length == 0
            ? ""
            : (single[0].MeanNanoseconds / parallel[0].MeanNanoseconds).ToString("0.00x", CultureInfo.InvariantCulture);
        return FormatRow([single[0].Type, single[0].Method, FormatMean(single[0].MeanNanoseconds), speedup]);
    }

    private static string FormatRow(IEnumerable<string> values) => $"| {string.Join(" | ", values.Select((value, index) => value.PadRight(Widths[index])))} |";
}
