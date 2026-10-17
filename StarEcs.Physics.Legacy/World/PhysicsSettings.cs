namespace StarEcs.Physics.Legacy;

/// <summary>
/// Physics world tuning. Distances are in meters and speeds in meters per second; the world multiplies them by <see cref="LengthUnitsPerMeter"/>.
/// </summary>
public sealed class PhysicsSettings
{
    public float LengthUnitsPerMeter { get; init; } = 1;

    public int SubstepCount { get; init; } = 4;

    public float ContactHertz { get; init; } = 30;

    public float ContactDampingRatio { get; init; } = 10;

    public float MaxContactPushSpeed { get; init; } = 3;

    public float LinearSlop { get; init; } = 0.005f;

    public float RestitutionThreshold { get; init; } = 1;

    public float HitEventThreshold { get; init; } = 1;

    public float MaxLinearSpeed { get; init; } = 400;

    public float DefaultLinearDrag { get; init; } = 0.1f;

    public float DefaultAngularDrag { get; init; } = 0.1f;

    public float GridCellSize { get; init; } = 4;

    internal ResolvedSettings Resolve()
    {
        RequirePositive(LengthUnitsPerMeter, nameof(LengthUnitsPerMeter));
        if (SubstepCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(SubstepCount), SubstepCount, "The substep count must be at least 1.");
        }

        RequirePositive(ContactHertz, nameof(ContactHertz));
        RequireNonNegative(ContactDampingRatio, nameof(ContactDampingRatio));
        RequireNonNegative(MaxContactPushSpeed, nameof(MaxContactPushSpeed));
        RequirePositive(LinearSlop, nameof(LinearSlop));
        RequireNonNegative(RestitutionThreshold, nameof(RestitutionThreshold));
        RequireNonNegative(HitEventThreshold, nameof(HitEventThreshold));
        RequirePositive(MaxLinearSpeed, nameof(MaxLinearSpeed));
        RequireNonNegative(DefaultLinearDrag, nameof(DefaultLinearDrag));
        RequireNonNegative(DefaultAngularDrag, nameof(DefaultAngularDrag));
        RequirePositive(GridCellSize, nameof(GridCellSize));

        var scale = LengthUnitsPerMeter;
        return new(SubstepCount, ContactHertz, ContactDampingRatio, MaxContactPushSpeed * scale, LinearSlop * scale, 4 * LinearSlop * scale, RestitutionThreshold * scale,
            HitEventThreshold * scale, MaxLinearSpeed * scale, DefaultLinearDrag, DefaultAngularDrag, GridCellSize * scale);
    }

    private static void RequirePositive(float value, string name)
    {
        if (!float.IsFinite(value) || value <= 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "The setting must be finite and positive.");
        }
    }

    private static void RequireNonNegative(float value, string name)
    {
        if (!float.IsFinite(value) || value < 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "The setting must be finite and not negative.");
        }
    }
}

/// <summary>Validated settings with every distance and speed converted to world units.</summary>
internal readonly record struct ResolvedSettings(
    int SubstepCount,
    float ContactHertz,
    float ContactDampingRatio,
    float MaxContactPushSpeed,
    float LinearSlop,
    float SpeculativeDistance,
    float RestitutionThreshold,
    float HitEventThreshold,
    float MaxLinearSpeed,
    float DefaultLinearDrag,
    float DefaultAngularDrag,
    float GridCellSize);
