using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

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
/// The Newtonian step of one rigid body, one body at a time. <see cref="PhysicsSpace.StepBodies{TWorld}"/> does the same arithmetic eight
/// bodies at a time; this form is for code that predicts a body's motion, and for checking the step.
/// </summary>
public static class RigidMotion
{
    /// <summary>The substeps one <see cref="Step"/> divides its time into; drag and the world direction of the applied wrench are recomputed in each.</summary>
    public const int Substeps = 4;

    /// <summary>
    /// Advances <paramref name="state"/> by <paramref name="seconds"/> under the body-frame <paramref name="applied"/> wrench, held constant in the body frame,
    /// plus quadratic drag. Each substep's position change, v·h + ½·a·h², is computed in float and widened to double as it is added, so the position keeps full
    /// double precision. The arithmetic is the step's own, one operation for one, with the same multiply-adds fused, so the result equals the step's to the bit.
    /// </summary>
    /// <remarks>
    /// Angular velocity follows Euler's equations with the diagonal inertia. A substep applies torque and drag for half its time, turns the body with the
    /// gyroscopic term alone, and applies torque and drag for the other half. Neither part can make a spin grow without bound, however fast it is: drag
    /// divides the spin by 1 + ½·h·(c/I)·|ω|, which is its exact solution without torque and balances a constant torque at exactly the terminal spin, and the turn
    /// keeps the length of the angular momentum. The rotation turns by the same amount, so the angular momentum in the world stays the same without torque and
    /// drag. A method that subtracts the drag overshoots zero by more each time once h·(c/I)·|ω| is above two or three.
    /// </remarks>
    public static void Step(ref MotionState state, in BodyProperties body, in Wrench applied, double seconds)
    {
        if (!(double.IsFinite(seconds) && seconds > 0))
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "The step duration must be finite and greater than zero.");
        if (!PhysicsValidation.IsValidMass(body.Mass))
            throw new ArgumentException($"Mass {body.Mass} kg must be finite, greater than zero and invertible in float.", nameof(body));
        if (!PhysicsValidation.IsValidInertia(body.Inertia))
            throw new ArgumentException("Body inertia must have finite positive components invertible in float.", nameof(body));
        if (!(PhysicsValidation.IsNonNegativeFinite(body.LinearDrag) && PhysicsValidation.IsNonNegativeFinite(body.AngularDrag)))
            throw new ArgumentException("Drag coefficients must be finite and at least zero.", nameof(body));
        if (!PhysicsValidation.IsFinite(state.X, state.Y, state.Z))
            throw new ArgumentException("State position must be finite.", nameof(state));
        if (!PhysicsValidation.IsUnitQuaternion(state.Rotation))
            throw new ArgumentException("State rotation must be a finite unit quaternion.", nameof(state));
        if (!(PhysicsValidation.IsFinite(state.Linear) && PhysicsValidation.IsFinite(state.Angular)))
            throw new ArgumentException("State velocities must be finite.", nameof(state));
        if (!(PhysicsValidation.IsFinite(applied.Force) && PhysicsValidation.IsFinite(applied.Torque)))
            throw new ArgumentException("Applied wrench must be finite.", nameof(applied));

        float h = (float)(seconds / Substeps);
        float halfH = 0.5f * h, halfHSq = 0.5f * h * h;
        float invMass = (float)(1.0 / body.Mass);
        float ix = body.Inertia.X, iy = body.Inertia.Y, iz = body.Inertia.Z;
        float halfInvIx = 0.5f / ix, halfInvIy = 0.5f / iy, halfInvIz = 0.5f / iz;
        float dlx = body.LinearDrag.X, dly = body.LinearDrag.Y, dlz = body.LinearDrag.Z;
        float dax = h * halfInvIx * body.AngularDrag.X, day = h * halfInvIy * body.AngularDrag.Y, daz = h * halfInvIz * body.AngularDrag.Z;
        float fx = applied.Force.X, fy = applied.Force.Y, fz = applied.Force.Z;
        float gainX = h * halfInvIx * applied.Torque.X, gainY = h * halfInvIy * applied.Torque.Y, gainZ = h * halfInvIz * applied.Torque.Z;

