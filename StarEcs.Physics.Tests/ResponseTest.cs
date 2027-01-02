using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static StarEcs.Physics.Tests.TestPrimitives;

namespace StarEcs.Physics.Tests;

/// <summary>The one-pass impulse response between two bodies.</summary>
public class ResponseTest
{
    private static ImpulseBody Body(Vector3 linear, float mass, float inertia = 0, Quaternion? rotation = null, Vector3 angular = default) => new()
    {
        Linear = linear,
        Angular = angular,
        Rotation = rotation ?? Quaternion.Identity,
        InverseMass = mass > 0 ? 1 / mass : 0,
        InverseInertia = inertia > 0 ? new Vector3(1 / inertia) : Vector3.Zero,
    };

    private static ImpulseBody Immovable() => Body(Vector3.Zero, 0);

    [TestClass]
    public class Resolve
    {
        [TestMethod]
        public void Resolve_HeadOnEqualMassesElastic_SwapsVelocities()
        {
            ImpulseBody a = Body(new Vector3(1, 0, 0), 1), b = Body(new Vector3(-1, 0, 0), 1);

            Response.Resolve(ref a, ref b, Vector3.Zero, Vector3.Zero, Vector3.UnitX, 1, 0, out float closing, out float impulse, out Vector3 onB);

            AreNear(new Vector3(-1, 0, 0), a.Linear, 1e-6f, "a");
            AreNear(new Vector3(1, 0, 0), b.Linear, 1e-6f, "b");
            Assert.AreEqual(2f, closing, 1e-6f);
            Assert.AreEqual(2f, impulse, 1e-6f);
            AreNear(new Vector3(2, 0, 0), onB, 1e-6f, "impulse on b");
        }

        [TestMethod]
        [DataRow(0f)]
        [DataRow(0.5f)]
        [DataRow(1f)]
        public void Resolve_HeadOnUnequalMasses_ConservesMomentumAndSeparatesAtRestitutionTimesClosing(float restitution)
        {
            ImpulseBody a = Body(new Vector3(3, 0, 0), 2), b = Body(new Vector3(-1, 0, 0), 5);

            Response.Resolve(ref a, ref b, Vector3.Zero, Vector3.Zero, Vector3.UnitX, restitution, 0, out float closing, out _, out _);

            Assert.AreEqual(2 * 3 + 5 * -1f, 2 * a.Linear.X + 5 * b.Linear.X, 1e-5f, "momentum");
            Assert.AreEqual(4f, closing, 1e-6f);
            Assert.AreEqual(restitution * closing, b.Linear.X - a.Linear.X, 1e-5f, "separation speed");
        }

        [TestMethod]
        public void Resolve_Separating_AppliesNothing()
        {
            ImpulseBody a = Body(new Vector3(-1, 0, 0), 1), b = Body(new Vector3(1, 0, 0), 1);

            Response.Resolve(ref a, ref b, Vector3.Zero, Vector3.Zero, Vector3.UnitX, 1, 1, out float closing, out float impulse, out Vector3 onB);

            Assert.AreEqual(-2f, closing);
            Assert.AreEqual(0f, impulse);
            Assert.AreEqual(Vector3.Zero, onB);
            Assert.AreEqual(new Vector3(-1, 0, 0), a.Linear);
            Assert.AreEqual(new Vector3(1, 0, 0), b.Linear);
        }

        [TestMethod]
        public void Resolve_AgainstImmovable_BouncesAsOffAnInfiniteMass()
        {
            ImpulseBody a = Body(new Vector3(0, -4, 0), 3), wall = Immovable();

            Response.Resolve(ref a, ref wall, Vector3.Zero, Vector3.Zero, -Vector3.UnitY, 0.5f, 0, out _, out float impulse, out _);

            AreNear(new Vector3(0, 2, 0), a.Linear, 1e-5f, "a");
            Assert.AreEqual(Vector3.Zero, wall.Linear);
            Assert.AreEqual(Vector3.Zero, wall.Angular);
            Assert.AreEqual(3 * 6f, impulse, 1e-4f);
        }

