using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics;

/// <summary>A body while the pile it is in is solved, in the world frame.</summary>
internal struct PileBody
{
    /// <summary>The body's index entry. The pile's first body stands for everything immovable and has none.</summary>
    public int Entry;

    public float InverseMass;

    /// <summary>The rows of the inverse inertia. They are zero, as the inverse mass is, for a body that nothing moves.</summary>
    public Vector3 TurnX, TurnY, TurnZ;

    public Vector3 Linear, Angular;

    /// <summary>What the tick's forces add to the velocities in each substep.</summary>
    public Vector3 LinearGain, AngularGain;

    /// <summary>How far the body has moved and turned since the tick began, the turn as a rotation vector.</summary>
    public Vector3 Moved, Turned;

    /// <summary>How far the body would turn in the whole tick if no contact changed its spin.</summary>
    public Vector3 FreeTurn;

    /// <summary>How far overlaps at the start of the tick push the body.</summary>
    public Vector3 Push;

    /// <summary>Whether some contact changed the body's path or velocity.</summary>
    public bool IsPushed;

    /// <summary>Whether the body is deep in a heavier one that holds it, or leaves it to their contacts, so that it may be pushed from two sides at once.</summary>
    public bool IsWedged;

    /// <summary>What a torque impulse adds to the angular velocity.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector3 TurnFrom(Vector3 torque) => new(Vector3.Dot(TurnX, torque), Vector3.Dot(TurnY, torque), Vector3.Dot(TurnZ, torque));

    /// <summary>The body's rotation now, if it began the tick with <paramref name="start"/>.</summary>
    public readonly Quaternion TurnedFrom(Quaternion start) => Turn(start, Turned);

    /// <summary>The body's rotation at the end of the tick, if it would have been <paramref name="free"/> without contacts.</summary>
    public readonly Quaternion TurnedByContacts(Quaternion free) => Turn(free, Turned - FreeTurn);

    /// <summary>What turned a body on from one rotation vector to another, both as in <see cref="Turned"/>.</summary>
    public static Quaternion TurnBetween(Vector3 from, Vector3 to) => Turn(Quaternion.Identity, to) * Quaternion.Conjugate(Turn(Quaternion.Identity, from));

    private static Quaternion Turn(Quaternion rotation, Vector3 by)
    {
        float angle = by.Length();
        Quaternion turn = angle > 1e-9f ? new Quaternion(by * (MathF.Sin(angle * 0.5f) / angle), MathF.Cos(angle * 0.5f)) : Quaternion.Identity;
        return Quaternion.Normalize(turn * rotation);
    }
}

/// <summary>
/// One way in which two bodies push on each other: along a direction at a point, or, with a direction of zero, about an axis. It holds what that push does to
/// each body, so solving it takes a few products.
/// </summary>
internal struct ContactRow
{
    public Vector3 Direction;

    /// <summary>The torque a unit push puts on each body, and what that adds to its angular velocity.</summary>
    public Vector3 TorqueA, TorqueB, TurnA, TurnB;

    /// <summary>The impulse that changes the speed along the row by one.</summary>
    public float Mass;

    /// <summary>The push of this substep, on B along the direction and on A against it.</summary>
    public float Impulse;

    internal static ContactRow Along(in PileBody a, in PileBody b, Vector3 leverA, Vector3 leverB, Vector3 direction) =>
        Create(a, b, direction, Vector3.Cross(leverA, direction), Vector3.Cross(leverB, direction));

    internal static ContactRow About(in PileBody a, in PileBody b, Vector3 axis) => Create(a, b, Vector3.Zero, axis, axis);

    private static ContactRow Create(in PileBody a, in PileBody b, Vector3 direction, Vector3 torqueA, Vector3 torqueB)
    {
        Vector3 turnA = a.TurnFrom(torqueA), turnB = b.TurnFrom(torqueB);
        float resistance = (a.InverseMass + b.InverseMass) * direction.LengthSquared() + Vector3.Dot(torqueA, turnA) + Vector3.Dot(torqueB, turnB);
        return new ContactRow { Direction = direction, TorqueA = torqueA, TorqueB = torqueB, TurnA = turnA, TurnB = turnB, Mass = resistance > 0 ? 1 / resistance : 0 };
    }

    /// <summary>How fast B moves away from A along the row.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly float Speed(in PileBody a, in PileBody b) =>
        Vector3.Dot(b.Linear - a.Linear, Direction) + Vector3.Dot(b.Angular, TorqueB) - Vector3.Dot(a.Angular, TorqueA);

    /// <summary>How far B has moved away from A along the row since the tick began.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly float Parted(in PileBody a, in PileBody b) =>
        Vector3.Dot(b.Moved - a.Moved, Direction) + Vector3.Dot(b.Turned, TorqueB) - Vector3.Dot(a.Turned, TorqueA);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void Push(ref PileBody a, ref PileBody b, float impulse)
    {
        a.Linear -= Direction * (impulse * a.InverseMass);
        a.Angular -= TurnA * impulse;
        b.Linear += Direction * (impulse * b.InverseMass);
        b.Angular += TurnB * impulse;
    }

