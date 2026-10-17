namespace StarEcs.Physics.Legacy;

/// <summary>Per-step solver constants derived from the world settings and the step length.</summary>
internal readonly struct SolverContext
{
    private SolverContext(in ResolvedSettings settings, float deltaTime)
    {
        SubstepCount = settings.SubstepCount;
        Substep = deltaTime / settings.SubstepCount;
        InverseSubstep = 1 / Substep;

        // Contacts stiffer than a quarter of the substep rate would not be resolved stably.
        var contactHertz = MathF.Min(settings.ContactHertz, 0.25f * InverseSubstep);
        ContactSoftness = Softness.Create(contactHertz, settings.ContactDampingRatio, Substep);
        StaticSoftness = Softness.Create(2 * contactHertz, settings.ContactDampingRatio, Substep);
        MaxContactPushSpeed = settings.MaxContactPushSpeed;
        RestitutionThreshold = settings.RestitutionThreshold;
        MaxLinearSpeed = settings.MaxLinearSpeed;
    }

    internal int SubstepCount { get; }

    internal float Substep { get; }

    internal float InverseSubstep { get; }

    internal Softness ContactSoftness { get; }

    internal Softness StaticSoftness { get; }

    internal float MaxContactPushSpeed { get; }

    internal float RestitutionThreshold { get; }

    internal float MaxLinearSpeed { get; }

    internal static SolverContext Create(in ResolvedSettings settings, float deltaTime) => new(settings, deltaTime);
}
