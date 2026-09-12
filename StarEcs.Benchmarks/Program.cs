using StarEcs.Benchmarks.Implementations.ReferenceScheduler;
using StarEcs.Benchmarks.Implementations.StarScheduler;

namespace StarEcs.Benchmarks;

internal static class Program
{
    private const int TrialCount = 5;
    private static readonly int[] JobCounts = [10, 50, 1_000, 20_000];

    private static void Main()
    {
        var workerCount = Environment.ProcessorCount;
        var maximumJobCount = JobCounts[^1];

        Console.WriteLine($"Runtime: {Environment.Version}; OS: {Environment.OSVersion}; logical processors/workers: {workerCount}");
        Console.WriteLine("Each result is the median of five Release trials; job objects and scheduler startup are outside measurement.");
        Console.WriteLine();

        using var reference = new ReferenceSchedulerBenchmark(workerCount, maximumJobCount);
        using var replacement = new StarSchedulerBenchmark(workerCount);

        reference.Run(1_000, BenchmarkWorkload.Empty);
        replacement.Run(1_000, BenchmarkWorkload.Empty);
        reference.Run(1_000, BenchmarkWorkload.Uneven);
        replacement.Run(1_000, BenchmarkWorkload.Uneven);

        foreach (var workload in Enum.GetValues<BenchmarkWorkload>())
        {
            Console.WriteLine($"{workload} jobs");

            foreach (var jobCount in JobCounts)
            {
                var referenceResults = new BenchmarkMeasurement[TrialCount];
                var replacementResults = new BenchmarkMeasurement[TrialCount];

                for (var trial = 0; trial < TrialCount; trial++)
                {
                    if ((trial & 1) == 0)
                    {
                        referenceResults[trial] = reference.Run(jobCount, workload);
                        replacementResults[trial] = replacement.Run(jobCount, workload);
                    }
                    else
                    {
                        replacementResults[trial] = replacement.Run(jobCount, workload);
                        referenceResults[trial] = reference.Run(jobCount, workload);
                    }
                }

                var referenceMedian = Median(referenceResults);
                var replacementMedian = Median(replacementResults);
                Print(jobCount, "reference", referenceMedian);
                Print(jobCount, "replacement", replacementMedian);
            }

            Console.WriteLine();
        }

        Console.WriteLine("Results are topology- and load-dependent; rerun on the target hardware in an otherwise idle process.");
    }

    private static BenchmarkMeasurement Median(BenchmarkMeasurement[] measurements)
    {
        Array.Sort(measurements, static (left, right) => left.Elapsed.CompareTo(right.Elapsed));
        return measurements[measurements.Length / 2];
    }

    private static void Print(int jobCount, string implementation, BenchmarkMeasurement result)
    {
        Console.WriteLine($"  {jobCount,6:N0} {implementation,-11}: {result.JobsPerSecond,14:N0} jobs/s; {result.NanosecondsPerJob,10:N2} ns/job; allocation producer/process {result.ProducerAllocatedBytes:N0}/{result.ProcessAllocatedBytes:N0} B");
    }
}