    /// <summary>Makes <paramref name="impulse"/> the push of this substep.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushTo(ref PileBody a, ref PileBody b, float impulse)
    {
        Push(ref a, ref b, impulse - Impulse);
        Impulse = impulse;
    }
}

/// <summary>One point of a <see cref="Patch"/>.</summary>
internal struct PatchPoint
{
    /// <summary>The push along the patch's normal, never negative.</summary>
    public ContactRow Press;

    /// <summary>From each body's centre of mass to the point.</summary>
    public Vector3 LeverA, LeverB;

    /// <summary>Where the point was found, from where A's origin is when the tick begins.</summary>
    public Vector3 At;

    /// <summary>How far the point is from the middle of the patch.</summary>
    public float FromMiddle;

    /// <summary>How far apart the surfaces are at the point when the tick begins, negative where they overlap.</summary>
    public float Gap;

    /// <summary>How fast the point would close if nothing touched.</summary>
    public float Closing;

    /// <summary>The speed at which the point springs back once it is struck.</summary>
    public float Bounce;

    /// <summary>Whether the point was struck and has still to be given its bounce.</summary>
    public bool Struck;

    /// <summary>Whether the bodies are so far apart at the point that something else must have parted them. Ones that only tremble against each other are not.</summary>
    public bool HasParted;

    /// <summary>All the impulse along the normal in this tick.</summary>
    public float Total;
}

[InlineArray(Manifold.MaxPoints)]
internal struct PatchPoints
{
    private PatchPoint _first;
}

/// <summary>The pushes of points that a patch lost in the course of a tick, because its bodies turned against each other.</summary>
internal struct EarlierPushes
{
    /// <summary>All their impulse on B.</summary>
    public Vector3 Impulse;

    /// <summary>The impulse of the point that pushed hardest, along which normal, where it was found and how fast it closed, as in <see cref="PatchPoint"/>.</summary>
    public float Hardest;
    public Vector3 Normal, At;
    public float Closing;

    internal void Add(in PatchPoint point, Vector3 normal)
    {
        Impulse += normal * point.Total;
        if (point.Total > Hardest) (Hardest, Normal, At, Closing) = (point.Total, normal, point.At, point.Closing);
    }
}

/// <summary>Where two primitives of a pile touch or nearly do: up to four points that press, and the friction of them all together.</summary>
internal struct Patch
{
    public int BodyA, BodyB, PrimitiveA, PrimitiveB;

    /// <summary>The unit direction from A toward B.</summary>
    public Vector3 Normal;

    public PatchPoints Points;
    public int Count;

    /// <summary>
    /// Friction: two directions across the normal at the middle of the points, and the turn about the normal. One set for the patch holds a body as well as one
    /// for each point, and costs less.
    /// </summary>
    public ContactRow SlideU, SlideV, Twist;

    public float Friction, Restitution;

    /// <summary>How far the two may overlap and still count as only touching.</summary>
    public float Tolerance;

    /// <summary>The length by which a point is recognised from one tick to the next.</summary>
    public float Size;

    /// <summary>The smallest gap of the points when the tick begins.</summary>
    public float Gap;

    /// <summary>When the primitives touch if nothing changes their paths, or 0, and how far they overlap when the tick begins.</summary>
    public float Time, Depth;

    /// <summary>How far A has moved, and how far B has moved against A, when they stand as they do where the points were found.</summary>
    public Vector3 MovedA, Parted;

    /// <summary>How far each body has turned since the tick began, as they stand where the points were found.</summary>
    public Vector3 TurnedA, TurnedB;

    /// <summary>Whether the patch pushed on its bodies at any moment of the tick, even if it took that back again.</summary>
    public bool HasPushed;

    /// <summary>What points that the patch no longer has did in this tick.</summary>
    public EarlierPushes Earlier;

    /// <summary>How hard the patch has pushed its bodies apart so far, so that others which are pushed out of an overlap do not push one into the other.</summary>
    public float Push;

    [UnscopedRef]
    public Span<PatchPoint> Used => ((Span<PatchPoint>)Points)[..Count];
}

/// <summary>What a patch keeps for the next tick: how hard each point kept pressing, and how hard friction held.</summary>
internal struct PatchMemory
{
    public int PrimitiveA, PrimitiveB, Count;
    public PointMemories Points;

    /// <summary>The direction from A toward B, in A's frame.</summary>
    public Vector3 Normal;

    /// <summary>The friction on B, in A's frame, and the twist about the normal.</summary>
    public Vector3 Slide;
    public float Twist;

    /// <summary>How hard the pile was driven together, as the greatest speed at which points that were near before would have closed.</summary>
    public float Drive;

    /// <summary>Whether some point pressed at the end of the tick.</summary>
    public bool HasPressed;

    /// <summary>The smallest gap of the points as the tick left them. An overlap that is deeper when the next tick begins has another cause.</summary>
    public float Gap;
}

/// <summary>Where one point was, in A's frame, and how hard it pressed.</summary>
internal struct PointMemory
{
    public Vector3 At;
    public float Impulse;
}

[InlineArray(Manifold.MaxPoints)]
internal struct PointMemories
{
    private PointMemory _first;
}
