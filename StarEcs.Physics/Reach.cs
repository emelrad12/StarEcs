using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics;

/// <summary>A position or displacement in world metres, in doubles, for the parts of a cast that run longer than floats can hold to a centimetre.</summary>
internal readonly record struct Double3(double X, double Y, double Z)
{
    public static Double3 operator +(Double3 a, Double3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Double3 operator +(Double3 a, Vector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Double3 operator -(Double3 a, Double3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Double3 operator -(Double3 a, Vector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Double3 operator *(Double3 a, double b) => new(a.X * b, a.Y * b, a.Z * b);

    public static Double3 Of(Vector3 vector) => new(vector.X, vector.Y, vector.Z);

    public static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static Double3 Cross(Double3 a, Double3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
}

/// <summary>
/// Clips a straight leg to the stretch that lies within reach of a body, in doubles, so the float sweep that follows runs at the body's own scale. A
/// sweep's touching tolerance grows with the distances it handles; clipped, it is that of a body of this size however long the leg.
/// </summary>
internal static class Reach
{
    /// <summary>
    /// How far beyond its bounding sphere a body is still within reach: more than any touching tolerance at that size, so clipping changes no outcome of
    /// the sweep that follows.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Of(float boundRadius, float radius) => (boundRadius + radius) * 1.002 + 0.02;

    /// <summary>
    /// The latest time, as a fraction of the clipped stretch from <paramref name="from"/> to <paramref name="to"/>, at which a hit may still count when the
    /// cast already has one at <paramref name="latest"/> of the whole leg. It is rounded up, so a hit at that very moment is kept for the caller to compare in
    /// doubles; two bodies whose surfaces meet the leg together must both be found for the tie to go by entry.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Latest(double from, double to, double latest) =>
        to > from ? MathF.Min(1, MathF.BitIncrement((float)((latest - from) / (to - from)))) : 1;

    /// <summary>
    /// The stretch, as fractions of the leg from 0 to 1, during which a point that starts at <paramref name="start"/> from a body's origin and moves by
    /// <paramref name="motion"/> relative to it is within <paramref name="reach"/> of that origin. False when there is none, which also means the leg cannot
    /// touch the body.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Clip(Double3 start, Double3 motion, double reach, out double from, out double to)
    {
        double lengthSquared = Double3.Dot(motion, motion), reachSquared = reach * reach;
        if (lengthSquared == 0)
        {
            (from, to) = (0, 1);
            return Double3.Dot(start, start) <= reachSquared;
        }

        // From the point of closest approach, measured as a vector so that the distance along the leg does not swamp the distance across it.
        double closest = -Double3.Dot(start, motion) / lengthSquared;
        Double3 across = start + motion * closest;
        double acrossSquared = Double3.Dot(across, across);
        if (acrossSquared > reachSquared)
        {
            (from, to) = (0, 0);
            return false;
        }

        double half = Math.Sqrt((reachSquared - acrossSquared) / lengthSquared);
        (from, to) = (Math.Max(closest - half, 0), Math.Min(closest + half, 1));
        return from <= to;
    }
}
