using System.Reflection;

namespace StarEcs.Scheduling;

/// <summary>Names a job type in the profiler (scheduler profiler spec D1, P15). The query generator puts it on every generated job.</summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class JobNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>Marks a generic job that adapts another job, so the profiler shows the adapted job's name: the type argument at <see cref="Index"/>.</summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
internal sealed class JobNameFromTypeArgumentAttribute(int index) : Attribute
{
    internal int Index { get; } = index;
}

internal static class JobNames
{
    /// <summary>A job's profiler name: its <see cref="JobNameAttribute"/>, the name of the job it adapts, or else its type name without generic arity.</summary>
    internal static string Resolve(Type jobType)
    {
        if (jobType.GetCustomAttribute<JobNameAttribute>() is { } named)
        {
            return named.Name;
        }

        if (jobType.GetCustomAttribute<JobNameFromTypeArgumentAttribute>() is { } adapter && jobType.IsGenericType)
        {
            return Resolve(jobType.GetGenericArguments()[adapter.Index]);
        }

        var name = jobType.Name;
        var arity = name.IndexOf('`');
        return arity < 0 ? name : name[..arity];
    }
}

/// <summary>The profiler name id of <typeparamref name="TJob"/>, registered the first time a job of that type is rented.</summary>
internal static class JobName<TJob> where TJob : struct
{
    internal static readonly int Id = SchedulerProfiler.RegisterName(JobNames.Resolve(typeof(TJob))).Id;
}
