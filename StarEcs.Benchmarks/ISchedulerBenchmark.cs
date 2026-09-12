namespace StarEcs.Benchmarks;

internal interface ISchedulerBenchmark : IDisposable
{
    BenchmarkMeasurement Run(int jobCount, BenchmarkWorkload workload);
}
