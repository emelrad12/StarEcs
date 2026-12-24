using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// The Newtonian step of one rigid body: the expectations of the game's <c>RigidBodyTest</c>, which this step replaces, on
/// the framework's <see cref="MotionState"/>.
/// </summary>
public class RigidMotionTest
{
    private const double Tick = 0.1;

    private static readonly BodyProperties Undragged = new(1000, new Vector3(100, 200, 300), Vector3.Zero, Vector3.Zero);

    private MotionState _state = new() { X = 10, Y = 20, Z = 30, Rotation = Quaternion.Identity };

    /// <summary>A small, slender body with much drag for its inertia, above all about Y.</summary>
    private static readonly BodyProperties Slender = new(300, new Vector3(400, 10, 400), Vector3.Zero, new Vector3(200));

    private void Run(int ticks, in BodyProperties body, Wrench applied)
    {
        for (int tick = 0; tick < ticks; tick++) RigidMotion.Step(ref _state, body, applied, Tick);
    }

    private Vector3 Momentum(in BodyProperties body) => Vector3.Transform(body.Inertia * _state.Angular, _state.Rotation);

    [TestClass]
    public class Step : RigidMotionTest
    {
        [TestMethod]
        public void Step_NoForceAndNoDrag_KeepsVelocityAndMovesInAStraightLine()
        {
            _state.Linear = new Vector3(3, -4, 5);

            Run(50, Undragged, Wrench.Zero);

            Assert.AreEqual(new Vector3(3, -4, 5), _state.Linear);
            // Each substep's v·h is computed in float before it is widened to double, so 0.025f rounding gives about 6e-7 over 200 substeps.
            Assert.AreEqual(10 + 3 * 5.0, _state.X, 1e-6);
            Assert.AreEqual(20 - 4 * 5.0, _state.Y, 1e-6);
            Assert.AreEqual(30 + 5 * 5.0, _state.Z, 1e-6);
        }

        [TestMethod]
        public void Step_ConstantForceWithoutDrag_MatchesTheAnalyticDisplacement()
        {
            // a = 2 m/s² along world +X (body −Y under a quarter turn); after 10 s the body has moved ½·a·t² = 100 m.
            _state.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            Vector3 bodyForce = Vector3.Transform(new Vector3(2000, 0, 0), Quaternion.Inverse(_state.Rotation));

            Run(100, Undragged, new Wrench(bodyForce, Vector3.Zero));

            // Float velocity rounds as it accumulates: about 1.5e-6 relative here, so the bound is 1e-4.
            Assert.AreEqual(100, _state.X - 10, 100 * 1e-4);
            Assert.AreEqual(20f, _state.Linear.X, 20 * 1e-4f);
        }

        [TestMethod]
        public void Step_ForceInTheBodyFrame_PushesAlongTheBodyAxisInTheWorld()
        {
            _state.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);

            Run(1, Undragged, new Wrench(new Vector3(0, -1000, 0), Vector3.Zero));

            // Body −Y turned a quarter turn about +Z points along world +X.
            Assert.IsGreaterThan(0f, _state.Linear.X);
            Assert.AreEqual(0f, _state.Linear.Y, 1e-6f);
        }

        [TestMethod]
        public void Step_ConstantThrustWithQuadraticDrag_SettlesAtTheTerminalSpeed()
        {
            var body = new BodyProperties(1000, new Vector3(100), new Vector3(0, 2, 0), Vector3.Zero);

            Run(3000, body, new Wrench(new Vector3(0, -800, 0), Vector3.Zero));

            double terminal = Math.Sqrt(800 / 2.0);
            Assert.AreEqual(terminal, -_state.Linear.Y, terminal * 0.005);
        }

        [TestMethod]
        public void Step_DragWithoutForce_SlowsTheBodyWithoutReversingIt()
        {
            var body = new BodyProperties(1000, new Vector3(100), new Vector3(5), Vector3.Zero);
            _state.Linear.Y = 40;

            Run(200, body, Wrench.Zero);

            Assert.IsLessThan(40f, _state.Linear.Y);
            Assert.IsGreaterThan(0f, _state.Linear.Y);
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(1)]
        [DataRow(2)]
        public void Step_TorqueAboutAPrincipalAxis_GivesTorqueOverInertia(int axis)
        {
            var torque = new Vector3(axis == 0 ? 50 : 0, axis == 1 ? 50 : 0, axis == 2 ? 50 : 0);

            Run(10, Undragged, new Wrench(Vector3.Zero, torque));

            float inertia = axis switch { 0 => 100, 1 => 200, _ => 300 };
            float expected = 50 / inertia * 1;
            Assert.AreEqual(expected, axis switch { 0 => _state.Angular.X, 1 => _state.Angular.Y, _ => _state.Angular.Z }, expected * 1e-4);
        }

