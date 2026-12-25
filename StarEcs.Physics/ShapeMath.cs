using System.Numerics;
using System.Runtime.CompilerServices;

namespace StarEcs.Physics;

/// <summary>Swept tests and distances for whole shapes, each a list of primitives.</summary>
internal static class ShapeMath
{
    /// <summary>
    /// Whether shape B, whose body origin starts at <paramref name="offsetB"/> from A's and moves by <paramref name="motion"/> over the tick while A rests,
    /// touches shape A, and where, in the frame of A's origin. Shapes that overlap at the start give their deepest overlap at time zero; otherwise the
    /// primitive pair that touches first gives the hit.
    /// </summary>
    internal static bool SweepShapes(ShapeTable table, in ShapeData shapeA, Quaternion rotationA, in ShapeData shapeB, Quaternion rotationB, Vector3 offsetB, Vector3 motion,
        out SweepHit hit) => SweepShapes(table, shapeA, rotationA, shapeB, rotationB, offsetB, motion, 0, default, false, out hit, out _, out _);

    /// <summary>
    /// As the sweep above. It also says whether the shapes are near: some primitives of theirs are within the touching tolerance, or <paramref name="reach"/>
    /// if that is more, when the tick begins. <paramref name="patches"/> counts the primitive pairs that are near or touch. The primitive pairs that have a patch
    /// in <paramref name="solved"/>, whose A is shape B if <paramref name="flipped"/>, are left out.
    /// </summary>
    internal static bool SweepShapes(ShapeTable table, in ShapeData shapeA, Quaternion rotationA, in ShapeData shapeB, Quaternion rotationB, Vector3 offsetB, Vector3 motion,
        float reach, ReadOnlySpan<Patch> solved, bool flipped, out SweepHit hit, out bool near, out int patches)
    {
        hit = default;
        bool found = false;
        near = false;
        patches = 0;
        ReadOnlySpan<PrimitiveData> primitivesA = table.PrimitivesOf(shapeA), primitivesB = table.PrimitivesOf(shapeB);
        for (int indexA = 0; indexA < primitivesA.Length; indexA++)
        {
            WorldPrimitive a = WorldPrimitive.Place(primitivesA[indexA], Vector3.Zero, rotationA);
            for (int indexB = 0; indexB < primitivesB.Length; indexB++)
            {
                if (!solved.IsEmpty && HasPatch(solved, flipped ? indexB : indexA, flipped ? indexA : indexB)) continue;
                ref readonly PrimitiveData dataB = ref primitivesB[indexB];
                Vector3 centreB = offsetB + Vector3.Transform(dataB.Centre, rotationB);
                if (!MayTouch(centreB - a.Centre, motion, 1, a.BoundRadius + dataB.BoundRadius + reach)) continue;

                WorldPrimitive b = WorldPrimitive.Place(dataB, offsetB, rotationB);
                bool hits = PrimitiveMath.Sweep(a, b, motion, 1, reach, out SweepHit candidate, out bool pairNear);
                near |= pairNear;
                if (hits || pairNear) patches++;
                if (!hits) continue;
                if (found && !(candidate.Time < hit.Time || (candidate.Time == 0 && hit.Time == 0 && candidate.Depth > hit.Depth))) continue;
                (found, hit) = (true, candidate);
            }
        }

        return found;
    }

    private static bool HasPatch(ReadOnlySpan<Patch> patches, int primitiveA, int primitiveB)
    {
        foreach (ref readonly Patch patch in patches)
            if (patch.PrimitiveA == primitiveA && patch.PrimitiveB == primitiveB)
                return true;
        return false;
    }

    /// <summary>
    /// Whether a ball of <paramref name="radius"/> that rests at the frame's origin is touched by a shape whose body origin starts at
    /// <paramref name="offset"/> and moves by <paramref name="motion"/>, no later than <paramref name="latest"/>. A ray or a particle moving along a path is
    /// this with the motion reversed, so the ball stays at the origin.
    /// </summary>
    internal static bool SweepBall(ShapeTable table, float radius, in ShapeData shape, Quaternion rotation, Vector3 offset, Vector3 motion, float latest, out SweepHit hit)
    {
        hit = default;
        bool found = false;
        WorldPrimitive ball = WorldPrimitive.Ball(Vector3.Zero, radius);
        foreach (ref readonly PrimitiveData data in table.PrimitivesOf(shape))
        {
            Vector3 centre = offset + Vector3.Transform(data.Centre, rotation);
            if (!MayTouch(centre, motion, latest, radius + data.BoundRadius)) continue;

            WorldPrimitive primitive = WorldPrimitive.Place(data, offset, rotation);
            if (!PrimitiveMath.Sweep(ball, primitive, motion, latest, out SweepHit candidate)) continue;
            if (found && !(candidate.Time < hit.Time || (candidate.Time == 0 && hit.Time == 0 && candidate.Depth > hit.Depth))) continue;
            (found, hit, latest) = (true, candidate, candidate.Time);
        }

        return found;
    }

    /// <summary>The distance from the frame's origin to the surface of a shape whose body origin is at <paramref name="offset"/>; zero inside it.</summary>
    internal static float DistanceToOrigin(ShapeTable table, in ShapeData shape, Quaternion rotation, Vector3 offset)
    {
        float nearest = float.PositiveInfinity;
        foreach (ref readonly PrimitiveData data in table.PrimitivesOf(shape))
        {
            WorldPrimitive primitive = WorldPrimitive.Place(data, offset, rotation);
            nearest = MathF.Min(nearest, PrimitiveMath.DistanceToPoint(Vector3.Zero, primitive));
        }

        return nearest;
    }

