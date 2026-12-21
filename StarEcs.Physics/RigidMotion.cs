using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace StarEcs.Physics;

/// <summary>A force and a torque, in newtons and newton metres, in one frame and about one point.</summary>
public readonly record struct Wrench(Vector3 Force, Vector3 Torque)
{
    public static Wrench Zero => default;

    public static Wrench operator +(Wrench a, Wrench b) => new(a.Force + b.Force, a.Torque + b.Torque);
}

/// <summary>What the motion step needs to know about a rigid body: its mass, its diagonal inertia and its quadratic drag coefficients.</summary>
public readonly record struct BodyProperties(double Mass, Vector3 Inertia, Vector3 LinearDrag, Vector3 AngularDrag);

/// <summary>Where a rigid body is and how it moves: world position in metres, rotation, world linear velocity and body-frame angular velocity.</summary>
public struct MotionState
{
    public double X, Y, Z;
    public Quaternion Rotation;
    public Vector3 Linear;
    public Vector3 Angular;
}

/// <summary>
/// The Newtonian step of one rigid body, one body at a time (physics spec C5). <see cref="PhysicsSpace.StepBodies{TWorld}"/> does the same arithmetic eight
/// bodies at a time; this form is for code that predicts a body's motion, and for checking the step.
/// </summary>
public static class RigidMotion
{
    /// <summary>The substeps one <see cref="Step"/> divides its time into; drag and the world direction of the applied wrench are recomputed in each.</summary>
    public const int Substeps = 4;

    /// <summary>
    /// Advances <paramref name="state"/> by <paramref name="seconds"/> under the body-frame <paramref name="applied"/> wrench, held constant in the body frame,
    /// plus quadratic drag. Angular velocity follows Euler's equations with the diagonal inertia, including the gyroscopic term, integrated with RK4; the
    /// rotation is renormalized each substep. Each substep's position change, v·h + ½·a·h², is computed in float and widened to double as it is added, so the
    /// position keeps full double precision.
    /// </summary>
    public static void Step(ref MotionState state, in BodyProperties body, in Wrench applied, double seconds)
    {
        float h = (float)(seconds / Substeps);
        float halfH = 0.5f * h;
        float halfHSq = 0.5f * h * h;
        float invMass = (float)(1.0 / body.Mass);
        Vector3 invInertia = Vector3.One / body.Inertia;

        double px = state.X, py = state.Y, pz = state.Z;
        Quaternion rotation = state.Rotation;
        Vector3 linear = state.Linear, angular = state.Angular;

        for (int substep = 0; substep < Substeps; substep++)
        {
            Vector3 bodyVelocity = Vector3.Transform(linear, Quaternion.Conjugate(rotation));
            Vector3 netForceWorld = Vector3.Transform(applied.Force + Drag(bodyVelocity, body.LinearDrag), rotation);
            Vector3 acceleration = netForceWorld * invMass;
            Vector3 displacement = linear * h + acceleration * halfHSq;
            px += displacement.X;
            py += displacement.Y;
            pz += displacement.Z;
            linear += acceleration * h;

            Vector3 k1 = AngularAcceleration(angular, body.Inertia, invInertia, body.AngularDrag, applied.Torque);
            Vector3 k2 = AngularAcceleration(angular + k1 * halfH, body.Inertia, invInertia, body.AngularDrag, applied.Torque);
            Vector3 k3 = AngularAcceleration(angular + k2 * halfH, body.Inertia, invInertia, body.AngularDrag, applied.Torque);
            Vector3 k4 = AngularAcceleration(angular + k3 * h, body.Inertia, invInertia, body.AngularDrag, applied.Torque);
            Vector3 nextAngular = angular + (k1 + 2 * k2 + 2 * k3 + k4) * (h / 6f);
            Vector3 midAngular = 0.5f * (angular + nextAngular);
            angular = nextAngular;

            Quaternion delta = rotation * new Quaternion(midAngular, 0) * halfH;
            rotation = Quaternion.Normalize(rotation + delta);
        }

        (state.X, state.Y, state.Z) = (px, py, pz);
        state.Rotation = rotation;
        state.Linear = linear;
        state.Angular = angular;
    }

    /// <summary>The quadratic drag on a body moving at <paramref name="bodyVelocity"/>: −c·v·|v| on each axis. Serves force and torque alike.</summary>
    public static Vector3 Drag(Vector3 bodyVelocity, Vector3 coefficients) => -coefficients * bodyVelocity * Vector3.Abs(bodyVelocity);

    /// <summary>The speed at which <paramref name="force"/> along one axis balances drag of <paramref name="coefficient"/> on it: √(F/c); infinite for c = 0.</summary>
    public static double TerminalSpeed(double force, double coefficient) => coefficient == 0 ? double.PositiveInfinity : Math.Sqrt(force / coefficient);

    private static Vector3 AngularAcceleration(Vector3 omega, Vector3 inertia, Vector3 invInertia, Vector3 angularDrag, Vector3 appliedTorque) =>
        (appliedTorque + Drag(omega, angularDrag) - Vector3.Cross(omega, inertia * omega)) * invInertia;

