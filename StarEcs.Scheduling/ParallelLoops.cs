using System.Collections.Concurrent;

namespace StarEcs.Scheduling;

public static unsafe partial class Scheduler
{
    public static void ParallelFor(int fromInclusive, int toExclusive, Action<int> body) => ParallelForAsync(fromInclusive, toExclusive, body).Complete();

    public static JobHandle ParallelForAsync(int fromInclusive, int toExclusive, Action<int> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        _ = Engine;
        return toExclusive <= fromInclusive ? default : ScheduleRange(DefaultGroup, new IndexLoop(body), fromInclusive, toExclusive);
    }

    public static void ParallelForEach<T>(IEnumerable<T> source, Action<T> body) => ParallelForEachAsync(source, body).Complete();

    public static JobHandle ParallelForEachAsync<T>(IEnumerable<T> source, Action<T> body)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(body);
        var engine = Engine;
        if (source is T[] array)
        {
            return array.Length == 0 ? default : ScheduleRange(DefaultGroup, new ArrayLoop<T>(array, body), 0, array.Length);
        }

        var partitions = Partitioner.Create(source).GetDynamicPartitions();
        var ticketCount = Math.Max(1, engine.WorkerCount);
        return ScheduleRange(DefaultGroup, new EnumerableLoop<T>(partitions, body), 0, ticketCount);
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
