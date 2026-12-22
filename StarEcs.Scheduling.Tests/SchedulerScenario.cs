using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

/// <summary>
/// Runs a test against a freshly initialized scheduler on a thread of its own, which becomes the scheduler's owner, and fails the test if it does not
/// finish in time, so a lost wake-up or a missed completion fails instead of hanging the run.
/// </summary>
internal static class SchedulerScenario
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>Runs <paramref name="test"/> with an open group, which is completed and closed afterwards.</summary>
    internal static void Run(Action<JobGroup> test) => Run(SchedulerThreadingMode.MultiThreaded, test);

    internal static void Run(SchedulerThreadingMode mode, Action<JobGroup> test) => Run(mode, () =>
    {
        var group = Scheduler.CreateJobGroup();
        try
        {
            test(group);
        }
        finally
        {
            group.CompleteAndClose();
        }
    });

    /// <summary>Runs <paramref name="test"/> without a group; the test creates and closes the groups it needs.</summary>
    internal static void Run(Action test) => Run(SchedulerThreadingMode.MultiThreaded, test);

    internal static void Run(SchedulerThreadingMode mode, Action test) => OnOwnThread(() =>
    {
        Scheduler.Initialize(mode);
        try
        {
            test();
        }
        finally
        {
            Scheduler.Dispose();
        }
    });

    /// <summary>Runs <paramref name="action"/> on a new thread and rethrows its failure; fails the test if it runs longer than <see cref="Timeout"/>.</summary>
    internal static void OnOwnThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        })
        {
            IsBackground = true,
            Name = "Scheduler test owner",
        };
        thread.Start();
        Assert.IsTrue(thread.Join(Timeout), "The scheduler test did not finish in time.");
        failure?.Throw();
    }

    /// <summary>
    /// Runs <paramref name="body"/> on <paramref name="threadCount"/> new threads, each given its number, and waits for all of them. Any thread's failure is
    /// rethrown here instead of ending the test process.
    /// </summary>
    internal static void OnThreads(int threadCount, Action<int> body)
    {
        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var threads = Enumerable.Range(0, threadCount).Select(number => new Thread(() =>
        {
            try
            {
                body(number);
            }
            catch (Exception exception)
            {
                failures.Enqueue(exception);
            }
        })
        {
            IsBackground = true,
        }).ToArray();

        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            Assert.IsTrue(thread.Join(Timeout), "A test thread did not finish in time.");
        }

        if (!failures.IsEmpty)
        {
            throw new AggregateException(failures);
        }
    }

    /// <summary>The handle's job record index, the low half of its id less one.</summary>
    internal static int RecordIndex(JobHandle handle) => (int)Unsafe.As<JobHandle, ulong>(ref handle) - 1;
}

/// <summary>Counts each index's visits atomically.</summary>
internal readonly record struct CountJob(int[] Visits) : IRangeJob
{
    public void ExecuteRange(int start, int end)
    {
        for (var index = start; index < end; index++)
        {
            Interlocked.Increment(ref Visits[index]);
        }
    }
}

/// <summary>Every range throws.</summary>
internal readonly record struct ThrowJob : IRangeJob
{
    public void ExecuteRange(int start, int end) => throw new InvalidOperationException("Expected job failure.");
}

/// <summary>Every range throws an exception of its own, after adding it to <paramref name="Thrown"/>.</summary>
internal readonly record struct RecordedThrowJob(ConcurrentBag<Exception> Thrown) : IRangeJob
{
    public void ExecuteRange(int start, int end)
    {
        var exception = new InvalidOperationException($"Expected failure of range {start}.");
        Thrown.Add(exception);
        throw exception;
    }
}

/// <summary>
/// A gate that holds a job's ranges until it opens, and then lets them finish or throw. The thread that created it passes straight through, uncounted: it is
/// the thread that schedules the gated jobs, which runs one range of each before the schedule call returns (runtime weight hints spec C5), and it opens the
/// gate afterwards.
/// </summary>
internal sealed class JobGate : IDisposable
{
    private readonly ManualResetEventSlim _open = new();
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private int _entered;
    private volatile bool _fail;

    /// <summary>The ranges other threads have run into the gate.</summary>
    internal int Entered => Volatile.Read(ref _entered);

    internal void Enter()
    {
        if (Environment.CurrentManagedThreadId == _owner)
        {
            return;
        }

        Interlocked.Increment(ref _entered);
        _open.Wait();
        if (_fail)
        {
            throw new InvalidOperationException("Expected job failure.");
        }
    }

    internal void Open() => _open.Set();

    internal void Fail()
    {
        _fail = true;
        _open.Set();
    }

    public void Dispose() => _open.Dispose();
}

/// <summary>Every range waits at the gate, then finishes or throws as the gate says.</summary>
internal readonly record struct GatedJob(JobGate Gate) : IRangeJob
{
    public void ExecuteRange(int start, int end) => Gate.Enter();
}

/// <summary>Rents or returns every free slot of a pool, to fill it or to check what it holds.</summary>
internal static class PoolScenario
{
    internal static int[] RentAll<T>() where T : struct
    {
        var rented = new List<int>(SlotPool<T>.Capacity);
        while (SlotPool<T>.TryRent(out var index))
        {
            rented.Add(index);
        }

        return [.. rented];
    }

    internal static int[] ReturnAll<T>(int[] rented) where T : struct
    {
        foreach (var index in rented)
        {
            SlotPool<T>.Return(index);
        }

        return rented;
    }
}
