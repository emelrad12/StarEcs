using System.Collections.Concurrent;

namespace StarEcs.Scheduling;

/// <summary>
/// The parallel loops. Each takes the weight hint of one index's work (lock-free job completion spec C11, D11). A <c>ParallelForEach</c> over a lazy
/// <see cref="IEnumerable{T}"/> does not know its length and shares one dynamic partitioner among one ticket per worker, so its hint is only checked.
/// </summary>
public static unsafe partial class Scheduler
{
    public static void ParallelFor(int fromInclusive, int toExclusive, Action<int> body, JobWeightHint weight = JobWeightHint.Medium) =>
        ParallelForAsync(fromInclusive, toExclusive, body, weight).Complete();

    public static JobHandle ParallelForAsync(int fromInclusive, int toExclusive, Action<int> body, JobWeightHint weight = JobWeightHint.Medium)
    {
        ArgumentNullException.ThrowIfNull(body);
        var granularity = JobGranularity.For(weight);
        _ = Engine;
        return toExclusive <= fromInclusive ? default : ScheduleRange(DefaultGroup, new IndexLoop(body), fromInclusive, toExclusive, granularity);
    }

    public static void ParallelForEach<T>(IEnumerable<T> source, Action<T> body, JobWeightHint weight = JobWeightHint.Medium) =>
        ParallelForEachAsync(source, body, weight).Complete();

    public static JobHandle ParallelForEachAsync<T>(IEnumerable<T> source, Action<T> body, JobWeightHint weight = JobWeightHint.Medium)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);
        var granularity = JobGranularity.For(weight);
        var engine = Engine;
        if (source is T[] array)
        {
            return array.Length == 0 ? default : ScheduleRange(DefaultGroup, new ArrayLoop<T>(array, body), 0, array.Length, granularity);
        }

        var partitions = Partitioner.Create(source).GetDynamicPartitions();
        var ticketCount = Math.Max(1, engine.WorkerCount);
        return ScheduleRange(DefaultGroup, new EnumerableLoop<T>(partitions, body), 0, ticketCount, JobGranularity.PerIndex);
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