        double px = state.X, py = state.Y, pz = state.Z;
        float qx = state.Rotation.X, qy = state.Rotation.Y, qz = state.Rotation.Z, qw = state.Rotation.W;
        float vx = state.Linear.X, vy = state.Linear.Y, vz = state.Linear.Z;
        float wx = state.Angular.X, wy = state.Angular.Y, wz = state.Angular.Z;

        for (int substep = 0; substep < Substeps; substep++)
        {
            Cross(qx, qy, qz, vx, vy, vz, out float tvx, out float tvy, out float tvz);
            (tvx, tvy, tvz) = (tvx + tvx, tvy + tvy, tvz + tvz);
            Cross(qx, qy, qz, tvx, tvy, tvz, out float uvx, out float uvy, out float uvz);
            float vbx = NegMulAdd(qw, tvx, vx) + uvx, vby = NegMulAdd(qw, tvy, vy) + uvy, vbz = NegMulAdd(qw, tvz, vz) + uvz;

            float fbx = NegMulAdd(dlx * vbx, MathF.Abs(vbx), fx), fby = NegMulAdd(dly * vby, MathF.Abs(vby), fy), fbz = NegMulAdd(dlz * vbz, MathF.Abs(vbz), fz);

            Cross(qx, qy, qz, fbx, fby, fbz, out float tfx, out float tfy, out float tfz);
            (tfx, tfy, tfz) = (tfx + tfx, tfy + tfy, tfz + tfz);
            Cross(qx, qy, qz, tfx, tfy, tfz, out float ufx, out float ufy, out float ufz);
            float ax = (MulAdd(qw, tfx, fbx) + ufx) * invMass, ay = (MulAdd(qw, tfy, fby) + ufy) * invMass, az = (MulAdd(qw, tfz, fbz) + ufz) * invMass;

            px += MulAdd(vx, h, ax * halfHSq);
            py += MulAdd(vy, h, ay * halfHSq);
            pz += MulAdd(vz, h, az * halfHSq);
            (vx, vy, vz) = (MulAdd(ax, h, vx), MulAdd(ay, h, vy), MulAdd(az, h, vz));

            (wx, wy, wz) = (HalfSpin(wx, gainX, dax), HalfSpin(wy, gainY, day), HalfSpin(wz, gainZ, daz));

            float lx = ix * wx, ly = iy * wy, lz = iz * wz;
            Cross(lx, ly, lz, wx, wy, wz, out float dx, out float dy, out float dz);
            float rx = MulAdd(dx * h, halfInvIx, wx) * halfH, ry = MulAdd(dy * h, halfInvIy, wy) * halfH, rz = MulAdd(dz * h, halfInvIz, wz) * halfH;
            ChangeByTurn(lx, ly, lz, rx, ry, rz, out dx, out dy, out dz);
            (rx, ry, rz) = (MulAdd(dx, halfInvIx, wx) * halfH, MulAdd(dy, halfInvIy, wy) * halfH, MulAdd(dz, halfInvIz, wz) * halfH);
            ChangeByTurn(lx, ly, lz, rx, ry, rz, out dx, out dy, out dz);
            (wx, wy, wz) = (MulAdd(dx + dx, halfInvIx, wx), MulAdd(dy + dy, halfInvIy, wy), MulAdd(dz + dz, halfInvIz, wz));

            (wx, wy, wz) = (HalfSpin(wx, gainX, dax), HalfSpin(wy, gainY, day), HalfSpin(wz, gainZ, daz));
            float nqx = NegMulAdd(qz, ry, MulAdd(qy, rz, MulAdd(qw, rx, qx)));
            float nqy = NegMulAdd(qx, rz, MulAdd(qz, rx, MulAdd(qw, ry, qy)));
            float nqz = NegMulAdd(qy, rx, MulAdd(qx, ry, MulAdd(qw, rz, qz)));
            float nqw = NegMulAdd(qz, rz, NegMulAdd(qy, ry, NegMulAdd(qx, rx, qw)));
            float invLength = 1f / MathF.Sqrt(MulAdd(nqx, nqx, MulAdd(nqy, nqy, MulAdd(nqz, nqz, nqw * nqw))));
            (qx, qy, qz, qw) = (nqx * invLength, nqy * invLength, nqz * invLength, nqw * invLength);
        }

