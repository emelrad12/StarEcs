using System.Reflection;

namespace StarEcs.Scheduling;

/// <summary>What every job of one payload type shares, stored once per type so that a <see cref="JobRecord"/> only holds the type's id.</summary>
internal readonly unsafe struct JobTypeInfo(delegate* managed<int, void> completePayload, delegate* managed<int, void> releasePayload, int nameId)
{
    /// <summary>Disposes the payload in a slot once the job's last range has finished; null when the payload is not <see cref="IDisposable"/>.</summary>
    internal delegate* managed<int, void> CompletePayload { get; } = completePayload;

    /// <summary>Clears the payload in a slot and returns the slot to its pool.</summary>
    internal delegate* managed<int, void> ReleasePayload { get; } = releasePayload;

    /// <summary>The job type's name in the profiler. Types can share a name, so it does not identify the type.</summary>
    internal int NameId { get; } = nameId;
}

/// <summary>The table of job types, indexed by <see cref="JobType{TJob}.Id"/>. Entries are only ever added.</summary>
internal static class JobTypes
{
    private static JobTypeInfo[] s_types = [];

    internal static ref readonly JobTypeInfo Get(int id) => ref Volatile.Read(ref s_types)[id];

    /// <summary>Adds an entry and returns its id. Each type registers once, so copying the table costs little and keeps reading it a plain array access.</summary>
    internal static int Register(JobTypeInfo type)
    {
        while (true)
        {
            var current = Volatile.Read(ref s_types);
            JobTypeInfo[] extended = [.. current, type];
            if (Interlocked.CompareExchange(ref s_types, extended, current) == current) return current.Length;
        }
    }
}

/// <summary>The job type id of <typeparamref name="TJob"/>, registered the first time a job of that type is rented.</summary>
internal static unsafe class JobType<TJob> where TJob : struct
{
    internal static readonly int Id = JobTypes.Register(new(CreateCompletePayload(), &ReleasePayload, SchedulerProfiler.RegisterName(JobNames.Resolve(typeof(TJob))).Id));

    internal static void ReleasePayload(int index)
    {
        SlotPool<TJob>.Get(index) = default;
        SlotPool<TJob>.Return(index);
    }

    private static void DisposePayload<TDisposable>(int index) where TDisposable : struct, IDisposable => SlotPool<TDisposable>.Get(index).Dispose();

    private static delegate* managed<int, void> CreateCompletePayload()
    {
        if (!typeof(IDisposable).IsAssignableFrom(typeof(TJob))) return null;
        var method = typeof(JobType<TJob>).GetMethod(nameof(DisposePayload), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(typeof(TJob));
        return (delegate* managed<int, void>)method.MethodHandle.GetFunctionPointer();
    }
}
