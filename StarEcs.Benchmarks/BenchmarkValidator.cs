namespace StarEcs.Benchmarks;

internal static class BenchmarkValidator
{
    internal static void ValidateAll()
    {
        ValidateTableFormatting();
        ValidateUnevenDistribution();

        var singleThreadedScheduler = SchedulerBenchmarkScenario.RunValidation(BenchmarkSchedulerMode.SingleThreaded);
        var parallelScheduler = SchedulerBenchmarkScenario.RunValidation(BenchmarkSchedulerMode.Parallel);
        if (singleThreadedScheduler != parallelScheduler)
        {
            throw new InvalidOperationException($"Scheduler workload mismatch: {singleThreadedScheduler} != {parallelScheduler}.");
        }

        var singleThreadedEcs = EcsUsageScenario.RunValidation(BenchmarkSchedulerMode.SingleThreaded);
        var parallelEcs = EcsUsageScenario.RunValidation(BenchmarkSchedulerMode.Parallel);
        if (singleThreadedEcs != parallelEcs)
        {
            throw new InvalidOperationException($"ECS workload mismatch: {singleThreadedEcs} != {parallelEcs}.");
        }

        if (parallelEcs.LiveCount != 65_536 || parallelEcs.ReplacedCount != 256)
        {
            throw new InvalidOperationException($"ECS validation observed {parallelEcs.LiveCount} live entities and {parallelEcs.ReplacedCount} replacements.");
        }

        Console.WriteLine($"Validated scheduler checksum {parallelScheduler} and ECS checksum {parallelEcs} in both scheduler modes.");
    }

    private static void ValidateTableFormatting()
    {
        var single = new BenchmarkResult("Queries", "Dense", BenchmarkSchedulerMode.SingleThreaded, 100_000_000);
        var parallel = new BenchmarkResult("Queries", "Dense", BenchmarkSchedulerMode.Parallel, 10_000_000);
        if (BenchmarkTable.TryFormatRow([single], expectsParallel: true) is not null)
        {
            throw new InvalidOperationException("Benchmark table emitted a scheduler comparison before both modes completed.");
        }

        var rows = new[] {
            BenchmarkTable.TryFormatRow([single, parallel], expectsParallel: true),
            BenchmarkTable.TryFormatRow([new("Mutations", "Replay", null, 2_200)], expectsParallel: false),
        };
        var table = string.Join(Environment.NewLine, new[] { BenchmarkTable.Header }.Concat(rows));
        var expected = string.Join(Environment.NewLine,
            "| Type                     | Method                           | Mean Single Thread | Parallel Speedup |",
            "| ------------------------ | -------------------------------- | ------------------ | ---------------- |",
            "| Queries                  | Dense                            | 100 ms             | 10.00x           |",
            "| Mutations                | Replay                           | 2.2 µs             |                  |");
        if (table != expected ||
            BenchmarkTable.FormatMean(999) != "999 ns" ||
            BenchmarkTable.FormatMean(9_940) != "9.9 µs" ||
            BenchmarkTable.FormatMean(9_990) != "10 µs" ||
            BenchmarkTable.FormatMean(10_490) != "10 µs" ||
            BenchmarkTable.FormatMean(1_000_000_000) != "1.0 s")
        {
            throw new InvalidOperationException($"Benchmark table formatting mismatch.{Environment.NewLine}{table}");
        }
    }

    private static void ValidateUnevenDistribution()
    {
        long firstQuarter = 0;
        long lastQuarter = 0;
        for (uint index = 0; index < 16_384; index++)
        {
            firstQuarter += BenchmarkHelper.UnevenLoadIterations(index);
            lastQuarter += BenchmarkHelper.UnevenLoadIterations(index + 49_152);
        }

        if (lastQuarter < firstQuarter * 4)
        {
            throw new InvalidOperationException($"Uneven workload is too balanced across contiguous ranges: {firstQuarter} versus {lastQuarter} iterations.");
        }
    }
}
