using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics.Legacy;

/// <summary>
/// A contact point. The anchor is the point's offset from shape A's origin in world orientation, which keeps precision at large coordinates.
/// The id names the pair of features that produced the point so warm starting can match it across steps; the impulses are the solver's
/// accumulated results, carried to the next step when the id matches.
/// </summary>
internal struct ManifoldPoint
{
    internal Vector2 AnchorA;
    internal float Separation;
    internal ushort Id;
    internal float NormalImpulse;
    internal float TangentImpulse;
}

[InlineArray(2)]
internal struct ManifoldPoints
{
    private ManifoldPoint _element;
}

/// <summary>Up to two contact points between two convex shapes; the normal points from shape A to shape B in world space.</summary>
internal struct Manifold
{
    internal Vector2 Normal;
    internal ManifoldPoints Points;
    internal int PointCount;
}