    /// <summary>
    /// Whether two bounding spheres whose centres start <paramref name="between"/> apart can come within reach while one moves by
    /// <paramref name="motion"/> until <paramref name="latest"/>. A cheap test before the exact one; it errs toward yes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool MayTouch(Vector3 between, Vector3 motion, float latest, float reach)
    {
        double bx = between.X, by = between.Y, bz = between.Z;
        double mx = motion.X, my = motion.Y, mz = motion.Z;
        double lengthSquared = mx * mx + my * my + mz * mz;
        double t = lengthSquared > 0 ? Math.Clamp(-(bx * mx + by * my + bz * mz) / lengthSquared, 0, latest) : 0;
        double cx = bx + mx * t, cy = by + my * t, cz = bz + mz * t;
        double betweenLength = Math.Sqrt(bx * bx + by * by + bz * bz);
        double slack = reach * 1.01 + 0.05 + 1e-6 * betweenLength;
        return cx * cx + cy * cy + cz * cz <= slack * slack;
    }
}

/// <summary>What an impulse needs to know about a body, and changes: its velocities. A particle or an immovable body has zero inverse inertia.</summary>
internal struct ImpulseBody
{
    /// <summary>World-frame linear velocity.</summary>
    public Vector3 Linear;

    /// <summary>Body-frame angular velocity.</summary>
    public Vector3 Angular;

    public Quaternion Rotation;
    public Vector3 InverseInertia;
    public float InverseMass;

    /// <summary>The world velocity of the point at <paramref name="lever"/> from the centre of mass.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector3 VelocityAt(Vector3 lever) => Linear + Vector3.Cross(Vector3.Transform(Angular, Rotation), lever);

    /// <summary>
    /// How much a unit impulse changes the speed of its own point, along itself, by turning the body, if its world-frame torque is <paramref name="torque"/>.
    /// Never negative. The angular velocity that the impulse adds must not be turned into the world frame for this: turning a vector leaves an error that does
    /// not shrink with it, about 2e-8, and a unit impulse turns a heavy ship by less than that.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly float TurnResistance(Vector3 torque)
    {
        Vector3 local = Vector3.Transform(torque, Quaternion.Conjugate(Rotation));
        return Vector3.Dot(local * local, InverseInertia);
    }

    /// <summary>Applies a world-frame impulse at <paramref name="lever"/> from the centre of mass.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Apply(Vector3 impulse, Vector3 lever)
    {
        Linear += impulse * InverseMass;
        Angular += Vector3.Transform(Vector3.Cross(lever, impulse), Quaternion.Conjugate(Rotation)) * InverseInertia;
    }
}

/// <summary>The one-pass impulse response.</summary>
internal static class Response
{
    /// <summary>The larger of two restitutions.</summary>
    internal static float CombineRestitution(float a, float b) => MathF.Max(a, b);

    /// <summary>The square root of the product of two friction coefficients.</summary>
    internal static float CombineFriction(float a, float b) => MathF.Sqrt(a) * MathF.Sqrt(b);

    /// <summary>
    /// Resolves one contact between <paramref name="a"/> and <paramref name="b"/>, whose normal points from a toward b. If the contact points are closing,
    /// it applies a normal impulse with <paramref name="restitution"/> and then a friction impulse against the sliding velocity, limited to
    /// <paramref name="friction"/> times the normal impulse. Returns the closing speed before the response, the normal impulse, and the whole impulse that
    /// went into b.
    /// </summary>
    internal static void Resolve(ref ImpulseBody a, ref ImpulseBody b, Vector3 leverA, Vector3 leverB, Vector3 normal, float restitution, float friction, out float closingSpeed,
        out float normalImpulse, out Vector3 impulseOnB)
    {
        Vector3 relative = b.VelocityAt(leverB) - a.VelocityAt(leverA);
        closingSpeed = -Vector3.Dot(relative, normal);
        normalImpulse = 0;
        impulseOnB = Vector3.Zero;
        if (!(closingSpeed > 0)) return;

        float resistance = Resistance(a, b, leverA, leverB, normal);
        if (!(resistance > 0)) return;
        normalImpulse = (1 + restitution) * closingSpeed / resistance;
        Vector3 impulse = normal * normalImpulse;
        a.Apply(-impulse, leverA);
        b.Apply(impulse, leverB);
        impulseOnB = impulse;
        if (!(friction > 0)) return;

        relative = b.VelocityAt(leverB) - a.VelocityAt(leverA);
        Vector3 sliding = relative - normal * Vector3.Dot(relative, normal);
        float slidingSpeed = sliding.Length();
        if (!(slidingSpeed > 1e-6f)) return;

        Vector3 tangent = sliding / slidingSpeed;
        float tangentResistance = Resistance(a, b, leverA, leverB, tangent);
        if (!(tangentResistance > 0)) return;
        float frictionImpulse = MathF.Min(slidingSpeed / tangentResistance, friction * normalImpulse);
        Vector3 against = tangent * -frictionImpulse;
        a.Apply(-against, leverA);
        b.Apply(against, leverB);
        impulseOnB += against;
    }

    /// <summary>How much the two bodies' relative speed along <paramref name="direction"/> at the contact changes per unit of impulse along it.</summary>
    private static float Resistance(in ImpulseBody a, in ImpulseBody b, Vector3 leverA, Vector3 leverB, Vector3 direction) =>
        a.InverseMass + b.InverseMass + a.TurnResistance(Vector3.Cross(leverA, direction)) + b.TurnResistance(Vector3.Cross(leverB, direction));
}
