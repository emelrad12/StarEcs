using System.Numerics;

namespace StarEcs.Physics.Tests.Solver;

[TestClass]
public sealed class MotionIntegratorTest
{
    private const float Tolerance = 1e-4f;

    private static SolverBody Dynamic(float inverseMass = 1, float inverseInertia = 1) => new() { InverseMass = inverseMass, InverseInertia = inverseInertia };

    [TestClass]
    public sealed class IntegrateVelocity
    {
        [TestMethod]
        public void IntegrateVelocity_WorldDrag_FollowsPerSubstepFormula()
        {
            SolverBody body = Dynamic();
            body.LinearVelocity = new(10, 0);
            body.AngularVelocity = 2;
            body.LinearDrag = 0.5f;
            body.AngularDrag = 0.25f;

            for (var substep = 0; substep < 4; substep++)
            {
                MotionIntegrator.IntegrateVelocity(ref body, 0.25f, 1000);
            }

            Assert.AreEqual(10 / MathF.Pow(1.125f, 4), body.LinearVelocity.X, Tolerance);
            Assert.AreEqual(2 / MathF.Pow(1.0625f, 4), body.AngularVelocity, Tolerance);
        }

        [TestMethod]
        public void IntegrateVelocity_ForceAndTorque_ChangeVelocityByImpulseOverMass()
        {
            SolverBody body = Dynamic(inverseMass: 0.5f, inverseInertia: 0.25f);
            body.Force = new(4, 0);
            body.Torque = 8;

            MotionIntegrator.IntegrateVelocity(ref body, 0.25f, 1000);
            MotionIntegrator.IntegrateVelocity(ref body, 0.25f, 1000);

            Assert.AreEqual(1f, body.LinearVelocity.X, Tolerance);
            Assert.AreEqual(1f, body.AngularVelocity, Tolerance);
        }

        [TestMethod]
        public void IntegrateVelocity_ZeroInertia_IgnoresTorque()
        {
            SolverBody body = Dynamic(inverseInertia: 0);
            body.Torque = 100;

            MotionIntegrator.IntegrateVelocity(ref body, 0.25f, 1000);

            Assert.AreEqual(0f, body.AngularVelocity);
        }

        [TestMethod]
        public void IntegrateVelocity_AboveMaxLinearSpeed_IsClamped()
        {
            SolverBody body = Dynamic();
            body.LinearVelocity = new(300, 400);

            MotionIntegrator.IntegrateVelocity(ref body, 0.25f, 400);

            Assert.AreEqual(400f, body.LinearVelocity.Length(), Tolerance);
            Assert.AreEqual(0.6f, body.LinearVelocity.X / 400, Tolerance);
        }

        [TestMethod]
        public void IntegrateVelocity_StaticBody_IsUnchanged()
        {
            SolverBody body = new() { IsStatic = true, Force = new(5, 5), LinearDrag = 1 };

            MotionIntegrator.IntegrateVelocity(ref body, 0.25f, 400);

            Assert.AreEqual(Vector2.Zero, body.LinearVelocity);
        }
    }

    [TestClass]
    public sealed class ResolveDrag
    {
        [TestMethod]
        [DataRow(false, 7f, 7f, 0.1f, 0.2f)]
        [DataRow(true, 0f, 0f, 0f, 0f)]
        [DataRow(true, 2f, 3f, 2f, 3f)]
        public void ResolveDrag_Override_ReplacesWorldDefaultOnlyWhenEnabled(bool enabled, float linear, float angular, float expectedLinear, float expectedAngular)
        {
            var (resolvedLinear, resolvedAngular) = MotionIntegrator.ResolveDrag(new DragOverride { Enabled = enabled, Linear = linear, Angular = angular }, 0.1f, 0.2f);

            Assert.AreEqual(expectedLinear, resolvedLinear);
            Assert.AreEqual(expectedAngular, resolvedAngular);
        }
    }

    [TestClass]
    public sealed class IntegratePosition
    {
        [TestMethod]
        public void IntegratePosition_AngularVelocity_RotatesAboutCenterOfMass()
        {
            SolverBody body = Dynamic();
            body.LocalCenter = new(1, 0);
            body.AngularVelocity = MathF.PI / 2;

            MotionIntegrator.IntegratePosition(ref body, 1);

            Assert.AreEqual(Vector2.Zero, body.StartCenter + body.DeltaPosition);
            Vector2 origin = body.CurrentOrigin;
            Assert.AreEqual(0f, origin.X, Tolerance);
            Assert.AreEqual(-1f, origin.Y, Tolerance);
        }

        [TestMethod]
        public void IntegratePosition_LinearVelocity_AccumulatesDeltaPosition()
        {
            SolverBody body = Dynamic();
            body.StartCenter = new(10, 0);
            body.LinearVelocity = new(2, -4);

            MotionIntegrator.IntegratePosition(ref body, 0.25f);
            MotionIntegrator.IntegratePosition(ref body, 0.25f);

            Assert.AreEqual(new Vector2(1, -2), body.DeltaPosition);
            Assert.AreEqual(new Vector2(11, -2), body.CurrentOrigin);
        }
    }
}
