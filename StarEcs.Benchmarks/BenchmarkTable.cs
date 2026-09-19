using System.Globalization;

namespace StarEcs.Benchmarks;

internal readonly record struct BenchmarkResult(string Type, string Method, BenchmarkSchedulerMode? SchedulerMode, string Mean, double MeanNanoseconds);

internal static class BenchmarkTable
{
    internal static string Format(IReadOnlyList<BenchmarkResult> results)
    {
        var rows = results
            .GroupBy(result => (result.Type, result.Method))
            .Select(group => FormatRow(group.Key.Type, group.Key.Method, group.ToArray()))
            .ToArray();
        var table = new[] { new[] { "Type", "Method", "Mean Single Thread", "Parallel Speedup" } }
            .Concat(rows)
            .ToArray();
        var widths = Enumerable.Range(0, table[0].Length).Select(column => table.Max(row => row[column].Length)).ToArray();
        return string.Join(Environment.NewLine,
            new[] { FormatRow(table[0], widths), FormatRow(widths.Select(width => new string('-', width)), widths) }
                .Concat(rows.Select(row => FormatRow(row, widths))));
    }

    private static string[] FormatRow(string type, string method, BenchmarkResult[] results)
    {
        var single = results.Where(result => result.SchedulerMode is null or BenchmarkSchedulerMode.SingleThreaded).ToArray();
        var parallel = results.Where(result => result.SchedulerMode == BenchmarkSchedulerMode.Parallel).ToArray();
        if (single.Length != 1 || parallel.Length > 1)
        {
            throw new InvalidOperationException($"Benchmark {type}.{method} has {single.Length} single-threaded and {parallel.Length} parallel results.");
        }

        var speedup = parallel.Length == 0
            ? ""
            : (single[0].MeanNanoseconds / parallel[0].MeanNanoseconds).ToString("0.00x", CultureInfo.InvariantCulture);
        return [type, method, single[0].Mean, speedup];
    }

    private static string FormatRow(IEnumerable<string> values, int[] widths) => $"| {string.Join(" | ", values.Select((value, index) => value.PadRight(widths[index])))} |";
}