        [TestMethod]
        public void Resolve_GlancingWithFriction_SpinsTheBody()
        {
            // A ball of radius 1 lands sliding on a wall below it: friction at the contact point under its centre turns it toward rolling.
            ImpulseBody ball = Body(new Vector3(1, -1, 0), 1, 0.4f), wall = Immovable();

            Response.Resolve(ref ball, ref wall, new Vector3(0, -1, 0), Vector3.Zero, -Vector3.UnitY, 0, 0.5f, out _, out _, out _);

            Assert.IsLessThan(0f, ball.Angular.Z, "spin about −Z");
            Assert.IsLessThan(1f, ball.Linear.X, "sliding slowed");
        }

        [TestMethod]
        public void Resolve_GlancingWithoutFriction_LeavesSpinAndSlidingAlone()
        {
            ImpulseBody ball = Body(new Vector3(1, -1, 0), 1, 0.4f), wall = Immovable();

            Response.Resolve(ref ball, ref wall, new Vector3(0, -1, 0), Vector3.Zero, -Vector3.UnitY, 0, 0, out _, out _, out _);

            Assert.AreEqual(Vector3.Zero, ball.Angular);
            Assert.AreEqual(1f, ball.Linear.X, 1e-6f);
        }

        [TestMethod]
        public void Resolve_SlidingFastWithLittleFriction_LimitsFrictionToItsShareOfTheNormalImpulse()
        {
            ImpulseBody point = Body(new Vector3(10, -1, 0), 2), wall = Immovable();

            Response.Resolve(ref point, ref wall, Vector3.Zero, Vector3.Zero, -Vector3.UnitY, 0, 0.1f, out _, out float impulse, out _);

            Assert.AreEqual(2f, impulse, 1e-5f);
            Assert.AreEqual(10 - 0.1f * impulse / 2, point.Linear.X, 1e-5f);
        }

        [TestMethod]
        public void Resolve_SlidingSlowlyWithMuchFriction_StopsTheSliding()
        {
            ImpulseBody point = Body(new Vector3(0.1f, -1, 0.2f), 2), wall = Immovable();

            Response.Resolve(ref point, ref wall, Vector3.Zero, Vector3.Zero, -Vector3.UnitY, 0, 10, out _, out _, out _);

            AreNear(Vector3.Zero, point.Linear, 1e-5f, "velocity");
        }

        [TestMethod]
        public void Resolve_TurnedBody_UsesItsInertiaAboutItsOwnAxes()
        {
            // Angular velocity and inertia are in the body frame. Turned 90° about Z, a body whose inverse inertia is (1, 2, 4) about its own axes has (2, 1, 4)
            // about the world axes, so it must spin in the world exactly as an unturned body with (2, 1, 4) does.
            Quaternion turned = About(Vector3.UnitZ, 90);
            var rotated = new ImpulseBody { Linear = new Vector3(0, 0, -1), Rotation = turned, InverseMass = 1, InverseInertia = new Vector3(1, 2, 4) };
            var plain = new ImpulseBody { Linear = new Vector3(0, 0, -1), Rotation = Quaternion.Identity, InverseMass = 1, InverseInertia = new Vector3(2, 1, 4) };
            ImpulseBody wall = Immovable(), otherWall = Immovable();
            var lever = new Vector3(1, 0.5f, -1);

            Response.Resolve(ref plain, ref wall, lever, Vector3.Zero, -Vector3.UnitZ, 0.5f, 0, out _, out _, out _);
            Response.Resolve(ref rotated, ref otherWall, lever, Vector3.Zero, -Vector3.UnitZ, 0.5f, 0, out _, out _, out _);

            Assert.AreNotEqual(Vector3.Zero, plain.Angular);
            AreNear(plain.Angular, Vector3.Transform(rotated.Angular, turned), 1e-5f, "world spin");
            AreNear(plain.Linear, rotated.Linear, 1e-5f, "velocity");
        }

