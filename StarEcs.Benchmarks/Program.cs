using StarEcs.Benchmarks.Implementations.ConcurrentQueueScheduler;
using StarEcs.Benchmarks.Implementations.DirectThreadScheduler;

namespace StarEcs.Benchmarks;

internal static class Program
{
    private const int TrialCount = 100;
    private const int WorkerShutdownMilliseconds = 250;
    private static readonly int[] JobCounts = [10, 50, 1_000, 30_000];

    private static void Main()
    {
        Thread.CurrentThread.Priority = ThreadPriority.Highest;

        var logicalProcessorCount = Environment.ProcessorCount;
        if (TrialCount < BenchmarkPlan.InFlightTrialCount || TrialCount % BenchmarkPlan.InFlightTrialCount != 0)
        {
            throw new InvalidOperationException($"TrialCount must be a positive multiple of {BenchmarkPlan.InFlightTrialCount}.");
        }

        Console.WriteLine($"Runtime: {Environment.Version}; OS: {Environment.OSVersion}; logical processors: {logicalProcessorCount}");
        Console.WriteLine($"Benchmark and worker thread priority: {ThreadPriority.Highest}");
        Console.WriteLine($"Each implementation runs in isolation. Serial results select from {TrialCount} runs; fire results select from {TrialCount / BenchmarkPlan.InFlightTrialCount} windows of {BenchmarkPlan.InFlightTrialCount} in-flight runs.");
        Console.WriteLine();

        RunBenchmarks(logicalProcessorCount);

        Console.WriteLine("Results are topology- and load-dependent; rerun on the target hardware in an otherwise idle process.");
    }

    private static void RunBenchmarks(int workerCount)
    {
        Console.WriteLine($"Requested workers: {workerCount} (all logical processors)");

        BenchmarkMeasurement[,,] concurrentQueueResults;
        using (var concurrentQueue = new ConcurrentQueueSchedulerBenchmark(workerCount))
        {
            Console.WriteLine($"ConcurrentQueue: {concurrentQueue.WorkerCount} workers; affinity {concurrentQueue.AffinityDescription}");
            concurrentQueueResults = RunAll(concurrentQueue);
        }

        Thread.Sleep(WorkerShutdownMilliseconds);

        BenchmarkMeasurement[,,] directThreadResults;
        using (var directThread = new DirectThreadSchedulerBenchmark(workerCount))
        {
            Console.WriteLine($"DirectThread: {directThread.WorkerCount} workers; affinity {directThread.AffinityDescription}");
            directThreadResults = RunAll(directThread);
        }

        PrintAll(concurrentQueueResults, directThreadResults);
        Thread.Sleep(WorkerShutdownMilliseconds);
    }

    private static BenchmarkMeasurement[,,] RunAll(ISchedulerBenchmark benchmark)
    {
        benchmark.RunAndWait(1_000, BenchmarkWorkload.Empty);
        benchmark.RunInFlightWindow(100, BenchmarkWorkload.Uneven, BenchmarkPlan.InFlightTrialCount);

        var completionModes = Enum.GetValues<BenchmarkCompletionMode>();
        var workloads = Enum.GetValues<BenchmarkWorkload>();
        var results = new BenchmarkMeasurement[completionModes.Length, workloads.Length, JobCounts.Length];

        for (var completionModeIndex = 0; completionModeIndex < completionModes.Length; completionModeIndex++)
        {
            var completionMode = completionModes[completionModeIndex];

            for (var workloadIndex = 0; workloadIndex < workloads.Length; workloadIndex++)
            {
                var workload = workloads[workloadIndex];

                for (var jobCountIndex = 0; jobCountIndex < JobCounts.Length; jobCountIndex++)
                {
                    BenchmarkMeasurement[] trials;

                    if (completionMode == BenchmarkCompletionMode.WaitEveryTrial)
                    {
                        trials = new BenchmarkMeasurement[TrialCount];
                        for (var trial = 0; trial < TrialCount; trial++)
                        {
                            trials[trial] = benchmark.RunAndWait(JobCounts[jobCountIndex], workload);
                        }
                    }
                    else
                    {
                        var windowCount = TrialCount / BenchmarkPlan.InFlightTrialCount;
                        trials = new BenchmarkMeasurement[windowCount];
                        for (var window = 0; window < windowCount; window++)
                        {
                            trials[window] = benchmark.RunInFlightWindow(JobCounts[jobCountIndex], workload, BenchmarkPlan.InFlightTrialCount);
                        }
                    }

                    results[completionModeIndex, workloadIndex, jobCountIndex] = Fastest(trials);
                }
            }
        }

        return results;
    }

    private static void PrintAll(
        BenchmarkMeasurement[,,] concurrentQueue,
        BenchmarkMeasurement[,,] directThread)
    {
        var completionModes = Enum.GetValues<BenchmarkCompletionMode>();
        var workloads = Enum.GetValues<BenchmarkWorkload>();

        for (var completionModeIndex = 0; completionModeIndex < completionModes.Length; completionModeIndex++)
        {
            Console.WriteLine($"Completion axis: {completionModes[completionModeIndex]}");

            for (var workloadIndex = 0; workloadIndex < workloads.Length; workloadIndex++)
            {
                Console.WriteLine($"{workloads[workloadIndex]} jobs");

                for (var jobCountIndex = 0; jobCountIndex < JobCounts.Length; jobCountIndex++)
                {
                    var jobCount = JobCounts[jobCountIndex];
                    Print(jobCount, "concurrent", concurrentQueue[completionModeIndex, workloadIndex, jobCountIndex]);
                    Print(jobCount, "direct", directThread[completionModeIndex, workloadIndex, jobCountIndex]);
                }

                Console.WriteLine();
            }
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

    private static void Print(int jobCount, string implementation, BenchmarkMeasurement result)
    {
        Console.WriteLine($"  {jobCount,6:N0} {implementation,-11}: {result.JobsPerSecond,14:N0} jobs/s; {result.NanosecondsPerJob,10:N2} ns/job");
    }
}
