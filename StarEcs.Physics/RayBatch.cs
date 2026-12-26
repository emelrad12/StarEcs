using StarEcs.Scheduling;

namespace StarEcs.Physics;

/// <summary>Casts a range of a batch's rays. The rays and hits are pinned until the job is done.</summary>
internal readonly unsafe struct RayBatchJob(PhysicsSpace space, Ray* rays, RayHit* hits) : IRangeJob
{
    public void ExecuteRange(int start, int end)
    {
        for (int index = start; index < end; index++)
        {
            if (RayChecks.IsValid(rays[index])) space.Cast(rays[index], out hits[index]);
            else space.ReportInvalidRay(index);
        }
    }

    /// <summary>How long a batch takes on one thread, at one or two microseconds a ray.</summary>
    internal static JobWeightHint WeightOf(int rays) => rays switch
    {
        < 10 => JobWeightHint.Small,
        < 100 => JobWeightHint.Medium,
        < 1000 => JobWeightHint.Large,
        _ => JobWeightHint.Huge,
    };
}

/// <summary>What makes a ray valid.</summary>
internal static class RayChecks
{
    internal static bool IsValid(in Ray ray) => HasFiniteOrigin(ray) && HasUnitDirection(ray) && IsSize(ray.Length) && ray.Length <= PhysicsSpace.MaxRayLength && IsSize(ray.Radius);

    /// <summary>The exception that says what is wrong with an invalid ray, which it calls <paramref name="which"/>, for the parameter <paramref name="parameter"/>.</summary>
    internal static ArgumentException Describe(in Ray ray, string which, string parameter)
    {
        if (!HasFiniteOrigin(ray)) return new ArgumentException($"{which}'s origin is not finite.", parameter);
        if (!HasUnitDirection(ray)) return new ArgumentException($"{which}'s direction is not a unit vector.", parameter);
        if (!IsSize(ray.Length)) return new ArgumentException($"{which}'s length is not a finite number of at least zero.", parameter);
        if (!IsSize(ray.Radius)) return new ArgumentException($"{which}'s radius is not a finite number of at least zero.", parameter);
        return new ArgumentOutOfRangeException(parameter, ray.Length, $"{which} is longer than MaxRayLength, {PhysicsSpace.MaxRayLength} m.");
    }

    private static bool HasFiniteOrigin(in Ray ray) => double.IsFinite(ray.OriginX) && double.IsFinite(ray.OriginY) && double.IsFinite(ray.OriginZ);

    private static bool HasUnitDirection(in Ray ray) => MathF.Abs(ray.Direction.Length() - 1) <= 1e-4f;

    private static bool IsSize(float value) => float.IsFinite(value) && value >= 0;
}

/// <summary>Runs jobs in the world that a space steps, for calls that do not name the world.</summary>
internal abstract class WorldJobs
{
    /// <summary>Runs <paramref name="job"/> over <paramref name="count"/> indices, at least one, and waits for it.</summary>
    internal abstract void Run<TJob>(TJob job, int count, JobWeightHint weight) where TJob : struct, IRangeJob;
}

internal sealed class WorldJobs<TWorld> : WorldJobs where TWorld : struct, IWorld
{
    internal override void Run<TJob>(TJob job, int count, JobWeightHint weight) => GeneratedQuery.Schedule<TWorld, TJob>(job, count, weight).Complete();
}
