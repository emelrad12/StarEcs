using System.Collections.Concurrent;

namespace StarEcs.Scheduling;

/// <summary>
/// The parallel loops. Each takes the weight hint of the whole loop's single-threaded runtime, <see cref="JobWeightHint.Huge"/> when unset (runtime weight
/// hints spec D1, D7, D11). A <c>ParallelForEach</c> over a lazy <see cref="IEnumerable{T}"/> does not know its length: it shares one dynamic partitioner among
/// one ticket per thread that can run it, and the hint splits the tickets (C8).
/// </summary>
public static unsafe partial class Scheduler
{
    public static void ParallelFor(int fromInclusive, int toExclusive, Action<int> body, JobWeightHint weight = JobWeightHint.Huge) =>
        ParallelForAsync(fromInclusive, toExclusive, body, weight).Complete();

    public static JobHandle ParallelForAsync(int fromInclusive, int toExclusive, Action<int> body, JobWeightHint weight = JobWeightHint.Huge)
    {
        ArgumentNullException.ThrowIfNull(body);
        var nanoseconds = JobSplit.Runtime(weight);
        _ = Engine;
        return toExclusive <= fromInclusive ? default : ScheduleRange(DefaultGroup, new IndexLoop(body), fromInclusive, toExclusive, nanoseconds);
    }

    public static void ParallelForEach<T>(IEnumerable<T> source, Action<T> body, JobWeightHint weight = JobWeightHint.Huge) =>
        ParallelForEachAsync(source, body, weight).Complete();

    public static JobHandle ParallelForEachAsync<T>(IEnumerable<T> source, Action<T> body, JobWeightHint weight = JobWeightHint.Huge)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);
        var nanoseconds = JobSplit.Runtime(weight);
        var engine = Engine;
        if (source is T[] array)
        {
            return array.Length == 0 ? default : ScheduleRange(DefaultGroup, new ArrayLoop<T>(array, body), 0, array.Length, nanoseconds);
        }

        var partitions = Partitioner.Create(source).GetDynamicPartitions();
        try
        {
            return ScheduleRange(DefaultGroup, new EnumerableLoop<T>(partitions, body), 0, engine.AvailableThreads, nanoseconds);
        }
        catch
        {
            (partitions as IDisposable)?.Dispose();
            throw;
        }
    }

    private readonly record struct IndexLoop(Action<int> Body) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++) Body(index);
        }
    }

    private readonly record struct ArrayLoop<T>(T[] Source, Action<T> Body) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (var index = start; index < end; index++) Body(Source[index]);
        }
    }

    private readonly record struct EnumerableLoop<T>(IEnumerable<T> Partitions, Action<T> Body) : IRangeJob, IDisposable
    {
        public void ExecuteRange(int start, int end)
        {
            for (var ticket = start; ticket < end; ticket++)
            {
                using var partition = Partitions.GetEnumerator();
                while (partition.MoveNext()) Body(partition.Current);
            }
        }

        public void Dispose() => (Partitions as IDisposable)?.Dispose();
    }
}
