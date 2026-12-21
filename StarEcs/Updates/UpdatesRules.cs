using StarEcs.Scheduling;

namespace StarEcs;

public sealed class UpdatesRules
{
    public UpdatesRules(params Type[] baseStages)
    {
        ArgumentNullException.ThrowIfNull(baseStages);
        var snapshot = baseStages.ToArray();
        if (snapshot.Any(stage => stage is null)) throw new ArgumentException("Base stages cannot contain null.", nameof(baseStages));
        if (snapshot.Distinct().Count() != snapshot.Length) throw new ArgumentException("Base stages cannot be repeated.", nameof(baseStages));
        BaseStages = Array.AsReadOnly(snapshot);
        ProfilerName = SchedulerProfiler.RegisterName(string.Join("+", snapshot.Select(static stage => stage.Name)));
    }

    public IReadOnlyList<Type> BaseStages { get; }

    /// <summary>The profile's name on profiler tick markers, and what <see cref="SchedulerProfiler.CaptureTicks"/> counts ticks of (scheduler profiler spec D2, Q1).</summary>
    public ProfilerName ProfilerName { get; }
}
