using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// The Newtonian step of one rigid body (physics spec C5, criterion 5): the expectations of the game's <c>RigidBodyTest</c>, which this step replaces, on
/// the framework's <see cref="MotionState"/>.
/// </summary>
[TestClass]
public class RigidMotionTest
{
    private const double Tick = 0.1;

    private static readonly BodyProperties Undragged = new(1000, new Vector3(100, 200, 300), Vector3.Zero, Vector3.Zero);

    private MotionState _state = new() { X = 10, Y = 20, Z = 30, Rotation = Quaternion.Identity };

    private void Run(int ticks, in BodyProperties body, Wrench applied)
    {
        for (int tick = 0; tick < ticks; tick++) RigidMotion.Step(ref _state, body, applied, Tick);
    }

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
            Vector3 Momentum() => Vector3.Transform(Undragged.Inertia * _state.Angular, _state.Rotation);
            Vector3 before = Momentum();

            Run(1000, Undragged, Wrench.Zero);

            Assert.AreEqual(0f, (Momentum() - before).Length(), before.Length() * 1e-3f);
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
