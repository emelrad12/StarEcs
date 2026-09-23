namespace StarEcs.Scheduling;

internal readonly unsafe struct JobState(ulong id)
{
    internal ulong Id { get; } = id;
    internal bool IsNull => Id == 0;
    internal int Index => unchecked((int)(uint)Id - 1);
    private uint Generation => (uint)(Id >> 32);
    private ref JobRecord Data => ref SlotPool<JobRecord>.Get(Index);

    internal ref JobState ActiveNext => ref Data.ActiveNext;
    internal ref JobState ActivePrevious => ref Data.ActivePrevious;
    internal ref JobState FailedNext => ref Data.FailedNext;
    internal ref JobState FailedPrevious => ref Data.FailedPrevious;
    internal ref bool IsActiveTracked => ref Data.IsActiveTracked;
    internal ref bool IsFailureTracked => ref Data.IsFailureTracked;
    internal bool IsFailureObserved => Data.FailureObserved;

    internal bool IsCompleted
    {
        get
        {
            ref var data = ref Data;
            lock (data.Sync!)
            {
                ThrowIfReleased(ref data);
                return data.Completed;
            }
        }
    }

    internal Task GetCompletionTask()
    {
        ref var data = ref Data;
        lock (data.Sync!)
        {
            ThrowIfReleased(ref data);
            if (data.Completed)
            {
                return Task.CompletedTask;
            }

            return (data.CompletionSignal ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }

    internal static JobState Rent<TJob>(JobGroup group, TJob job) where TJob : struct, IRangeJob
    {
        var payloadIndex = SlotPool<TJob>.Rent();
        SlotPool<TJob>.Get(payloadIndex) = job;
        int index;
        try
        {
            index = SlotPool<JobRecord>.Rent();
        }
        catch
        {
            ReleasePayload<TJob>(payloadIndex);
            throw;
        }

        ref var data = ref SlotPool<JobRecord>.Get(index);
        try
        {
            data.Sync ??= new object();
        }
        catch
        {
            SlotPool<JobRecord>.Return(index);
            ReleasePayload<TJob>(payloadIndex);
            throw;
        }

        lock (data.Sync)
        {
            data.Generation++;
            data.PayloadIndex = payloadIndex;
            data.RemainingRanges = 1;
            data.Execute = &ExecutePayload<TJob>;
            data.CompletePayload = &CompletePayload<TJob>;
            data.ReleasePayload = &ReleasePayload<TJob>;
            data.Group = group;
            data.Rented = true;
            return new(((ulong)data.Generation << 32) | (uint)(index + 1));
        }
    }

    internal void RetainRange() => Interlocked.Increment(ref Data.RemainingRanges);

    internal void ExecuteRange(int start, int end)
    {
        ref var data = ref Data;
        data.Execute(start, end, data.PayloadIndex);
    }

    internal void RecordFailure(Exception exception)
    {
        ref var data = ref Data;
        lock (data.Sync!)
        {
            (data.Failures ??= []).Add(exception);
        }
    }

    internal void CompleteRange(Exception? exception)
    {
        if (exception is not null)
        {
            RecordFailure(exception);
        }

        ref var data = ref Data;
        if (Interlocked.Decrement(ref data.RemainingRanges) != 0)
        {
            return;
        }

        try
        {
            data.CompletePayload(data.PayloadIndex);
        }
        catch (Exception completionFailure)
        {
            RecordFailure(completionFailure);
        }

        TaskCompletionSource? signal;
        lock (data.Sync!)
        {
            if (data.Failures is not null)
            {
                data.Failure = new AggregateException(data.Failures);
                data.Group!.JobFinishing(this);
            }

            data.Completed = true;
            signal = data.CompletionSignal;
            Monitor.PulseAll(data.Sync!);
        }

        signal?.TrySetResult();
    }

    internal AggregateException? ObservePendingFailure()
    {
        ref var data = ref Data;
        lock (data.Sync!)
        {
            if (!IsCurrent(ref data) || data.Failure is null || data.FailureObserved)
            {
                return null;
            }

            data.FailureObserved = true;
            data.Group!.FailureObserved(this);
            return data.Failure;
        }
    }

    internal AggregateException? Consume(bool onlyUnobserved, bool ignoreReleased)
    {
        ref var data = ref Data;
        var sync = data.Sync!;
        while (true)
        {
            SchedulerEngine engine;
            lock (sync)
            {
                if (!IsCurrent(ref data))
                {
                    if (ignoreReleased)
                    {
                        return null;
                    }

                    throw new ObjectDisposedException(nameof(JobHandle), "The job has already been consumed.");
                }

                if (data.Completed)
                {
                    var failure = onlyUnobserved && data.FailureObserved ? null : data.Failure;
                    data.Group!.JobReleased(this);
                    data.ReleasePayload(data.PayloadIndex);
                    var generation = data.Generation;
                    data = new JobRecord { Sync = sync, Generation = generation };
                    if (generation != uint.MaxValue)
                    {
                        SlotPool<JobRecord>.Return(Index);
                    }

                    Monitor.PulseAll(sync);
                    return failure;
                }

                engine = data.Group!.Engine;
            }

            if (engine.TryExecuteConcurrentForCompletion())
            {
                continue;
            }

            engine.RequestSteal();
            lock (sync)
            {
                if (IsCurrent(ref data) && !data.Completed)
                {
                    Monitor.Wait(sync);
                }
            }
        }
    }

    internal void ReleaseUnpublished()
    {
        CompleteRange(null);
        _ = Consume(onlyUnobserved: false, ignoreReleased: false);
    }

    private bool IsCurrent(ref JobRecord data) => data.Rented && data.Generation == Generation;

    private void ThrowIfReleased(ref JobRecord data)
    {
        if (!IsCurrent(ref data))
        {
            throw new ObjectDisposedException(nameof(JobHandle), "The job has already been consumed.");
        }
    }

    private static void ExecutePayload<TJob>(int start, int end, int index) where TJob : struct, IRangeJob => SlotPool<TJob>.Get(index).ExecuteRange(start, end);

    private static void CompletePayload<TJob>(int index) where TJob : struct
    {
        if (SlotPool<TJob>.Get(index) is IDisposable disposable) disposable.Dispose();
    }

    private static void ReleasePayload<TJob>(int index) where TJob : struct
    {
        SlotPool<TJob>.Get(index) = default;
        SlotPool<TJob>.Return(index);
    }
}

internal unsafe struct JobRecord
{
    internal object? Sync;
    internal uint Generation;
    internal bool Rented;
    internal bool Completed;
    internal bool FailureObserved;
    internal int RemainingRanges;
    internal int PayloadIndex;
    internal List<Exception>? Failures;
    internal AggregateException? Failure;
    internal TaskCompletionSource? CompletionSignal;
    internal JobGroup? Group;
    internal JobState ActiveNext;
    internal JobState ActivePrevious;
    internal JobState FailedNext;
    internal JobState FailedPrevious;
    internal bool IsActiveTracked;
    internal bool IsFailureTracked;
    internal delegate* managed<int, int, int, void> Execute;
    internal delegate* managed<int, void> CompletePayload;
    internal delegate* managed<int, void> ReleasePayload;
}