        (state.X, state.Y, state.Z) = (px, py, pz);
        state.Rotation = new Quaternion(qx, qy, qz, qw);
        state.Linear = new Vector3(vx, vy, vz);
        state.Angular = new Vector3(wx, wy, wz);
    }

    /// <summary>The quadratic drag on a body moving at <paramref name="bodyVelocity"/>: −c·v·|v| on each axis. Serves force and torque alike.</summary>
    public static Vector3 Drag(Vector3 bodyVelocity, Vector3 coefficients) => -coefficients * bodyVelocity * Vector3.Abs(bodyVelocity);

    /// <summary>The speed at which <paramref name="force"/> along one axis balances drag of <paramref name="coefficient"/> on it: √(F/c); infinite for c = 0.</summary>
    public static double TerminalSpeed(double force, double coefficient) => coefficient == 0 ? double.PositiveInfinity : Math.Sqrt(force / coefficient);

    /// <summary>
    /// The spin about one axis after half a substep of torque and drag: (ω + <paramref name="gain"/>) / (1 + <paramref name="damping"/>·|ω|), with gain ½·h·τ/I
    /// and damping ½·h·c/I.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float HalfSpin(float w, float gain, float damping) => (w + gain) / MulAdd(damping, MathF.Abs(w), 1f);

    /// <summary>
    /// How much a vector that stands still in the world changes in the frame of a body that turns by the quaternion (r, 1), whose length need not be one. The changed
    /// vector is as long as before for every r.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ChangeByTurn(float x, float y, float z, float rx, float ry, float rz, out float dx, out float dy, out float dz)
    {
        float scale = 2f / MulAdd(rx, rx, MulAdd(ry, ry, MulAdd(rz, rz, 1f)));
        Cross(x, y, z, rx, ry, rz, out float tx, out float ty, out float tz);
        (tx, ty, tz) = (tx * scale, ty * scale, tz * scale);
        Cross(tx, ty, tz, rx, ry, rz, out float ux, out float uy, out float uz);
        (dx, dy, dz) = (tx + ux, ty + uy, tz + uz);
    }

    /// <summary>The cross product a × b.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Cross(float ax, float ay, float az, float bx, float by, float bz, out float x, out float y, out float z)
    {
        x = MulSub(ay, bz, az * by);
        y = MulSub(az, bx, ax * bz);
        z = MulSub(ax, by, ay * bx);
    }

    /// <summary>a·b + c, rounded once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float MulAdd(float a, float b, float c) => MathF.FusedMultiplyAdd(a, b, c);

    /// <summary>a·b − c, rounded once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float MulSub(float a, float b, float c) => MathF.FusedMultiplyAdd(a, b, -c);

    /// <summary>c − a·b, rounded once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float NegMulAdd(float a, float b, float c) => MathF.FusedMultiplyAdd(-a, b, c);

    /// <summary>
    /// <see cref="Step"/> for the bodies of a piece whose bits <paramref name="mask"/> has, eight lanes at a time. It writes back position, rotation and
    /// velocities, masked to the matched lanes, and clears the wrench.
    /// </summary>
    internal static unsafe void StepPiece(ulong mask, float seconds, PositionComponent.Columns positions, RotationComponent.Columns rotations, LinearVelocityComponent.Columns linear,
        AngularVelocityComponent.Columns angular, WrenchComponent.Columns wrenches, MassComponent.ReadOnlyColumns masses, InertiaComponent.ReadOnlyColumns inertias,
        DragComponent.ReadOnlyColumns drags)
    {
        // The stack is aligned to 16 bytes only. A vector that crosses a cache line is slow to read back after it was written, which can cost a fifth of the
        // step's time, so the vectors live in a block aligned to their own size.
        byte* room = stackalloc byte[sizeof(StepBlock) + 31];
        ref StepBlock block = ref *(StepBlock*)(((nint)room + 31) & ~31);
        ref StateLanes state = ref block.State;
        ref BodyLanes body = ref block.Body;
        ref TimeLanes time = ref block.Time;

        float h = seconds / Substeps;
        (time.H, time.HalfH, time.HalfHSq) = (Vector256.Create(h), Vector256.Create(0.5f * h), Vector256.Create(0.5f * h * h));
        Vector256<float> halfF = Vector256.Create(0.5f), zeroF = Vector256<float>.Zero;
        Vector256<double> oneD = Vector256.Create(1.0);

        for (int index = 0; index < 64; index += 8)
        {
            if (((mask >> index) & 0xFF) == 0) continue;

            state.PxLo = positions.X.Load(index);
            state.PxHi = positions.X.Load(index + 4);
            state.PyLo = positions.Y.Load(index);
            state.PyHi = positions.Y.Load(index + 4);
            state.PzLo = positions.Z.Load(index);
            state.PzHi = positions.Z.Load(index + 4);
            state.Qx = rotations.X.Load(index);
            state.Qy = rotations.Y.Load(index);
            state.Qz = rotations.Z.Load(index);
            state.Qw = rotations.W.Load(index);
            state.Vx = linear.X.Load(index);
            state.Vy = linear.Y.Load(index);
            state.Vz = linear.Z.Load(index);
            state.Wx = angular.X.Load(index);
            state.Wy = angular.Y.Load(index);
            state.Wz = angular.Z.Load(index);

            body.Fx = wrenches.ForceX.Load(index);
            body.Fy = wrenches.ForceY.Load(index);
            body.Fz = wrenches.ForceZ.Load(index);
            body.InvMass = Vector256.Narrow(oneD / masses.Kilograms.Load(index), oneD / masses.Kilograms.Load(index + 4));
            body.Ix = inertias.X.Load(index);
            body.Iy = inertias.Y.Load(index);
            body.Iz = inertias.Z.Load(index);
            body.HalfInvIx = halfF / body.Ix;
            body.HalfInvIy = halfF / body.Iy;
            body.HalfInvIz = halfF / body.Iz;
            Vector256<float> perTorqueX = time.H * body.HalfInvIx, perTorqueY = time.H * body.HalfInvIy, perTorqueZ = time.H * body.HalfInvIz;
            body.GainX = perTorqueX * wrenches.TorqueX.Load(index);
            body.GainY = perTorqueY * wrenches.TorqueY.Load(index);
            body.GainZ = perTorqueZ * wrenches.TorqueZ.Load(index);
            body.Dax = perTorqueX * drags.AngularX.Load(index);
            body.Day = perTorqueY * drags.AngularY.Load(index);
            body.Daz = perTorqueZ * drags.AngularZ.Load(index);
            body.Dlx = drags.LinearX.Load(index);
            body.Dly = drags.LinearY.Load(index);
            body.Dlz = drags.LinearZ.Load(index);

            for (int substep = 0; substep < Substeps; substep++) StepLanes(ref state, in body, in time);

            positions.X.Store(index, state.PxLo);
            positions.X.Store(index + 4, state.PxHi);
            positions.Y.Store(index, state.PyLo);
            positions.Y.Store(index + 4, state.PyHi);
            positions.Z.Store(index, state.PzLo);
            positions.Z.Store(index + 4, state.PzHi);
            rotations.X.Store(index, state.Qx);
            rotations.Y.Store(index, state.Qy);
            rotations.Z.Store(index, state.Qz);
            rotations.W.Store(index, state.Qw);
            linear.X.Store(index, state.Vx);
            linear.Y.Store(index, state.Vy);
            linear.Z.Store(index, state.Vz);
            angular.X.Store(index, state.Wx);
            angular.Y.Store(index, state.Wy);
            angular.Z.Store(index, state.Wz);

            wrenches.ForceX.Store(index, zeroF);
            wrenches.ForceY.Store(index, zeroF);
            wrenches.ForceZ.Store(index, zeroF);
            wrenches.TorqueX.Store(index, zeroF);
            wrenches.TorqueY.Store(index, zeroF);
            wrenches.TorqueZ.Store(index, zeroF);
        }
    }

    /// <summary>
    /// One substep of eight bodies. It stays a method of its own: inlined among the loads and stores of the columns, it has more values at once than the JIT
    /// gives registers, and most of them then go through the stack.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StepLanes(ref StateLanes state, in BodyLanes body, in TimeLanes time)
    {
        Vector256<float> qx = state.Qx, qy = state.Qy, qz = state.Qz, qw = state.Qw;
        Vector256<float> vx = state.Vx, vy = state.Vy, vz = state.Vz;
        Vector256<float> wx = state.Wx, wy = state.Wy, wz = state.Wz;

        // Rotate the world linear velocity into the body frame using conjugate(q).
        Cross(qx, qy, qz, vx, vy, vz, out Vector256<float> tx, out Vector256<float> ty, out Vector256<float> tz);
        tx += tx;
        ty += ty;
        tz += tz;
        Cross(qx, qy, qz, tx, ty, tz, out Vector256<float> ux, out Vector256<float> uy, out Vector256<float> uz);
        Vector256<float> vbx = NegMulAdd(qw, tx, vx) + ux, vby = NegMulAdd(qw, ty, vy) + uy, vbz = NegMulAdd(qw, tz, vz) + uz;

        // Net body force = applied force + quadratic body-frame drag.
        Vector256<float> fbx = NegMulAdd(body.Dlx * vbx, Vector256.Abs(vbx), body.Fx);
        Vector256<float> fby = NegMulAdd(body.Dly * vby, Vector256.Abs(vby), body.Fy);
        Vector256<float> fbz = NegMulAdd(body.Dlz * vbz, Vector256.Abs(vbz), body.Fz);

        // Rotate the net body force into the world frame using q.
        Cross(qx, qy, qz, fbx, fby, fbz, out tx, out ty, out tz);
        tx += tx;
        ty += ty;
        tz += tz;
        Cross(qx, qy, qz, tx, ty, tz, out ux, out uy, out uz);
        Vector256<float> ax = (MulAdd(qw, tx, fbx) + ux) * body.InvMass;
        Vector256<float> ay = (MulAdd(qw, ty, fby) + uy) * body.InvMass;
        Vector256<float> az = (MulAdd(qw, tz, fbz) + uz) * body.InvMass;

        // The exact constant-force displacement v·h + ½·a·h², widened from float to double as it is added.
        (Vector256<double> dxLo, Vector256<double> dxHi) = Vector256.Widen(MulAdd(vx, time.H, ax * time.HalfHSq));
        (Vector256<double> dyLo, Vector256<double> dyHi) = Vector256.Widen(MulAdd(vy, time.H, ay * time.HalfHSq));
        (Vector256<double> dzLo, Vector256<double> dzHi) = Vector256.Widen(MulAdd(vz, time.H, az * time.HalfHSq));
        state.PxLo += dxLo;
        state.PxHi += dxHi;
        state.PyLo += dyLo;
        state.PyHi += dyHi;
        state.PzLo += dzLo;
        state.PzHi += dzHi;
        state.Vx = MulAdd(ax, time.H, vx);
        state.Vy = MulAdd(ay, time.H, vy);
        state.Vz = MulAdd(az, time.H, vz);

        // Torque and drag for the first half of the substep.
        wx = HalfSpin(wx, body.GainX, body.Dax);
        wy = HalfSpin(wy, body.GainY, body.Day);
        wz = HalfSpin(wz, body.GainZ, body.Daz);

        // The gyroscopic term: the angular momentum L stands still in the world, so in the body it turns the other way by the spin of the middle of the
        // substep. That spin is found in two looks, first from its rate of change now and then from half the change that turning by the first one gives.
        // r = ½·h·ω makes the quaternion (r, 1) that the body turns by.
        Vector256<float> lx = body.Ix * wx, ly = body.Iy * wy, lz = body.Iz * wz;
        Cross(lx, ly, lz, wx, wy, wz, out Vector256<float> dx, out Vector256<float> dy, out Vector256<float> dz);
        Vector256<float> rx = MulAdd(dx * time.H, body.HalfInvIx, wx) * time.HalfH;
        Vector256<float> ry = MulAdd(dy * time.H, body.HalfInvIy, wy) * time.HalfH;
        Vector256<float> rz = MulAdd(dz * time.H, body.HalfInvIz, wz) * time.HalfH;
        ChangeByTurn(lx, ly, lz, rx, ry, rz, out dx, out dy, out dz);
        rx = MulAdd(dx, body.HalfInvIx, wx) * time.HalfH;
        ry = MulAdd(dy, body.HalfInvIy, wy) * time.HalfH;
        rz = MulAdd(dz, body.HalfInvIz, wz) * time.HalfH;
        ChangeByTurn(lx, ly, lz, rx, ry, rz, out dx, out dy, out dz);
        wx = MulAdd(dx + dx, body.HalfInvIx, wx);
        wy = MulAdd(dy + dy, body.HalfInvIy, wy);
        wz = MulAdd(dz + dz, body.HalfInvIz, wz);

        // Torque and drag for the second half.
        state.Wx = HalfSpin(wx, body.GainX, body.Dax);
        state.Wy = HalfSpin(wy, body.GainY, body.Day);
        state.Wz = HalfSpin(wz, body.GainZ, body.Daz);

        // The body turns by the same quaternion: q · (r, 1), renormalized.
        Vector256<float> nqx = NegMulAdd(qz, ry, MulAdd(qy, rz, MulAdd(qw, rx, qx)));
        Vector256<float> nqy = NegMulAdd(qx, rz, MulAdd(qz, rx, MulAdd(qw, ry, qy)));
        Vector256<float> nqz = NegMulAdd(qy, rx, MulAdd(qx, ry, MulAdd(qw, rz, qz)));
        Vector256<float> nqw = NegMulAdd(qz, rz, NegMulAdd(qy, ry, NegMulAdd(qx, rx, qw)));
        Vector256<float> invLength = Vector256.Create(1f) / Vector256.Sqrt(MulAdd(nqx, nqx, MulAdd(nqy, nqy, MulAdd(nqz, nqz, nqw * nqw))));
        state.Qx = nqx * invLength;
        state.Qy = nqy * invLength;
        state.Qz = nqz * invLength;
        state.Qw = nqw * invLength;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> HalfSpin(Vector256<float> w, Vector256<float> gain, Vector256<float> damping) => (w + gain) / MulAdd(damping, Vector256.Abs(w), Vector256.Create(1f));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ChangeByTurn(Vector256<float> x, Vector256<float> y, Vector256<float> z, Vector256<float> rx, Vector256<float> ry, Vector256<float> rz,
        out Vector256<float> dx, out Vector256<float> dy, out Vector256<float> dz)
    {
        Vector256<float> scale = Vector256.Create(2f) / MulAdd(rx, rx, MulAdd(ry, ry, MulAdd(rz, rz, Vector256.Create(1f))));
        Cross(x, y, z, rx, ry, rz, out Vector256<float> tx, out Vector256<float> ty, out Vector256<float> tz);
        tx *= scale;
        ty *= scale;
        tz *= scale;
        Cross(tx, ty, tz, rx, ry, rz, out Vector256<float> ux, out Vector256<float> uy, out Vector256<float> uz);
        dx = tx + ux;
        dy = ty + uy;
        dz = tz + uz;
    }

    /// <summary>The cross product a × b.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Cross(Vector256<float> ax, Vector256<float> ay, Vector256<float> az, Vector256<float> bx, Vector256<float> by, Vector256<float> bz,
        out Vector256<float> x, out Vector256<float> y, out Vector256<float> z)
    {
        x = MulSub(ay, bz, az * by);
        y = MulSub(az, bx, ax * bz);
        z = MulSub(ax, by, ay * bx);
    }

    /// <summary>a·b + c, rounded once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> MulAdd(Vector256<float> a, Vector256<float> b, Vector256<float> c) => Fma.MultiplyAdd(a, b, c);

    /// <summary>a·b − c, rounded once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> MulSub(Vector256<float> a, Vector256<float> b, Vector256<float> c) => Fma.MultiplySubtract(a, b, c);

    /// <summary>c − a·b, rounded once.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> NegMulAdd(Vector256<float> a, Vector256<float> b, Vector256<float> c) => Fma.MultiplyAddNegated(a, b, c);

    /// <summary>What a substep changes of eight bodies: world position, rotation, world linear velocity and body-frame angular velocity.</summary>
    private struct StateLanes
    {
        public Vector256<double> PxLo, PxHi, PyLo, PyHi, PzLo, PzHi;
        public Vector256<float> Qx, Qy, Qz, Qw, Vx, Vy, Vz, Wx, Wy, Wz;
    }

    /// <summary>
    /// What every substep of eight bodies reads: applied force, inverse mass, linear drag, inertia, ½/I, and for half a substep the spin that the torque adds,
    /// ½·h·τ/I, and the angular drag as ½·h·c/I.
    /// </summary>
    private struct BodyLanes
    {
        public Vector256<float> Fx, Fy, Fz, InvMass, Dlx, Dly, Dlz, Ix, Iy, Iz, HalfInvIx, HalfInvIy, HalfInvIz, GainX, GainY, GainZ, Dax, Day, Daz;
    }

    /// <summary>The substep's length h, as ½·h and ½·h² too.</summary>
    private struct TimeLanes
    {
        public Vector256<float> H, HalfH, HalfHSq;
    }

    private struct StepBlock
    {
        public StateLanes State;
        public BodyLanes Body;
        public TimeLanes Time;
    }
}
