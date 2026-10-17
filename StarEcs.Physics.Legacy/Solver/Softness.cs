namespace StarEcs.Physics.Legacy;

/// <summary>Soft-constraint coefficients for a spring of the given frequency and damping ratio over one substep, as in Box2D v3.</summary>
internal readonly record struct Softness(float BiasRate, float MassScale, float ImpulseScale)
{
    internal static Softness Create(float hertz, float dampingRatio, float substep)
    {
        if (hertz == 0)
        {
            return new(0, 1, 0);
        }

        var omega = 2 * MathF.PI * hertz;
        var a1 = 2 * dampingRatio + substep * omega;
        var a2 = substep * omega * a1;
        var a3 = 1 / (1 + a2);
        return new(omega / a1, a2 * a3, a3);
    }
}