        [TestMethod]
        public void Step_SpinWithoutAngularDrag_KeepsSpinning()
        {
            _state.Angular.Z = 0.3f;

            Run(1000, Undragged, Wrench.Zero);

            Assert.AreEqual(0.3f, _state.Angular.Z, 1e-5f);
        }

        [TestMethod]
        public void Step_SpinWithAngularDrag_SlowsTheSpin()
        {
            var body = new BodyProperties(1000, new Vector3(100), Vector3.Zero, new Vector3(50));
            _state.Angular.Z = 0.3f;

            Run(100, body, Wrench.Zero);

            Assert.IsLessThan(0.3f, _state.Angular.Z);
            Assert.IsGreaterThan(0f, _state.Angular.Z);
        }

        [TestMethod]
        public void Step_SpinAboutZ_TurnsTheRotationAboutWorldZ()
        {
            _state.Angular.Z = MathF.PI;

            Run(10, Undragged, Wrench.Zero);

            // A half turn about +Z in 1 s turns body −Y to world +Y.
            Vector3 forward = Vector3.Transform(-Vector3.UnitY, _state.Rotation);
            Assert.AreEqual(1f, forward.Y, 1e-4f);
        }

        [TestMethod]
        public void Step_ManyTicksOfTumbling_KeepsTheRotationUnitLength()
        {
            _state.Angular = new Vector3(0.7f, -1.3f, 0.4f);

            Run(1_000_000, Undragged, Wrench.Zero);

            Assert.AreEqual(1f, _state.Rotation.Length(), 1e-5f);
        }

        [TestMethod]
        public void Step_TumblingWithoutTorqueOrDrag_KeepsAngularMomentum()
        {
            _state.Angular = new Vector3(0.2f, 0.01f, 0.05f);
            Vector3 before = Momentum(Undragged);

            Run(1000, Undragged, Wrench.Zero);

            Assert.AreEqual(0f, (Momentum(Undragged) - before).Length(), before.Length() * 1e-3f);
        }

        [TestMethod]
        [DataRow(150f)]
        [DataRow(1e4f)]
        [DataRow(1e8f)]
        public void Step_FastTumblingWithoutDrag_KeepsAngularMomentum(float spin)
        {
            _state.Angular = new Vector3(spin, -0.6f * spin, 0.8f * spin);
            Vector3 before = Momentum(Undragged);

            Run(100, Undragged, Wrench.Zero);

            Assert.AreEqual(0f, (Momentum(Undragged) - before).Length(), before.Length() * 1e-3f);
            Assert.AreEqual(1f, _state.Rotation.Length(), 1e-5f);
        }

        [TestMethod]
        [DataRow(0, 1f)]
        [DataRow(1, 1f)]
        [DataRow(2, 1f)]
        [DataRow(0, 1e3f)]
        [DataRow(1, 1e3f)]
        [DataRow(2, -1e3f)]
        [DataRow(0, 1e8f)]
        [DataRow(1, -1e8f)]
        [DataRow(2, 1e8f)]
        public void Step_SpinAboutAPrincipalAxisWithDrag_SlowsAsTheExactSolutionDoes(int axis, float spin)
        {
            _state.Angular[axis] = spin;
            double damping = Slender.AngularDrag[axis] / (double)Slender.Inertia[axis];

            for (int tick = 1; tick <= 20; tick++)
            {
                Run(1, Slender, Wrench.Zero);

                double expected = spin / (1 + damping * Math.Abs(spin) * tick * Tick);
                Assert.AreEqual(expected, _state.Angular[axis], Math.Abs(expected) * 1e-5, $"tick {tick}");
                Assert.AreEqual(Math.Abs(_state.Angular[axis]), _state.Angular.Length(), $"tick {tick}: spin about another axis");
            }
        }

        [TestMethod]
        [DataRow(20f)]
        [DataRow(1e3f)]
        [DataRow(1e8f)]
        public void Step_FastTumblingWithDrag_LosesAngularMomentumInEveryTick(float spin)
        {
            _state.Angular = new Vector3(spin, 0.7f * spin, -1.3f * spin);
            float momentum = Momentum(Slender).Length();

            for (int tick = 1; tick <= 100; tick++)
            {
                Run(1, Slender, Wrench.Zero);

                float after = Momentum(Slender).Length();
                Assert.IsLessThan(momentum, after, $"tick {tick}");
                momentum = after;
            }

            Assert.IsLessThan(1f, _state.Angular.Length());
        }

        [TestMethod]
        public void Step_ConstantTorqueWithQuadraticDrag_SettlesAtTheTerminalSpin()
        {
            Run(300, Slender, new Wrench(Vector3.Zero, new Vector3(0, 1800, 0)));

            Assert.AreEqual(RigidMotion.TerminalSpeed(1800, 200), _state.Angular.Y, 1e-5);
        }

