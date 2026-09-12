using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using StarEcs.StarSchedulerInternals;

namespace StarEcs.Benchmarks;

internal static unsafe class Program
{
    private const int WarmupItemCount = 250_000;
    private const int MeasuredItemCount = 5_000_000;
    private const int TrialCount = 5;

    private static long _completedSequence;

    private static void Complete(nint sequence)
    {
        Volatile.Write(ref _completedSequence, sequence);
    }

    private static void NoOp(nint state)
    {
    }

    private static void Main()
    {
        Console.WriteLine($"Runtime: {Environment.Version}; OS: {Environment.OSVersion}; logical processors: {Environment.ProcessorCount}");
        Console.WriteLine($"X86 PAUSE supported: {X86Base.IsSupported}; queue: {SpscJobQueue.Capacity} items / {SpscJobQueue.StorageSizeInBytes} bytes");
        Console.WriteLine();

        MeasureRawQueue(WarmupItemCount);
        using var scheduler = new global::StarEcs.StarScheduler(workerCount: 1);
        MeasureScheduler(scheduler, WarmupItemCount);

        var rawResults = new Measurement[TrialCount];
        var schedulerResults = new Measurement[TrialCount];

        for (var trial = 0; trial < TrialCount; trial++)
        {
            rawResults[trial] = MeasureRawQueue(MeasuredItemCount);
            schedulerResults[trial] = MeasureScheduler(scheduler, MeasuredItemCount);
        }

        PrintMedian("Raw one-producer/one-consumer queue", rawResults);
        PrintMedian("StarScheduler, one worker + callback", schedulerResults);
        Console.WriteLine("Results are topology- and load-dependent; collect them on target hardware in an otherwise idle process.");
    }

    private static Measurement MeasureRawQueue(int itemCount)
    {
        using var queue = new SpscJobQueue();
        var start = 0;
        var consumerFinished = 0;
        var sequenceWasValid = true;

        var consumer = new Thread(() =>
        {
            while (Volatile.Read(ref start) == 0)
            {
                WorkerIdleBackoff.LowPowerPause();
            }

            for (var expectedSequence = 1; expectedSequence <= itemCount; expectedSequence++)
            {
                StarWorkItem item;
                while (!queue.TryDequeue(out item))
                {
                    WorkerIdleBackoff.LowPowerPause();
                }

                sequenceWasValid &= item.State == expectedSequence;
            }

            Volatile.Write(ref consumerFinished, 1);
        })
        {
            IsBackground = true,
            Name = "StarScheduler raw queue benchmark consumer",
        };

        consumer.Start();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var startedAt = Stopwatch.GetTimestamp();
        Volatile.Write(ref start, 1);

        for (var sequence = 1; sequence <= itemCount; sequence++)
        {
            var item = new StarWorkItem(&NoOp, sequence);
            while (!queue.TryEnqueue(item))
            {
                WorkerIdleBackoff.LowPowerPause();
            }
        }

        while (Volatile.Read(ref consumerFinished) == 0)
        {
            WorkerIdleBackoff.LowPowerPause();
        }

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        consumer.Join();

        if (!sequenceWasValid)
        {
            throw new InvalidOperationException("The queue benchmark observed an invalid sequence.");
        }

        return new(elapsed, allocatedBytes, itemCount);
    }

    private static Measurement MeasureScheduler(global::StarEcs.StarScheduler scheduler, int itemCount)
    {
        Volatile.Write(ref _completedSequence, 0);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var startedAt = Stopwatch.GetTimestamp();

        for (var sequence = 1; sequence <= itemCount; sequence++)
        {
            while (!scheduler.TrySchedule(&Complete, sequence))
            {
                WorkerIdleBackoff.LowPowerPause();
            }
        }

        while (Volatile.Read(ref _completedSequence) != itemCount)
        {
            WorkerIdleBackoff.LowPowerPause();
        }

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        return new(elapsed, allocatedBytes, itemCount);
    }

    private static void PrintMedian(string name, Measurement[] results)
    {
        Array.Sort(results, static (left, right) => left.Elapsed.CompareTo(right.Elapsed));
        var result = results[results.Length / 2];

        Console.WriteLine(name);
        Console.WriteLine($"  {result.ItemsPerSecond:N0} items/s; {result.NanosecondsPerItem:N2} ns/item; producer allocation: {result.AllocatedBytes:N0} B");
    }

    private readonly record struct Measurement(TimeSpan Elapsed, long AllocatedBytes, int ItemCount)
    {
        internal double ItemsPerSecond => ItemCount / Elapsed.TotalSeconds;
        internal double NanosecondsPerItem => Elapsed.TotalNanoseconds / ItemCount;
    }
}
