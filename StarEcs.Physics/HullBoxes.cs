using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace StarEcs.Physics;

/// <summary>
/// Up to eight boxes of a hull, a lane each, in the hull's frame. A lane without a box has half extents of minus infinity, so nothing enters it.
/// </summary>
internal struct BoxLanes
{
    public Vector256<float> CentreX, CentreY, CentreZ;
    public Vector256<float> HalfX, HalfY, HalfZ;

    /// <summary>Which primitive of the shape each box is.</summary>
    public Vector256<int> Piece;
}

/// <summary>Up to eight boxes that do not lie along the hull's axes, with the axes that each has instead.</summary>
internal struct TurnedBoxLanes
{
    public BoxLanes Boxes;
    public Vector256<float> XX, XY, XZ;
    public Vector256<float> YX, YY, YZ;
    public Vector256<float> ZX, ZY, ZZ;
}

/// <summary>
/// The primitives of one shape, laid out for a ray without a radius: its boxes eight at a time, those along the hull's axes apart from the turned ones, then the
/// boxes around its convex hulls, and last the spheres and capsules, which are few.
/// </summary>
internal sealed class HullBoxes
{
    internal readonly BoxLanes[] Straight;
    internal readonly TurnedBoxLanes[] Turned;

    /// <summary>The boxes around the convex hulls, which lie along the body's axes.</summary>
    internal readonly BoxLanes[] Convex;

    /// <summary>The spheres and capsules.</summary>
    internal readonly int[] Round;

    internal HullBoxes(ReadOnlySpan<PrimitiveData> pieces)
    {
        List<int> straight = [], turned = [], convex = [], round = [];
        for (int piece = 0; piece < pieces.Length; piece++)
        {
            ref readonly PrimitiveData data = ref pieces[piece];
            if (data.Kind == PrimitiveKind.Hull) convex.Add(piece);
            else if (data.Kind != PrimitiveKind.Box) round.Add(piece);
            else if (data.AxisX == Vector3.UnitX && data.AxisY == Vector3.UnitY && data.AxisZ == Vector3.UnitZ) straight.Add(piece);
            else turned.Add(piece);
        }

        Straight = Lanes(pieces, straight);
        Convex = Lanes(pieces, convex);
        Turned = new TurnedBoxLanes[(turned.Count + 7) / 8];
        Round = [.. round];
        foreach (ref TurnedBoxLanes lanes in Turned.AsSpan()) Empty(ref lanes.Boxes);
        for (int index = 0; index < turned.Count; index++)
        {
            ref TurnedBoxLanes lanes = ref Turned[index / 8];
            ref readonly PrimitiveData data = ref pieces[turned[index]];
            int lane = index % 8;
            Set(ref lanes.Boxes, lane, turned[index], data);
            Set(ref lanes.XX, ref lanes.XY, ref lanes.XZ, lane, data.AxisX);
            Set(ref lanes.YX, ref lanes.YY, ref lanes.YZ, lane, data.AxisY);
            Set(ref lanes.ZX, ref lanes.ZY, ref lanes.ZZ, lane, data.AxisZ);
        }
    }

    /// <summary>The boxes of primitives whose axes are the body's.</summary>
    private static BoxLanes[] Lanes(ReadOnlySpan<PrimitiveData> pieces, List<int> boxes)
    {
        var all = new BoxLanes[(boxes.Count + 7) / 8];
        foreach (ref BoxLanes lanes in all.AsSpan()) Empty(ref lanes);
        for (int index = 0; index < boxes.Count; index++) Set(ref all[index / 8], index % 8, boxes[index], pieces[boxes[index]]);
        return all;
    }

    private static void Empty(ref BoxLanes lanes) => lanes.HalfX = lanes.HalfY = lanes.HalfZ = Vector256.Create(float.NegativeInfinity);

    private static void Set(ref BoxLanes lanes, int lane, int piece, in PrimitiveData box)
    {
        Set(ref lanes.CentreX, ref lanes.CentreY, ref lanes.CentreZ, lane, box.Centre);
        Set(ref lanes.HalfX, ref lanes.HalfY, ref lanes.HalfZ, lane, box.HalfExtents);
        lanes.Piece = lanes.Piece.WithElement(lane, piece);
    }

    private static void Set(ref Vector256<float> x, ref Vector256<float> y, ref Vector256<float> z, int lane, Vector3 value) =>
        (x, y, z) = (x.WithElement(lane, value.X), y.WithElement(lane, value.Y), z.WithElement(lane, value.Z));
}