        [TestMethod]
        [DataRow(false, 0f, DisplayName = "No drag, no torque")]
        [DataRow(true, 0f, DisplayName = "Drag")]
        [DataRow(false, 40f, DisplayName = "Torque")]
        [DataRow(true, 40f, DisplayName = "Drag and torque")]
        public void Step_ThreeSecondsOfTumbling_FollowsEulersEquations(bool dragged, float torque)
        {
            BodyProperties body = Undragged with { AngularDrag = dragged ? new Vector3(60) : Vector3.Zero };
            var applied = new Vector3(torque, -0.5f * torque, 0.8f * torque);
            _state.Angular = new Vector3(1, 0.4f, -0.8f);
            (Vector3 spin, Quaternion rotation) = Reference(_state.Angular, body, applied, 3);

            Run(30, body, new Wrench(Vector3.Zero, applied));

            Assert.AreEqual(0f, (_state.Angular - spin).Length(), 2e-3f, $"{_state.Angular} is not {spin}");
            Assert.AreEqual(1f, MathF.Abs(Quaternion.Dot(_state.Rotation, rotation)), 1e-6f, $"{_state.Rotation} is not {rotation}");
        }

        /// <summary>Euler's equations and the rotation, integrated together in doubles with steps so short that their error is far below that of a float.</summary>
        private static (Vector3 Spin, Quaternion Rotation) Reference(Vector3 spin, in BodyProperties body, Vector3 torque, double seconds)
        {
            const double h = 1e-3;
            double[] inertia = [body.Inertia.X, body.Inertia.Y, body.Inertia.Z], drag = [body.AngularDrag.X, body.AngularDrag.Y, body.AngularDrag.Z], applied = [torque.X, torque.Y, torque.Z];
            // The spin about X, Y and Z, then the rotation's X, Y, Z and W.
            double[] state = [spin.X, spin.Y, spin.Z, 0, 0, 0, 1];
            double[] Rate(double[] at)
            {
                (double wx, double wy, double wz, double x, double y, double z, double w) = (at[0], at[1], at[2], at[3], at[4], at[5], at[6]);
                double[] gyroscopic = [(inertia[2] - inertia[1]) * wy * wz, (inertia[0] - inertia[2]) * wz * wx, (inertia[1] - inertia[0]) * wx * wy];
                double Spin(int axis) => (applied[axis] - drag[axis] * at[axis] * Math.Abs(at[axis]) - gyroscopic[axis]) / inertia[axis];
                return [Spin(0), Spin(1), Spin(2), (w * wx + y * wz - z * wy) / 2, (w * wy + z * wx - x * wz) / 2, (w * wz + x * wy - y * wx) / 2, -(x * wx + y * wy + z * wz) / 2];
            }

            double[] Moved(double[] rate, double by) => [.. state.Zip(rate, (value, change) => value + change * by)];
            for (int step = 0; step < Math.Round(seconds / h); step++)
            {
                double[] k1 = Rate(state), k2 = Rate(Moved(k1, h / 2)), k3 = Rate(Moved(k2, h / 2)), k4 = Rate(Moved(k3, h));
                for (int index = 0; index < state.Length; index++) state[index] += h / 6 * (k1[index] + 2 * k2[index] + 2 * k3[index] + k4[index]);
            }

            return (new Vector3((float)state[0], (float)state[1], (float)state[2]),
                Quaternion.Normalize(new Quaternion((float)state[3], (float)state[4], (float)state[5], (float)state[6])));
        }

