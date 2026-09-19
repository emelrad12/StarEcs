using BenchmarkDotNet.EventProcessors;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace StarEcs.Benchmarks;

internal sealed class BenchmarkTableEventProcessor : EventProcessor
{
    private readonly Dictionary<(string Type, string Method), bool> _expectsParallel = [];
    private readonly HashSet<(string Type, string Method)> _printed = [];
    private readonly Dictionary<(string Type, string Method), List<BenchmarkResult>> _results = [];

    public override void OnStartRunStage()
    {
        Console.WriteLine(BenchmarkTable.Header);
        Console.Out.Flush();
    }

    public override void OnStartRunBenchmarksInType(Type type, IReadOnlyList<BenchmarkCase> benchmarks)
    {
        foreach (var group in benchmarks.GroupBy(GetKey))
        {
            _expectsParallel[group.Key] = group.Any(benchmark => benchmark.Parameters.Items.Any(parameter => parameter.Name == nameof(EcsUsageBenchmarks.SchedulerMode)));
        }
    }

    public override void OnEndRunBenchmark(BenchmarkCase benchmarkCase, BenchmarkReport report)
    {
        if (report.ResultStatistics is not { } statistics)
        {
            return;
        }

        var key = GetKey(benchmarkCase);
        if (!_results.TryGetValue(key, out var results))
        {
            results = [];
            _results.Add(key, results);
        }

        results.Add(new(key.Type, key.Method, GetSchedulerMode(benchmarkCase), statistics.Mean));
        if (!_printed.Contains(key) && BenchmarkTable.TryFormatRow(results, _expectsParallel[key]) is { } row)
        {
            Console.WriteLine(row);
            Console.Out.Flush();
            _printed.Add(key);
        }
    }

    internal void ValidateComplete()
    {
        var missing = _expectsParallel.Keys.Where(key => !_printed.Contains(key)).Select(key => $"{key.Type}.{key.Method}").ToArray();
        if (missing.Length != 0)
        {
            throw new InvalidOperationException($"Benchmark table is missing completed comparisons: {string.Join(", ", missing)}.");
        }
    }

    private static (string Type, string Method) GetKey(BenchmarkCase benchmarkCase) =>
        (benchmarkCase.Descriptor.Type.Name, benchmarkCase.Descriptor.WorkloadMethod.Name);

    private static BenchmarkSchedulerMode? GetSchedulerMode(BenchmarkCase benchmarkCase) =>
        benchmarkCase.Parameters[nameof(EcsUsageBenchmarks.SchedulerMode)] is BenchmarkSchedulerMode mode ? mode : null;
}
