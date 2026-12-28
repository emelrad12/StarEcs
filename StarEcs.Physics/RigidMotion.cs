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
/// The Newtonian step of a rigid body. <see cref="PhysicsSpace.StepBodies{TWorld}"/> takes it for every body of a world, eight at a time; <see cref="Step"/>
/// takes it for one body on its own, for code that predicts a body's motion.
/// </summary>
public static class RigidMotion
{
    /// <summary>The substeps one <see cref="Step"/> divides its time into; drag and the world direction of the applied wrench are recomputed in each.</summary>
    public const int Substeps = 4;

    /// <summary>
    /// Advances <paramref name="state"/> by <paramref name="seconds"/> under the body-frame <paramref name="applied"/> wrench, held constant in the body frame,
    /// plus quadratic drag. Each substep's position change, v·h + ½·a·h², is computed in float and widened to double as it is added, so the position keeps full
    /// double precision. It runs the substep that <see cref="PhysicsSpace.StepBodies{TWorld}"/> runs, so the result equals that step's to the bit.
    /// </summary>
    /// <remarks>
    /// Angular velocity follows Euler's equations with the diagonal inertia. A substep applies torque and drag for half its time, turns the body with the
    /// gyroscopic term alone, and applies torque and drag for the other half. Neither part can make a spin grow without bound, however fast it is: drag
    /// divides the spin by 1 + ½·h·(c/I)·|ω|, which is its exact solution without torque and balances a constant torque at exactly the terminal spin, and the turn
    /// keeps the length of the angular momentum. The rotation turns by the same amount, so the angular momentum in the world stays the same without torque and
    /// drag. A method that subtracts the drag overshoots zero by more each time once h·(c/I)·|ω| is above two or three. Only the arithmetic has a limit: from about
    /// a billion radians per second on it can overflow, and the result is then not finite.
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

        // The substep moves eight bodies, so here it moves the same one eight times.
        var block = new StepBlock();
        ref StateLanes lanes = ref block.State;
        lanes.PxLo = Vector256.Create(state.X);
        lanes.PyLo = Vector256.Create(state.Y);
        lanes.PzLo = Vector256.Create(state.Z);
        lanes.Qx = Vector256.Create(state.Rotation.X);
        lanes.Qy = Vector256.Create(state.Rotation.Y);
        lanes.Qz = Vector256.Create(state.Rotation.Z);
        lanes.Qw = Vector256.Create(state.Rotation.W);
        lanes.Vx = Vector256.Create(state.Linear.X);
        lanes.Vy = Vector256.Create(state.Linear.Y);
        lanes.Vz = Vector256.Create(state.Linear.Z);
        lanes.Wx = Vector256.Create(state.Angular.X);
        lanes.Wy = Vector256.Create(state.Angular.Y);
        lanes.Wz = Vector256.Create(state.Angular.Z);

        block.Time.Set((float)(seconds / Substeps));
        block.Body.Fx = Vector256.Create(applied.Force.X);
        block.Body.Fy = Vector256.Create(applied.Force.Y);
        block.Body.Fz = Vector256.Create(applied.Force.Z);
        block.Body.InvMass = Vector256.Create((float)(1.0 / body.Mass));
        block.Body.Dlx = Vector256.Create(body.LinearDrag.X);
        block.Body.Dly = Vector256.Create(body.LinearDrag.Y);
        block.Body.Dlz = Vector256.Create(body.LinearDrag.Z);
        block.Body.SetSpin(block.Time, Vector256.Create(body.Inertia.X), Vector256.Create(body.Inertia.Y), Vector256.Create(body.Inertia.Z),
            Vector256.Create(applied.Torque.X), Vector256.Create(applied.Torque.Y), Vector256.Create(applied.Torque.Z),
            Vector256.Create(body.AngularDrag.X), Vector256.Create(body.AngularDrag.Y), Vector256.Create(body.AngularDrag.Z));

        for (int substep = 0; substep < Substeps; substep++) StepLanes(ref lanes, in block.Body, in block.Time);

