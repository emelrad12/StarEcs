using StarEcs.Benchmarks.Implementations.ConcurrentQueueScheduler;
using StarEcs.Benchmarks.Implementations.DirectThreadScheduler;
using StarEcs.Benchmarks.Implementations.ReferenceScheduler;
using StarEcs.Benchmarks.Implementations.StarScheduler;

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

        RunWorkerAxis("Half", Math.Max(1, logicalProcessorCount / 2));
        RunWorkerAxis("Max", logicalProcessorCount);

        Console.WriteLine("Results are topology- and load-dependent; rerun on the target hardware in an otherwise idle process.");
    }

    private static void RunWorkerAxis(string axisName, int workerCount)
    {
        var maximumJobCount = JobCounts[^1];
        Console.WriteLine($"Worker axis: {axisName} ({workerCount} workers)");

        BenchmarkMeasurement[,,] referenceResults;
        using (var reference = new ReferenceSchedulerBenchmark(workerCount, maximumJobCount))
        {
            referenceResults = RunAll(reference);
        }

        Thread.Sleep(WorkerShutdownMilliseconds);

        BenchmarkMeasurement[,,] replacementResults;
        using (var replacement = new StarSchedulerBenchmark(workerCount))
        {
            replacementResults = RunAll(replacement);
        }

        Thread.Sleep(WorkerShutdownMilliseconds);

        BenchmarkMeasurement[,,] concurrentQueueResults;
        using (var concurrentQueue = new ConcurrentQueueSchedulerBenchmark(workerCount))
        {
            concurrentQueueResults = RunAll(concurrentQueue);
        }

        Thread.Sleep(WorkerShutdownMilliseconds);

        BenchmarkMeasurement[,,] directThreadResults;
        using (var directThread = new DirectThreadSchedulerBenchmark(workerCount))
        {
            directThreadResults = RunAll(directThread);
        }

        PrintAll(referenceResults, replacementResults, concurrentQueueResults, directThreadResults);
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
        BenchmarkMeasurement[,,] reference,
        BenchmarkMeasurement[,,] replacement,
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
                    Print(jobCount, "reference", reference[completionModeIndex, workloadIndex, jobCountIndex]);
                    Print(jobCount, "replacement", replacement[completionModeIndex, workloadIndex, jobCountIndex]);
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
