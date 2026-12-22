using System.Diagnostics.CodeAnalysis;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Scheduling;

/// <summary>
/// One rental of a pooled job record, named by the record's index and the generation it had when it was rented (lock-free job completion spec C1). The
/// thread that finishes the job recycles the record; a handle's job is finished once the record's generation differs from the handle's.
/// </summary>
internal readonly unsafe struct JobState(ulong id)
{
    /// <summary>The job's ranges are running, or it has not started.</summary>
    private const uint Running = 0;

    /// <summary>The last range finished and a failure was recorded; the record stays rented until one observer reports it.</summary>
    private const uint Failed = 1;

    /// <summary>One observer has claimed the failure and is recycling the record.</summary>
    private const uint Reporting = 2;

    internal ulong Id { get; } = id;
    internal bool IsNull => Id == 0;
    internal int Index => unchecked((int)(uint)Id - 1);
    private uint Generation => (uint)(Id >> 32);
    private ulong RunningStatus => (ulong)Generation << 32;
    private ref JobRecord Data => ref SlotPool<JobRecord>.Get(Index);

    /// <summary>The profiler name id of the job; read it only while the job runs.</summary>
    internal int NameId => JobTypes.Get(Data.TypeId).NameId;

    /// <summary>True unless the job is still running: finished, failed, or having its failure reported (C5).</summary>
    internal bool IsCompleted => Volatile.Read(ref Data.Status) != RunningStatus;

    /// <summary>Rents a payload slot and a record for <paramref name="job"/>. Running out of either throws, because that many jobs in flight is a bug (C2).</summary>
    internal static JobState Rent<TJob>(JobGroup group, TJob job) where TJob : struct, IRangeJob
    {
        if (!SlotPool<TJob>.TryRent(out var payloadIndex))
        {
            throw new InvalidOperationException($"Cannot schedule a job of type {typeof(TJob)}: all {SlotPool<TJob>.Capacity} slots for jobs of that type are in flight.");
        }

        SlotPool<TJob>.Get(payloadIndex) = job;
        if (!SlotPool<JobRecord>.TryRent(out var index))
        {
            JobType<TJob>.ReleasePayload(payloadIndex);
            throw new InvalidOperationException($"Cannot schedule a job of type {typeof(TJob)}: all {SlotPool<JobRecord>.Capacity} job records are in flight.");
        }

        ref var data = ref SlotPool<JobRecord>.Get(index);
        data.PayloadIndex = payloadIndex;
        data.TypeId = JobType<TJob>.Id;
        data.RemainingRanges = 1;
        data.Group = group;
        var generation = (uint)(Volatile.Read(ref data.Status) >> 32);
        return new(((ulong)generation << 32) | (uint)(index + 1));
    }

    internal void RetainRange() => Interlocked.Increment(ref Data.RemainingRanges);

    /// <summary>Remembers the mailbox positions the producer tried for the job's ranges, so it can run unstarted ones while it waits (runtime weight hints spec C5).</summary>
    internal void RecordDirectRanges(int firstPosition, int count)
    {
        ref var data = ref Data;
        data.DirectPosition = checked((ushort)firstPosition);
        data.DirectCount = checked((ushort)count);
    }

    /// <summary>
    /// Runs indices of the job whose id is <paramref name="context"/>. The job's work items carry this function, so running a range takes one indirect call.
    /// </summary>
    internal static void ExecutePayload<TJob>(int start, int end, nint context) where TJob : struct, IRangeJob =>
        SlotPool<TJob>.Get(new JobState(unchecked((ulong)context)).Data.PayloadIndex).ExecuteRange(start, end);

    /// <summary>Records a failure of one of the job's ranges, or of disposing its payload.</summary>
    private void RecordFailure(Exception exception) => JobFailure.Push(ref Data.Failures, exception);

    /// <summary>Ends one range. The thread whose range ends the job recycles it, or marks it failed for one observer to report (C4).</summary>
    internal void CompleteRange(Exception? exception)
    {
        if (exception is not null) RecordFailure(exception);
        ref var data = ref Data;
        if (Interlocked.Decrement(ref data.RemainingRanges) != 0) return;

        try
        {
            var completePayload = JobTypes.Get(data.TypeId).CompletePayload;
            if (completePayload != null) completePayload(data.PayloadIndex);
        }
        catch (Exception completionFailure)
        {
            RecordFailure(completionFailure);
        }

        // Every range's decrement is a full fence, so each failure pushed before it is visible here.
        var group = data.Group!;
        if (data.Failures is null)
        {
            Recycle(ref data);
            group.JobFinished();
            return;
        }

        Volatile.Write(ref data.Status, RunningStatus | Failed);
        group.JobFailed(this);
    }

    /// <summary>
    /// Waits for the job, helping with queued work, and returns its failure if this thread is the one that reports it (C5, X2). It never sleeps: after the spin
    /// window it yields instead of pausing (D1, D5).
    /// </summary>
    internal AggregateException? Complete()
    {
        ref var data = ref Data;
        if ((uint)(Volatile.Read(ref data.Status) >> 32) != Generation) return null;

        if (Scheduler.CurrentEngine is { } engine)
        {
            engine.RunUnstartedDirectRanges(this, data.DirectPosition, data.DirectCount);
            if ((uint)(Volatile.Read(ref data.Status) >> 32) != Generation) return null;
        }

        ref var status = ref data.Status;
        var waiter = CompletionWaiter.Create();
        var profile = SchedulerProfiler.Begin();
        var nameId = profile.IsActive ? NameId : 0;
        var waited = false;
        try
        {
            while (true)
            {
                var observed = Volatile.Read(ref status);
                if ((uint)(observed >> 32) != Generation) return null;

                switch ((uint)observed)
                {
                    case Failed:
                        if (TryClaimFailures(out var failures)) return new AggregateException(failures.OldestFirst());
                        break;
                    case Reporting:
                        X86Base.Pause();
                        break;
                    default:
                        waited = true;
                        waiter.Wait();
                        break;
                }
            }
        }
        finally
        {
            // A worker that had to wait records a Wait event named after the job; the ranges it ran meanwhile nest inside (scheduler profiler spec D2).
            profile.End(ProfileEventKind.Wait, nameId, waited);
        }
    }

    /// <summary>
    /// Claims the job's failures for this thread to report, with one compare-exchange from failed to reporting; because the status word holds the generation,
    /// a stale claim never takes a later rental's failure. The winner recycles the record (C5). Nothing adds to the stack once the last range has finished.
    /// </summary>
    internal bool TryClaimFailures([NotNullWhen(true)] out JobFailure? failures)
    {
        ref var data = ref Data;
        var failed = RunningStatus | Failed;
        if (Interlocked.CompareExchange(ref data.Status, RunningStatus | Reporting, failed) != failed)
        {
            failures = null;
            return false;
        }

        failures = data.Failures!;
        Recycle(ref data);
        return true;
    }

    /// <summary>
    /// Releases the payload, clears the record and advances its generation, from which moment every handle of the job reports it finished; then returns the
    /// record to its pool, unless the generation is exhausted and the record retires. The type id stays, because a waiter with an old handle may still read it.
    /// </summary>
    private void Recycle(ref JobRecord data)
    {
        JobTypes.Get(data.TypeId).ReleasePayload(data.PayloadIndex);
        data.Failures = null;
        data.Group = null;
        data.DirectPosition = 0;
        data.DirectCount = 0;
        var next = Generation + 1;
        Volatile.Write(ref data.Status, (ulong)next << 32);
        if (next != uint.MaxValue) SlotPool<JobRecord>.Return(Index);
    }
}

