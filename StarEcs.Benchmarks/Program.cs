using StarEcs.Benchmarks.Implementations.ConcurrentQueueScheduler;
using StarEcs.Benchmarks.Implementations.DirectThreadScheduler;
using StarEcs.Benchmarks.Implementations.HybridScheduler;

namespace StarEcs.Benchmarks;

internal static class Program
{
    private const int TrialCount = 100;
    private const int WorkerShutdownMilliseconds = 250;
    private const int DirectQueueCapacity = 8;
    private static readonly int[] JobCounts = [10, 50, 1_000, 30_000];

    private static void Main()
    {
        Thread.CurrentThread.Priority = ThreadPriority.Highest;

        var logicalProcessorCount = Environment.ProcessorCount;
        Console.WriteLine($"Runtime: {Environment.Version}; OS: {Environment.OSVersion}; logical processors: {logicalProcessorCount}");
        Console.WriteLine($"Benchmark and worker thread priority: {ThreadPriority.Highest}");
        Console.WriteLine($"Each implementation runs in isolation and reports the fastest of {TrialCount} runs.");
        Console.WriteLine();

        RunBenchmarks(logicalProcessorCount);

        Console.WriteLine("Results are topology- and load-dependent; rerun on the target hardware in an otherwise idle process.");
    }

    private static void RunBenchmarks(int workerCount)
    {
        Console.WriteLine($"Requested workers: {workerCount} (all logical processors)");

        BenchmarkMeasurement[,] concurrentQueueResults;
        using (var concurrentQueue = new ConcurrentQueueSchedulerBenchmark(workerCount))
        {
            Console.WriteLine($"ConcurrentQueue: {concurrentQueue.WorkerCount} workers; affinity {concurrentQueue.AffinityDescription}");
            concurrentQueueResults = RunAll(concurrentQueue);
        }

        Thread.Sleep(WorkerShutdownMilliseconds);

        BenchmarkMeasurement[,] directThreadResults;
        using (var directThread = new DirectThreadSchedulerBenchmark(workerCount, DirectQueueCapacity))
        {
            Console.WriteLine($"DirectThread: {directThread.WorkerCount} workers; {directThread.QueueCapacity} queue slots/worker; affinity {directThread.AffinityDescription}");
            directThreadResults = RunAll(directThread);
        }

        Thread.Sleep(WorkerShutdownMilliseconds);

        BenchmarkMeasurement[,] hybridResults;
        using (var hybrid = new HybridSchedulerBenchmark(workerCount, DirectQueueCapacity))
        {
            Console.WriteLine($"Hybrid: {hybrid.WorkerCount} workers; {hybrid.DirectQueueCapacity} direct queue slots/worker; affinity {hybrid.AffinityDescription}");
            hybridResults = RunAll(hybrid);
        }

        PrintAll(concurrentQueueResults, directThreadResults, hybridResults);
        Thread.Sleep(WorkerShutdownMilliseconds);
    }

    private static BenchmarkMeasurement[,] RunAll(ISchedulerBenchmark benchmark)
    {
        benchmark.RunAndWait(1_000, BenchmarkWorkload.Empty);
        benchmark.RunAndWait(100, BenchmarkWorkload.Uneven);

        var workloads = Enum.GetValues<BenchmarkWorkload>();
        var results = new BenchmarkMeasurement[workloads.Length, JobCounts.Length];

        for (var workloadIndex = 0; workloadIndex < workloads.Length; workloadIndex++)
        {
            var workload = workloads[workloadIndex];

            for (var jobCountIndex = 0; jobCountIndex < JobCounts.Length; jobCountIndex++)
            {
                var trials = new BenchmarkMeasurement[TrialCount];
                for (var trial = 0; trial < TrialCount; trial++)
                {
                    trials[trial] = benchmark.RunAndWait(JobCounts[jobCountIndex], workload);
                }

                results[workloadIndex, jobCountIndex] = Fastest(trials);
            }
        }

        return results;
    }

    private static void PrintAll(
        BenchmarkMeasurement[,] concurrentQueue,
        BenchmarkMeasurement[,] directThread,
        BenchmarkMeasurement[,] hybrid)
    {
        const int columnWidth = 20;
        var empty = (int)BenchmarkWorkload.Empty;
        var uneven = (int)BenchmarkWorkload.Uneven;

        Console.WriteLine(
            $"{"jobs",8} | " +
            $"{"concurrent empty",columnWidth} | {"concurrent uneven",columnWidth} | " +
            $"{"direct empty",columnWidth} | {"direct uneven",columnWidth} | " +
            $"{"hybrid empty",columnWidth} | {"hybrid uneven",columnWidth}");

        for (var jobCountIndex = 0; jobCountIndex < JobCounts.Length; jobCountIndex++)
        {
            Console.WriteLine(
                $"{JobCounts[jobCountIndex],8:N0} | " +
                $"{concurrentQueue[empty, jobCountIndex].JobsPerSecond,columnWidth:N0} | " +
                $"{concurrentQueue[uneven, jobCountIndex].JobsPerSecond,columnWidth:N0} | " +
                $"{directThread[empty, jobCountIndex].JobsPerSecond,columnWidth:N0} | " +
                $"{directThread[uneven, jobCountIndex].JobsPerSecond,columnWidth:N0} | " +
                $"{hybrid[empty, jobCountIndex].JobsPerSecond,columnWidth:N0} | " +
                $"{hybrid[uneven, jobCountIndex].JobsPerSecond,columnWidth:N0}");
        }
    }

    private static BenchmarkMeasurement Fastest(BenchmarkMeasurement[] measurements)
    {
        var fastest = measurements[0];
        for (var index = 1; index < measurements.Length; index++)
        {
            if (measurements[index].Elapsed < fastest.Elapsed)
            {
                fastest = measurements[index];
            }
        }

        return fastest;
    }

}
