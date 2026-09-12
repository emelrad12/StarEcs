namespace StarEcs.Benchmarks;

internal readonly record struct BenchmarkMeasurement(TimeSpan Elapsed, long ProducerAllocatedBytes, long ProcessAllocatedBytes, int JobCount)
{
    internal double JobsPerSecond => JobCount / Elapsed.TotalSeconds;

    internal double NanosecondsPerJob => Elapsed.TotalNanoseconds / JobCount;
}
