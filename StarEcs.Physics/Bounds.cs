namespace StarEcs.Physics;

/// <summary>An axis-aligned box in world metres, in doubles.</summary>
internal readonly record struct Bounds(Double3 Min, Double3 Max)
{
    /// <summary>The box round a sphere.</summary>
    internal static Bounds OfSphere(Double3 centre, double radius) => OfPath(centre, centre, radius);

    /// <summary>The box round a sphere everywhere on its straight way from one point to the other.</summary>
    internal static Bounds OfPath(Double3 from, Double3 to, double radius) => new(
        new Double3(Math.Min(from.X, to.X) - radius, Math.Min(from.Y, to.Y) - radius, Math.Min(from.Z, to.Z) - radius),
        new Double3(Math.Max(from.X, to.X) + radius, Math.Max(from.Y, to.Y) + radius, Math.Max(from.Z, to.Z) + radius));
}