        (state.X, state.Y, state.Z) = (lanes.PxLo.ToScalar(), lanes.PyLo.ToScalar(), lanes.PzLo.ToScalar());
        state.Rotation = new Quaternion(lanes.Qx.ToScalar(), lanes.Qy.ToScalar(), lanes.Qz.ToScalar(), lanes.Qw.ToScalar());
        state.Linear = new Vector3(lanes.Vx.ToScalar(), lanes.Vy.ToScalar(), lanes.Vz.ToScalar());
        state.Angular = new Vector3(lanes.Wx.ToScalar(), lanes.Wy.ToScalar(), lanes.Wz.ToScalar());
    }

    /// <summary>The quadratic drag on a body moving at <paramref name="bodyVelocity"/>: −c·v·|v| on each axis. Serves force and torque alike.</summary>
    public static Vector3 Drag(Vector3 bodyVelocity, Vector3 coefficients) => -coefficients * bodyVelocity * Vector3.Abs(bodyVelocity);

    /// <summary>The speed at which <paramref name="force"/> along one axis balances drag of <paramref name="coefficient"/> on it: √(F/c); infinite for c = 0.</summary>
    public static double TerminalSpeed(double force, double coefficient) => coefficient == 0 ? double.PositiveInfinity : Math.Sqrt(force / coefficient);

    /// <summary>
    /// <see cref="Step"/> for the bodies of a piece whose bits <paramref name="mask"/> has, eight lanes at a time. It writes back position, rotation and
    /// velocities, masked to the matched lanes, and clears the wrench. It returns the bits of those bodies whose motion is no longer finite.
    /// </summary>
    internal static unsafe ulong StepPiece(ulong mask, float seconds, PositionComponent.Columns positions, RotationComponent.Columns rotations, LinearVelocityComponent.Columns linear,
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

        time.Set(seconds / Substeps);
        Vector256<float> zeroF = Vector256<float>.Zero;
        Vector256<double> oneD = Vector256.Create(1.0);
        ulong notFinite = 0;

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
            body.Dlx = drags.LinearX.Load(index);
            body.Dly = drags.LinearY.Load(index);
            body.Dlz = drags.LinearZ.Load(index);
            body.SetSpin(in time, inertias.X.Load(index), inertias.Y.Load(index), inertias.Z.Load(index), wrenches.TorqueX.Load(index), wrenches.TorqueY.Load(index), wrenches.TorqueZ.Load(index),
                drags.AngularX.Load(index), drags.AngularY.Load(index), drags.AngularZ.Load(index));

            for (int substep = 0; substep < Substeps; substep++) StepLanes(ref state, in body, in time);
            notFinite |= (ulong)NotFinite(in state) << index;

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

        return notFinite & mask;
    }

    /// <summary>The lanes, one bit each, of the bodies with a value that is infinite or not a number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint NotFinite(in StateLanes state)
    {
        // Times zero, only a value that is not finite gives anything but zero, and that stays in every sum.
        Vector256<float> zero = Vector256<float>.Zero;
        Vector256<float> turn = MulAdd(state.Qx, zero, MulAdd(state.Qy, zero, MulAdd(state.Qz, zero, state.Qw * zero)));
        Vector256<float> speed = MulAdd(state.Vx, zero, MulAdd(state.Vy, zero, state.Vz * zero)), spin = MulAdd(state.Wx, zero, MulAdd(state.Wy, zero, state.Wz * zero));
        Vector256<float> all = turn + speed + spin;
        uint finite = Vector256.Equals(all, all).ExtractMostSignificantBits();
        return (~finite & 0xFF) | PhysicsValidation.NotFinite(state.PxLo, state.PyLo, state.PzLo) | (PhysicsValidation.NotFinite(state.PxHi, state.PyHi, state.PzHi) << 4);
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

    /// <summary>
    /// The spin about one axis after half a substep of torque and drag: (ω + <paramref name="gain"/>) / (1 + <paramref name="damping"/>·|ω|), with gain ½·h·τ/I
    /// and damping ½·h·c/I.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> HalfSpin(Vector256<float> w, Vector256<float> gain, Vector256<float> damping) => (w + gain) / MulAdd(damping, Vector256.Abs(w), Vector256.Create(1f));

    /// <summary>
    /// How much a vector that stands still in the world changes in the frame of a body that turns by the quaternion (r, 1), whose length need not be one. The changed
    /// vector is as long as before for every r.
    /// </summary>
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

        /// <summary>Sets the inertia and all that depends on it from the bodies' inertia, torque and angular drag.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetSpin(in TimeLanes time, Vector256<float> inertiaX, Vector256<float> inertiaY, Vector256<float> inertiaZ, Vector256<float> torqueX, Vector256<float> torqueY,
            Vector256<float> torqueZ, Vector256<float> dragX, Vector256<float> dragY, Vector256<float> dragZ)
        {
            Vector256<float> half = Vector256.Create(0.5f);
            (Ix, Iy, Iz) = (inertiaX, inertiaY, inertiaZ);
            HalfInvIx = half / inertiaX;
            HalfInvIy = half / inertiaY;
            HalfInvIz = half / inertiaZ;
            Vector256<float> perTorqueX = time.H * HalfInvIx, perTorqueY = time.H * HalfInvIy, perTorqueZ = time.H * HalfInvIz;
            GainX = perTorqueX * torqueX;
            GainY = perTorqueY * torqueY;
            GainZ = perTorqueZ * torqueZ;
            Dax = perTorqueX * dragX;
            Day = perTorqueY * dragY;
            Daz = perTorqueZ * dragZ;
        }
    }

    /// <summary>The substep's length h, as ½·h and ½·h² too.</summary>
    private struct TimeLanes
    {
        public Vector256<float> H, HalfH, HalfHSq;

        public void Set(float h) => (H, HalfH, HalfHSq) = (Vector256.Create(h), Vector256.Create(0.5f * h), Vector256.Create(0.5f * h * h));
    }

    private struct StepBlock
    {
        public StateLanes State;
        public BodyLanes Body;
        public TimeLanes Time;
    }
}