        [TestMethod]
        public void Step_FarFromTheOrigin_MovesByTheWidenedFloatDisplacement()
        {
            _state = new MotionState { X = 1e9, Y = -1e9, Z = 3e12, Rotation = Quaternion.Identity, Linear = new Vector3(7, -3, 1) };

            Run(1, Undragged, Wrench.Zero);

            double expected = 1e9;
            for (int substep = 0; substep < RigidMotion.Substeps; substep++) expected += 7f * (float)(Tick / RigidMotion.Substeps) + 0f;
            Assert.AreEqual(expected, _state.X);
        }
    }

    [TestClass]
    public class Drag
    {
        [TestMethod]
        public void Drag_Velocity_IsMinusCoefficientTimesVelocityTimesItsMagnitudePerAxis() =>
            Assert.AreEqual(new Vector3(-2 * 3 * 3, 4 * 2 * 2, 0), RigidMotion.Drag(new Vector3(3, -2, 5), new Vector3(2, 4, 0)));

        [TestMethod]
        public void TerminalSpeed_ForceAndCoefficient_IsTheSquareRootOfTheirRatio() => Assert.AreEqual(20, RigidMotion.TerminalSpeed(800, 2), 1e-12);

        [TestMethod]
        public void TerminalSpeed_ZeroCoefficient_IsInfinite() => Assert.AreEqual(double.PositiveInfinity, RigidMotion.TerminalSpeed(800, 0));
    }

    [TestClass]
    public class StepInvalid
    {
        private static readonly BodyProperties ValidBody = new(1000, new Vector3(100, 200, 300), Vector3.Zero, Vector3.Zero);
        private static readonly MotionState ValidState = new() { X = 10, Y = 20, Z = 30, Rotation = Quaternion.Identity };

        [TestMethod]
        [DataRow(0.0)]
        [DataRow(-0.1)]
        [DataRow(double.NaN)]
        [DataRow(double.PositiveInfinity)]
        [DataRow(double.NegativeInfinity)]
        public void Step_NonPositiveOrNonFiniteSeconds_ThrowsArgumentOutOfRange(double seconds)
        {
            MotionState state = ValidState;

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RigidMotion.Step(ref state, ValidBody, Wrench.Zero, seconds));
        }

        [TestMethod]
        [DataRow(0.0)]
        [DataRow(-1.0)]
        [DataRow(double.NaN)]
        [DataRow(double.PositiveInfinity)]
        [DataRow(double.NegativeInfinity)]
        [DataRow(1e46)]
        [DataRow(1e-40)]
        public void Step_InvalidMass_ThrowsArgumentException(double mass)
        {
            MotionState state = ValidState;
            BodyProperties body = ValidBody with { Mass = mass };

            Assert.ThrowsExactly<ArgumentException>(() => RigidMotion.Step(ref state, body, Wrench.Zero, Tick));
        }

        [TestMethod]
        [DataRow(0f, 1f, 1f)]
        [DataRow(1f, -1f, 1f)]
        [DataRow(1f, 1f, float.NaN)]
        [DataRow(float.PositiveInfinity, 1f, 1f)]
        [DataRow(1e-40f, 1f, 1f)]
        public void Step_InvalidInertia_ThrowsArgumentException(float ix, float iy, float iz)
        {
            MotionState state = ValidState;
            BodyProperties body = ValidBody with { Inertia = new Vector3(ix, iy, iz) };

            Assert.ThrowsExactly<ArgumentException>(() => RigidMotion.Step(ref state, body, Wrench.Zero, Tick));
        }

        [TestMethod]
        [DataRow(-0.1f, 0f, 0f, 0f, 0f, 0f)]
        [DataRow(0f, 0f, 0f, -0.1f, 0f, 0f)]
        [DataRow(float.NaN, 0f, 0f, 0f, 0f, 0f)]
        [DataRow(0f, 0f, 0f, float.PositiveInfinity, 0f, 0f)]
        public void Step_InvalidDrag_ThrowsArgumentException(float lx, float ly, float lz, float ax, float ay, float az)
        {
            MotionState state = ValidState;
            BodyProperties body = ValidBody with { LinearDrag = new Vector3(lx, ly, lz), AngularDrag = new Vector3(ax, ay, az) };

            Assert.ThrowsExactly<ArgumentException>(() => RigidMotion.Step(ref state, body, Wrench.Zero, Tick));
        }

        [TestMethod]
        [DataRow(0f, 0f, 0f, 0f)]
        [DataRow(0f, 0f, 0f, 2f)]
        [DataRow(float.NaN, 0f, 0f, 1f)]
        public void Step_InvalidRotation_ThrowsArgumentException(float x, float y, float z, float w)
        {
            MotionState state = ValidState with { Rotation = new Quaternion(x, y, z, w) };

            Assert.ThrowsExactly<ArgumentException>(() => RigidMotion.Step(ref state, ValidBody, Wrench.Zero, Tick));
        }

        [TestMethod]
        public void Step_NonFiniteStateOrWrench_ThrowsArgumentException()
        {
            MotionState[] badStates =
            [
                ValidState with { X = double.NaN },
                ValidState with { Y = double.PositiveInfinity },
                ValidState with { Linear = new Vector3(float.NaN, 0, 0) },
                ValidState with { Angular = new Vector3(0, float.NegativeInfinity, 0) },
            ];
            foreach (MotionState bad in badStates)
            {
                MotionState state = bad;
                Assert.ThrowsExactly<ArgumentException>(() => RigidMotion.Step(ref state, ValidBody, Wrench.Zero, Tick));
            }

            Wrench[] badWrenches =
            [
                new(new Vector3(float.NaN, 0, 0), Vector3.Zero),
                new(Vector3.Zero, new Vector3(0, float.PositiveInfinity, 0)),
            ];
            foreach (Wrench bad in badWrenches)
            {
                MotionState state = ValidState;
                Assert.ThrowsExactly<ArgumentException>(() => RigidMotion.Step(ref state, ValidBody, bad, Tick));
            }
        }
    }
}
