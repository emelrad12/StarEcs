using StarEcs.Benchmarks.Implementations.ConcurrentQueueScheduler;
using StarEcs.Benchmarks.Implementations.DirectThreadScheduler;
using StarEcs.Benchmarks.Implementations.HybridScheduler;

namespace StarEcs.Benchmarks;

internal static class Program
{
    private const int TrialCount = 100;
    private const int TrialsPerBatch = 5;
    private const int WorkerShutdownMilliseconds = 250;
    private const int DirectQueueCapacity = 8;
    private static readonly int[] JobCounts = [10, 50, 1_000, 30_000];

    private static void Main()
    {
        Thread.CurrentThread.Priority = ThreadPriority.Highest;

        var logicalProcessorCount = Environment.ProcessorCount;
        if (TrialCount % TrialsPerBatch != 0)
        {
            throw new InvalidOperationException($"TrialCount must be a multiple of {TrialsPerBatch}.");
        }

        Console.WriteLine($"Runtime: {Environment.Version}; OS: {Environment.OSVersion}; logical processors: {logicalProcessorCount}");
        Console.WriteLine($"Benchmark and worker thread priority: {ThreadPriority.Highest}");
        Console.WriteLine($"Implementations run in isolated warmed batches of {TrialsPerBatch} trials and report the fastest of {TrialCount} runs.");
        Console.WriteLine();

        RunBenchmarks(logicalProcessorCount);

        Console.WriteLine("Results are topology- and load-dependent; rerun on the target hardware in an otherwise idle process.");
    }

    private static void RunBenchmarks(int workerCount)
    {
        Console.WriteLine($"Requested workers: {workerCount} (all logical processors)");

        var workloads = Enum.GetValues<BenchmarkWorkload>();
        var concurrentQueueTrials = new BenchmarkMeasurement[workloads.Length, JobCounts.Length, TrialCount];
        var directThreadTrials = new BenchmarkMeasurement[workloads.Length, JobCounts.Length, TrialCount];
        var hybridTrials = new BenchmarkMeasurement[workloads.Length, JobCounts.Length, TrialCount];

        for (var batchStart = 0; batchStart < TrialCount; batchStart += TrialsPerBatch)
        {
            using (var concurrentQueue = new ConcurrentQueueSchedulerBenchmark(workerCount))
            {
                if (batchStart == 0)
                {
                    Console.WriteLine($"ConcurrentQueue: {concurrentQueue.WorkerCount} workers; affinity {concurrentQueue.AffinityDescription}");
                }

                WarmUp(concurrentQueue);
                RunBatch(concurrentQueue, concurrentQueueTrials, workloads, batchStart);
            }

            Thread.Sleep(WorkerShutdownMilliseconds);

            using (var directThread = new DirectThreadSchedulerBenchmark(workerCount, DirectQueueCapacity))
            {
                if (batchStart == 0)
                {
                    Console.WriteLine($"DirectThread: {directThread.WorkerCount} workers; {directThread.QueueCapacity} queue slots/worker; affinity {directThread.AffinityDescription}");
                }

                WarmUp(directThread);
                RunBatch(directThread, directThreadTrials, workloads, batchStart);
            }

            Thread.Sleep(WorkerShutdownMilliseconds);

            using (var hybrid = new HybridSchedulerBenchmark(workerCount, DirectQueueCapacity))
            {
                if (batchStart == 0)
                {
                    Console.WriteLine($"Hybrid: {hybrid.WorkerCount} workers; {hybrid.DirectQueueCapacity} direct queue slots/worker; affinity {hybrid.AffinityDescription}");
                }

                WarmUp(hybrid);
                RunBatch(hybrid, hybridTrials, workloads, batchStart);
            }

            Thread.Sleep(WorkerShutdownMilliseconds);
        }

        PrintAll(Fastest(concurrentQueueTrials), Fastest(directThreadTrials), Fastest(hybridTrials));
    }

    private static void WarmUp(ISchedulerBenchmark benchmark)
    {
        benchmark.RunAndWait(1_000, BenchmarkWorkload.Empty);
        benchmark.RunAndWait(100, BenchmarkWorkload.Uneven);
    }

    private static void RunBatch(
        ISchedulerBenchmark benchmark,
        BenchmarkMeasurement[,,] measurements,
        BenchmarkWorkload[] workloads,
        int batchStart)
    {
        for (var workloadIndex = 0; workloadIndex < workloads.Length; workloadIndex++)
        {
            for (var jobCountIndex = 0; jobCountIndex < JobCounts.Length; jobCountIndex++)
            {
                for (var trial = batchStart; trial < batchStart + TrialsPerBatch; trial++)
                {
                    measurements[workloadIndex, jobCountIndex, trial] = benchmark.RunAndWait(
                        JobCounts[jobCountIndex],
                        workloads[workloadIndex]);
                }
            }
        }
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

    private static BenchmarkMeasurement[,] Fastest(BenchmarkMeasurement[,,] measurements)
    {
        var workloads = measurements.GetLength(0);
        var jobCounts = measurements.GetLength(1);
        var results = new BenchmarkMeasurement[workloads, jobCounts];

        for (var workload = 0; workload < workloads; workload++)
        {
            for (var jobCount = 0; jobCount < jobCounts; jobCount++)
            {
                var fastest = measurements[workload, jobCount, 0];
                for (var trial = 1; trial < TrialCount; trial++)
                {
                    if (measurements[workload, jobCount, trial].Elapsed < fastest.Elapsed)
                    {
                        fastest = measurements[workload, jobCount, trial];
                    }
                }

                results[workload, jobCount] = fastest;
            }
        }

        return results;
    }

}
