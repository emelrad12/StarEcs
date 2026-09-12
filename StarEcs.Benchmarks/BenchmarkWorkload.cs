namespace StarEcs.Benchmarks;

internal enum BenchmarkWorkload
{
    Empty,
    Uneven,
}

internal static class BenchmarkWork
{
    internal static void Execute(int index, BenchmarkWorkload workload)
    {
        if (workload == BenchmarkWorkload.Uneven)
        {
            Thread.SpinWait(index % 16 == 0 ? 4_096 : 32);
        }
    }
}
