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
        var table = BenchmarkTable.Format([
            new("Queries", "Dense", BenchmarkSchedulerMode.SingleThreaded, "100 ms", 100),
            new("Queries", "Dense", BenchmarkSchedulerMode.Parallel, "10 ms", 10),
            new("Mutations", "Replay", null, "5 ms", 5),
        ]);
        var expected = string.Join(Environment.NewLine,
            "| Type      | Method | Mean Single Thread | Parallel Speedup |",
            "| --------- | ------ | ------------------ | ---------------- |",
            "| Queries   | Dense  | 100 ms             | 10.00x           |",
            "| Mutations | Replay | 5 ms               |                  |");
        if (table != expected)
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
