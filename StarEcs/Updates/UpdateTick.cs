using StarEcs.Scheduling;

namespace StarEcs;

/// <summary>
/// One profile's compiled stage event graph and the state of its tick (update runtime tick spec C1–C4). Each stage has three events, start, updated and
/// finished, numbered <c>stage * 3</c> to <c>stage * 3 + 2</c> as <see cref="StageCatalog"/> builds them. A stage's start event completes when its update
/// methods have run; the other two are joins. The thread whose propagation readies methods keeps one to run itself and queues the rest to the .NET thread
/// pool, so a chain of stages never leaves the thread running it. The runtime runs one tick at a time, so the per-tick state is reset, never allocated.
/// </summary>
internal sealed class UpdateTick
{
    private readonly int[] _predecessorCounts;
    private readonly int[][] _successors;
    private readonly UpdateMethod[][] _methods;
    private readonly ManualResetEventSlim _finished;
    private readonly int[] _remaining;
    private readonly int[] _methodsLeft;
    private int _eventsLeft;
    private int _failed;
    private JobFailure? _failures;
    private UpdateContext? _context;

    internal UpdateTick(StagePlan plan, Action<UpdateContext>[][] callbacks, ManualResetEventSlim finished)
    {
        int[][] prerequisites = plan.Prerequisites;
        _predecessorCounts = new int[prerequisites.Length];
        var successors = new List<int>[prerequisites.Length];
        for (int node = 0; node < prerequisites.Length; node++)
        {
            successors[node] = [];
        }

        for (int node = 0; node < prerequisites.Length; node++)
        {
            _predecessorCounts[node] = prerequisites[node].Length;
            foreach (int predecessor in prerequisites[node])
            {
                successors[predecessor].Add(node);
            }
        }

        _successors = Array.ConvertAll(successors, list => list.ToArray());
        _methods = new UpdateMethod[callbacks.Length][];
        for (int stage = 0; stage < callbacks.Length; stage++)
        {
            _methods[stage] = Array.ConvertAll(callbacks[stage], callback => new UpdateMethod(this, stage, callback));
        }

        _finished = finished;
        _remaining = new int[prerequisites.Length];
        _methodsLeft = new int[callbacks.Length];
    }

    /// <summary>Runs the tick to the end on the calling thread and the thread pool, and returns the methods' failures, if any (C3, C4).</summary>
    internal AggregateException? Run(UpdateContext context)
    {
        if (_remaining.Length == 0)
        {
            return null;
        }

        _context = context;
        _failures = null;
        _failed = 0;
        Array.Copy(_predecessorCounts, _remaining, _remaining.Length);
        _eventsLeft = _remaining.Length;
        _finished.Reset();

        UpdateMethod? kept = null;
        for (int node = 0; node < _predecessorCounts.Length; node++)
        {
            if (_predecessorCounts[node] == 0)
            {
                Ready(node, ref kept);
            }
        }

        RunFrom(kept);
        _finished.Wait();
        _context = null;
        return _failures is { } failures ? new AggregateException("One or more update methods failed.", failures.OldestFirst()) : null;
    }

    /// <summary>Runs a method, then every method its completion readies that this thread keeps, until it keeps none.</summary>
    internal void RunFrom(UpdateMethod? method)
    {
        while (method is not null)
        {
            if (Volatile.Read(ref _failed) == 0)
            {
                try
                {
                    method.Callback(_context!);
                }
                catch (Exception exception)
                {
                    RecordFailure(exception);
                }
            }

            UpdateMethod? kept = null;
            if (Interlocked.Decrement(ref _methodsLeft[method.Stage]) == 0)
            {
                Complete(method.Stage * 3, ref kept);
            }

            method = kept;
        }
    }

    /// <summary>
    /// Handles an event whose predecessors have all completed. A stage's start event readies its methods, unless the tick has failed or the stage has none;
    /// every other event completes at once.
    /// </summary>
    private void Ready(int node, ref UpdateMethod? kept)
    {
        if (node % 3 == 0 && _methods[node / 3] is { Length: > 0 } methods && Volatile.Read(ref _failed) == 0)
        {
            Volatile.Write(ref _methodsLeft[node / 3], methods.Length);
            foreach (UpdateMethod method in methods)
            {
                if (kept is null)
                {
                    kept = method;
                }
                else
                {
                    ThreadPool.UnsafeQueueUserWorkItem(method, preferLocal: false);
                }
            }

            return;
        }

        Complete(node, ref kept);
    }

    /// <summary>Releases an event's successors. Recursion is bounded by the profile's event count. The last event to complete ends the tick.</summary>
    private void Complete(int node, ref UpdateMethod? kept)
    {
        foreach (int successor in _successors[node])
        {
            if (Interlocked.Decrement(ref _remaining[successor]) == 0)
            {
                Ready(successor, ref kept);
            }
        }

        if (Interlocked.Decrement(ref _eventsLeft) == 0)
        {
            _finished.Set();
        }
    }

    /// <summary>Pushes a failure with one compare-exchange, then stops methods that have not started yet (D3).</summary>
    private void RecordFailure(Exception exception)
    {
        var failure = new JobFailure(exception);
        while (true)
        {
            JobFailure? head = Volatile.Read(ref _failures);
            failure.Next = head;
            if (Interlocked.CompareExchange(ref _failures, failure, head) == head)
            {
                break;
            }
        }

        Volatile.Write(ref _failed, 1);
    }
}

/// <summary>One update method of one stage, reused every tick as the thread-pool work item that runs it.</summary>
internal sealed class UpdateMethod(UpdateTick tick, int stage, Action<UpdateContext> callback) : IThreadPoolWorkItem
{
    internal int Stage { get; } = stage;

    internal Action<UpdateContext> Callback { get; } = callback;

    public void Execute() => tick.RunFrom(this);
}
