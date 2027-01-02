using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace StarEcs.Physics;

/// <summary>Eight primitives in the body's frame: the centre of each, its half sizes as vectors along its axes, and the radius around that.</summary>
internal struct ExtentLanes
{
    public Vector256<float> CentreX, CentreY, CentreZ;
    public Vector256<float> XX, XY, XZ;
    public Vector256<float> YX, YY, YZ;
    public Vector256<float> ZX, ZY, ZZ;
    public Vector256<float> Radius;
}

/// <summary>
/// The primitives of one shape, laid out to find how far the shape reaches along the world's axes when its body is turned. A convex hull counts as the box around
/// it that lies along the body's axes.
/// </summary>
internal sealed class ShapeExtents
{
    private readonly ExtentLanes[] _lanes;

    internal ShapeExtents(ReadOnlySpan<PrimitiveData> pieces)
    {
        _lanes = new ExtentLanes[(pieces.Length + 7) / 8];
        for (int index = 0; index < _lanes.Length * 8; index++)
        {
            // The lanes left over hold the last primitive again, which changes no extent.
            ref readonly PrimitiveData data = ref pieces[Math.Min(index, pieces.Length - 1)];
            ref ExtentLanes lanes = ref _lanes[index / 8];
            int lane = index % 8;
            Set(ref lanes.CentreX, ref lanes.CentreY, ref lanes.CentreZ, lane, data.Centre);
            Set(ref lanes.XX, ref lanes.XY, ref lanes.XZ, lane, data.AxisX * data.HalfExtents.X);
            Set(ref lanes.YX, ref lanes.YY, ref lanes.YZ, lane, data.AxisY * (data.HalfExtents.Y + data.HalfLength));
            Set(ref lanes.ZX, ref lanes.ZY, ref lanes.ZZ, lane, data.AxisZ * data.HalfExtents.Z);
            lanes.Radius = lanes.Radius.WithElement(lane, data.Radius);
        }
    }

    /// <summary>The lowest and highest the shape reaches along each world axis, from its body's origin, when the body is turned by <paramref name="rotation"/>.</summary>
    internal (Vector3 Low, Vector3 High) Of(Quaternion rotation)
    {
        Vector3 x = Vector3.Transform(Vector3.UnitX, rotation), y = Vector3.Transform(Vector3.UnitY, rotation), z = Vector3.Transform(Vector3.UnitZ, rotation);
        (float lowX, float highX) = Along(new Vector3(x.X, y.X, z.X));
        (float lowY, float highY) = Along(new Vector3(x.Y, y.Y, z.Y));
        (float lowZ, float highZ) = Along(new Vector3(x.Z, y.Z, z.Z));
        return (new Vector3(lowX, lowY, lowZ), new Vector3(highX, highY, highZ));
    }

    /// <summary>The lowest and highest the shape reaches along unit <paramref name="axis"/>, which is in the body's frame.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private (float Low, float High) Along(Vector3 axis)
    {
        Vector256<float> x = Vector256.Create(axis.X), y = Vector256.Create(axis.Y), z = Vector256.Create(axis.Z);
        Vector256<float> low = Vector256.Create(float.PositiveInfinity), high = Vector256.Create(float.NegativeInfinity);
        foreach (ref readonly ExtentLanes lanes in _lanes.AsSpan())
        {
            Vector256<float> centre = Dot(lanes.CentreX, lanes.CentreY, lanes.CentreZ, x, y, z);
            Vector256<float> reach = Vector256.Abs(Dot(lanes.XX, lanes.XY, lanes.XZ, x, y, z)) + Vector256.Abs(Dot(lanes.YX, lanes.YY, lanes.YZ, x, y, z))
                + Vector256.Abs(Dot(lanes.ZX, lanes.ZY, lanes.ZZ, x, y, z)) + lanes.Radius;
            low = Vector256.Min(low, centre - reach);
            high = Vector256.Max(high, centre + reach);
        }

        Vector128<float> lowest = Vector128.Min(low.GetLower(), low.GetUpper()), highest = Vector128.Max(high.GetLower(), high.GetUpper());
        lowest = Vector128.Min(lowest, Vector128.Shuffle(lowest, Vector128.Create(2, 3, 0, 1)));
        highest = Vector128.Max(highest, Vector128.Shuffle(highest, Vector128.Create(2, 3, 0, 1)));
        return (MathF.Min(lowest[0], lowest[1]), MathF.Max(highest[0], highest[1]));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Dot(Vector256<float> ax, Vector256<float> ay, Vector256<float> az, Vector256<float> bx, Vector256<float> by, Vector256<float> bz) =>
        Vector256.FusedMultiplyAdd(az, bz, Vector256.FusedMultiplyAdd(ay, by, ax * bx));

    private static void Set(ref Vector256<float> x, ref Vector256<float> y, ref Vector256<float> z, int lane, Vector3 value) =>
        (x, y, z) = (x.WithElement(lane, value.X), y.WithElement(lane, value.Y), z.WithElement(lane, value.Z));
}