internal struct JobRecord
{
    /// <summary>The generation in the high 32 bits and the phase in the low bits, so one compare-exchange checks both (C1).</summary>
    internal ulong Status;

    /// <summary>Published and donated ranges still to finish, plus one while the job is being published.</summary>
    internal int RemainingRanges;

    internal int PayloadIndex;

    /// <summary>The entry of the job's payload type in <see cref="JobTypes"/>.</summary>
    internal int TypeId;

    /// <summary>The first mailbox position the producer tried for the job's ranges, and how many it tried (runtime weight hints spec C5).</summary>
    internal ushort DirectPosition;

    internal ushort DirectCount;

    /// <summary>A lock-free stack of the exceptions the job's ranges threw.</summary>
    internal JobFailure? Failures;

    internal JobGroup? Group;
}

/// <summary>One exception on a job's failure stack. Nodes are never reused, so the stack has no ABA problem.</summary>
internal sealed class JobFailure(Exception exception)
{
    internal Exception Exception { get; } = exception;

    internal JobFailure? Next { get; set; }

    /// <summary>Pushes <paramref name="exception"/> onto the lock-free stack at <paramref name="head"/>.</summary>
    internal static void Push(ref JobFailure? head, Exception exception)
    {
        var failure = new JobFailure(exception);
        while (true)
        {
            var current = Volatile.Read(ref head);
            failure.Next = current;
            if (Interlocked.CompareExchange(ref head, failure, current) == current) return;
        }
    }

    /// <summary>The exceptions from this node down, oldest first, in the order the ranges recorded them.</summary>
    internal Exception[] OldestFirst()
    {
        var count = 0;
        for (var node = this; node is not null; node = node.Next) count++;

        var exceptions = new Exception[count];
        for (var node = this; node is not null; node = node.Next) exceptions[--count] = node.Exception;
        return exceptions;
    }
}