        [TestMethod]
        [DataRow(1f, 0.4f, 1f)]
        [DataRow(2e6f, 3e8f, 40f)]
        [DataRow(1.8e7f, 1.5e10f, 70f)]
        [DataRow(6e8f, 2e13f, 350f)]
        public void Resolve_BodiesOfAnyMassTurnedAnyWay_PushesAsHardAsTheirMassAndInertiaAsk(float mass, float inertia, float size)
        {
            // A unit push turns a heavy body by less than rounding leaves of a unit vector, so nothing may turn that small a vector on the way.
            var random = new Random(1);
            Vector3 Any(float most) => (new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 2 - Vector3.One) * most;
            for (int hit = 0; hit < 1000; hit++)
            {
                Vector3 normal = Vector3.Normalize(Any(1)), leverA = Any(size), leverB = Any(size);
                ImpulseBody a = Body(normal * 10, mass, inertia, Quaternion.Normalize(new Quaternion(Any(1), 0.5f))), b = Body(Vector3.Zero, mass, inertia, Quaternion.Normalize(new Quaternion(Any(1), 0.5f)));

                Response.Resolve(ref a, ref b, leverA, leverB, normal, 0.1f, 0, out _, out float impulse, out _);

                float resistance = 2 / mass + (Vector3.Cross(leverA, normal).LengthSquared() + Vector3.Cross(leverB, normal).LengthSquared()) / inertia;
                Assert.AreEqual(1f, impulse * resistance / 11, 1e-3f, $"hit {hit}: the impulse as a share of what parts them at a tenth of 10 m/s");
            }
        }

        [TestMethod]
        public void Resolve_OffCentreHit_ConservesLinearAndAngularMomentum()
        {
            // Turned bodies that are not equally hard to turn about every axis, so that a spin in the wrong frame shows.
            ImpulseBody a = Body(new Vector3(2, 0, 0), 3, rotation: About(Vector3.UnitX, 50)), b = Body(new Vector3(-1, 0.5f, 0), 2, rotation: About(Vector3.UnitY, 30));
            (a.InverseInertia, b.InverseInertia) = (new Vector3(0.7f, 1, 0.5f), new Vector3(1.25f, 0.5f, 2));
            Vector3 leverA = new(1, 0.5f, 0), leverB = new(-1, -0.2f, 0.3f), normal = Vector3.Normalize(new Vector3(1, 0.1f, 0));
            Vector3 linearBefore = 3 * a.Linear + 2 * b.Linear;

            // About the contact point, from which each centre of mass lies against its lever.
            Vector3 AngularMomentum(ImpulseBody body, float mass, Vector3 lever) =>
                Vector3.Cross(-lever, mass * body.Linear) + Vector3.Transform(body.Angular / body.InverseInertia, body.Rotation);

            Vector3 angularBefore = AngularMomentum(a, 3, leverA) + AngularMomentum(b, 2, leverB);

            Response.Resolve(ref a, ref b, leverA, leverB, normal, 0.3f, 0.4f, out _, out _, out Vector3 onB);

            AreNear(linearBefore, 3 * a.Linear + 2 * b.Linear, 1e-4f, "linear momentum");
            AreNear(angularBefore, AngularMomentum(a, 3, leverA) + AngularMomentum(b, 2, leverB), 1e-4f, "angular momentum");
            // What b gained, a lost.
            AreNear(new Vector3(-1, 0.5f, 0) + onB / 2, b.Linear, 1e-5f, "b's velocity from the reported impulse");
        }
    }

    [TestClass]
    public class Combine
    {
        [TestMethod]
        public void CombineRestitution_TwoValues_TakesTheLarger() => Assert.AreEqual(0.8f, Response.CombineRestitution(0.2f, 0.8f));

        [TestMethod]
        public void CombineFriction_TwoValues_TakesTheirGeometricMean() => Assert.AreEqual(0.4f, Response.CombineFriction(0.2f, 0.8f), 1e-6f);

        [TestMethod]
        public void CombineFriction_LargeFiniteValues_DoesNotOverflow() => Assert.AreEqual(1e20f, Response.CombineFriction(1e20f, 1e20f), 1e14f);
    }
}