    /// <summary>
    /// <see cref="Step"/> for eight bodies starting at lane <paramref name="index"/> of a piece. It writes back position, rotation and velocities, masked to
    /// the matched lanes, and clears the wrench.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void StepLanes(int index, float seconds, PositionComponent.Columns positions, RotationComponent.Columns rotations, LinearVelocityComponent.Columns linear,
        AngularVelocityComponent.Columns angular, WrenchComponent.Columns wrenches, MassComponent.ReadOnlyColumns masses, InertiaComponent.ReadOnlyColumns inertias,
        DragComponent.ReadOnlyColumns drags)
    {
        Vector256<float> h = Vector256.Create(seconds / Substeps);
        Vector256<float> halfH = Vector256.Create(0.5f * (seconds / Substeps));
        Vector256<float> sixthH = Vector256.Create(seconds / Substeps / 6f);
        Vector256<float> halfHSq = Vector256.Create(0.5f * (seconds / Substeps) * (seconds / Substeps));
        Vector256<float> halfF = Vector256.Create(0.5f);
        Vector256<float> oneF = Vector256.Create(1f);
        Vector256<float> twoF = Vector256.Create(2f);
        Vector256<double> oneD = Vector256.Create(1.0);
        Vector256<float> zeroF = Vector256<float>.Zero;

        Vector256<double> pxLo = positions.X.Load(index), pxHi = positions.X.Load(index + 4);
        Vector256<double> pyLo = positions.Y.Load(index), pyHi = positions.Y.Load(index + 4);
        Vector256<double> pzLo = positions.Z.Load(index), pzHi = positions.Z.Load(index + 4);
        Vector256<float> qx = rotations.X.Load(index), qy = rotations.Y.Load(index), qz = rotations.Z.Load(index), qw = rotations.W.Load(index);

        Vector256<float> vx = linear.X.Load(index), vy = linear.Y.Load(index), vz = linear.Z.Load(index);
        Vector256<float> wx = angular.X.Load(index), wy = angular.Y.Load(index), wz = angular.Z.Load(index);

        Vector256<float> fx = wrenches.ForceX.Load(index), fy = wrenches.ForceY.Load(index), fz = wrenches.ForceZ.Load(index);
        Vector256<float> tx = wrenches.TorqueX.Load(index), ty = wrenches.TorqueY.Load(index), tz = wrenches.TorqueZ.Load(index);

        Vector256<float> invMass = Vector256.Narrow(oneD / masses.Kilograms.Load(index), oneD / masses.Kilograms.Load(index + 4));
        Vector256<float> ix = inertias.X.Load(index), iy = inertias.Y.Load(index), iz = inertias.Z.Load(index);
        Vector256<float> invIx = oneF / ix, invIy = oneF / iy, invIz = oneF / iz;
        Vector256<float> dlx = drags.LinearX.Load(index), dly = drags.LinearY.Load(index), dlz = drags.LinearZ.Load(index);
        Vector256<float> dax = drags.AngularX.Load(index), day = drags.AngularY.Load(index), daz = drags.AngularZ.Load(index);

        for (int substep = 0; substep < Substeps; substep++)
        {
            // Rotate the world linear velocity into the body frame using conjugate(q).
            Vector256<float> vtx = twoF * (qy * vz - qz * vy);
            Vector256<float> vty = twoF * (qz * vx - qx * vz);
            Vector256<float> vtz = twoF * (qx * vy - qy * vx);
            Vector256<float> vbx = vx - qw * vtx + (qy * vtz - qz * vty);
            Vector256<float> vby = vy - qw * vty + (qz * vtx - qx * vtz);
            Vector256<float> vbz = vz - qw * vtz + (qx * vty - qy * vtx);

            // Net body force = applied force + quadratic body-frame drag.
            Vector256<float> fbx = fx - dlx * vbx * Vector256.Abs(vbx);
            Vector256<float> fby = fy - dly * vby * Vector256.Abs(vby);
            Vector256<float> fbz = fz - dlz * vbz * Vector256.Abs(vbz);

            // Rotate the net body force into the world frame using q.
            Vector256<float> ftx = twoF * (qy * fbz - qz * fby);
            Vector256<float> fty = twoF * (qz * fbx - qx * fbz);
            Vector256<float> ftz = twoF * (qx * fby - qy * fbx);
            Vector256<float> ax = (fbx + qw * ftx + (qy * ftz - qz * fty)) * invMass;
            Vector256<float> ay = (fby + qw * fty + (qz * ftx - qx * ftz)) * invMass;
            Vector256<float> az = (fbz + qw * ftz + (qx * fty - qy * ftx)) * invMass;

            // The exact constant-force displacement v·h + ½·a·h², widened from float to double as it is added.
            (Vector256<double> dxLo, Vector256<double> dxHi) = Vector256.Widen(vx * h + ax * halfHSq);
            (Vector256<double> dyLo, Vector256<double> dyHi) = Vector256.Widen(vy * h + ay * halfHSq);
            (Vector256<double> dzLo, Vector256<double> dzHi) = Vector256.Widen(vz * h + az * halfHSq);
            pxLo += dxLo;
            pxHi += dxHi;
            pyLo += dyLo;
            pyHi += dyHi;
            pzLo += dzLo;
            pzHi += dzHi;
            vx += ax * h;
            vy += ay * h;
            vz += az * h;

            // Euler's equations with diagonal inertia and the gyroscopic term ω × (I·ω), integrated with RK4 so tumbling stays stable.
            (Vector256<float> k1x, Vector256<float> k1y, Vector256<float> k1z) = AngularAcceleration(wx, wy, wz, ix, iy, iz, invIx, invIy, invIz, dax, day, daz, tx, ty, tz);
            (Vector256<float> k2x, Vector256<float> k2y, Vector256<float> k2z) = AngularAcceleration(wx + k1x * halfH, wy + k1y * halfH, wz + k1z * halfH, ix, iy, iz, invIx, invIy, invIz, dax, day, daz, tx, ty, tz);
            (Vector256<float> k3x, Vector256<float> k3y, Vector256<float> k3z) = AngularAcceleration(wx + k2x * halfH, wy + k2y * halfH, wz + k2z * halfH, ix, iy, iz, invIx, invIy, invIz, dax, day, daz, tx, ty, tz);
            (Vector256<float> k4x, Vector256<float> k4y, Vector256<float> k4z) = AngularAcceleration(wx + k3x * h, wy + k3y * h, wz + k3z * h, ix, iy, iz, invIx, invIy, invIz, dax, day, daz, tx, ty, tz);
            Vector256<float> nwx = wx + (k1x + twoF * k2x + twoF * k3x + k4x) * sixthH;
            Vector256<float> nwy = wy + (k1y + twoF * k2y + twoF * k3y + k4y) * sixthH;
            Vector256<float> nwz = wz + (k1z + twoF * k2z + twoF * k3z + k4z) * sixthH;
            Vector256<float> mwx = halfF * (wx + nwx), mwy = halfF * (wy + nwy), mwz = halfF * (wz + nwz);
            wx = nwx;
            wy = nwy;
            wz = nwz;

            // The body-frame quaternion derivative at the midpoint ω: q' = ½ · q · (ω, 0), then renormalize.
            Vector256<float> nqx = qx + halfH * (qw * mwx + qy * mwz - qz * mwy);
            Vector256<float> nqy = qy + halfH * (qw * mwy + qz * mwx - qx * mwz);
            Vector256<float> nqz = qz + halfH * (qw * mwz + qx * mwy - qy * mwx);
            Vector256<float> nqw = qw + halfH * (-qx * mwx - qy * mwy - qz * mwz);
            Vector256<float> invLen = oneF / Vector256.Sqrt(nqx * nqx + nqy * nqy + nqz * nqz + nqw * nqw);
            qx = nqx * invLen;
            qy = nqy * invLen;
            qz = nqz * invLen;
            qw = nqw * invLen;
        }

        positions.X.Store(index, pxLo);
        positions.X.Store(index + 4, pxHi);
        positions.Y.Store(index, pyLo);
        positions.Y.Store(index + 4, pyHi);
        positions.Z.Store(index, pzLo);
        positions.Z.Store(index + 4, pzHi);
        rotations.X.Store(index, qx);
        rotations.Y.Store(index, qy);
        rotations.Z.Store(index, qz);
        rotations.W.Store(index, qw);

        linear.X.Store(index, vx);
        linear.Y.Store(index, vy);
        linear.Z.Store(index, vz);
        angular.X.Store(index, wx);
        angular.Y.Store(index, wy);
        angular.Z.Store(index, wz);

        wrenches.ForceX.Store(index, zeroF);
        wrenches.ForceY.Store(index, zeroF);
        wrenches.ForceZ.Store(index, zeroF);
        wrenches.TorqueX.Store(index, zeroF);
        wrenches.TorqueY.Store(index, zeroF);
        wrenches.TorqueZ.Store(index, zeroF);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector256<float> Ax, Vector256<float> Ay, Vector256<float> Az) AngularAcceleration(
        Vector256<float> wx, Vector256<float> wy, Vector256<float> wz,
        Vector256<float> ix, Vector256<float> iy, Vector256<float> iz,
        Vector256<float> invIx, Vector256<float> invIy, Vector256<float> invIz,
        Vector256<float> dax, Vector256<float> day, Vector256<float> daz,
        Vector256<float> tx, Vector256<float> ty, Vector256<float> tz)
    {
        Vector256<float> iwx = ix * wx, iwy = iy * wy, iwz = iz * wz;
        return (
            (tx - dax * wx * Vector256.Abs(wx) - (wy * iwz - wz * iwy)) * invIx,
            (ty - day * wy * Vector256.Abs(wy) - (wz * iwx - wx * iwz)) * invIy,
            (tz - daz * wz * Vector256.Abs(wz) - (wx * iwy - wy * iwx)) * invIz);
    }
}
