using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// A ray or particle leg is as precise far along it as near its start: a 20 m body billions of metres along a ray is hit or missed by its real surface, to
/// within the 1 cm touching tolerance of a body that size.
/// </summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class LongReach
    {
        private static readonly Vector3D Origin = new(3e8, -2e8, 1e8);
        private static readonly Vector3 Direction = Vector3.Normalize(new Vector3(0.6f, 0.7f, -0.39f));

        [TestMethod]
        public void RayCast_LongRayPassingJustInsideAndOutsideASmallBodyFarAlongIt_HitsOnlyInsideAndAtItsSurface()
        {
            foreach (double length in new[] { 6e9, 1e12 })
            foreach (string kind in new[] { "sphere", "box", "hull", "capsule" })
            foreach (bool inside in new[] { true, false })
            {
                string what = $"{length} m, {kind}, {(inside ? "5 cm inside" : "5 cm outside")}";
                using WorldLifetime<LongRayPassWorld> world = Ecs.CreateWorld<LongRayPassWorld>();
                var space = new PhysicsSpace();
                Vector3D direction = DoubleGeometry.Of(Direction);
                Place<LongRayPassWorld>(space, kind, inside, Origin, direction, length * 0.9);
                space.StepBodies<LongRayPassWorld>(0.1);

                bool found = space.RayCast(new Ray(Origin.X, Origin.Y, Origin.Z, Direction, (float)length, 0, TestBodies.AllLayers, 0), out RayHit hit);

                Assert.AreEqual(inside, found, what);
                if (inside) AssertAtTheEntry(space, Origin, direction, hit.Distance, new Vector3D(hit.PointX, hit.PointY, hit.PointZ), what);
            }
        }

        [TestMethod]
        public void StepParticles_FastParticlePassingJustInsideAndOutsideASmallBodyFarAlongItsPath_HitsOnlyInsideAndAtItsSurface()
        {
            foreach (string kind in new[] { "sphere", "box", "hull", "capsule" })
            foreach (bool inside in new[] { true, false })
            {
                string what = $"{kind}, {(inside ? "5 cm inside" : "5 cm outside")}";
                using WorldLifetime<LongLegWorld> world = Ecs.CreateWorld<LongLegWorld>();
                var space = new PhysicsSpace();
                Vector3 velocity = Direction * 3e6f;
                const double seconds = 0.2;
                Vector3D path = DoubleGeometry.Of(velocity * (float)seconds);
                double length = Math.Sqrt(DoubleGeometry.Dot(path, path));
                var direction = new Vector3D(path.X / length, path.Y / length, path.Z / length);
                Place<LongLegWorld>(space, kind, inside, Origin, direction, length * 0.9);
                Entity<LongLegWorld> bullet = TestBodies.Bullet<LongLegWorld>(Origin, velocity);

                TickContacts contacts = RunPhases<LongLegWorld>(space, seconds);

                Assert.HasCount(inside ? 1 : 0, contacts.Particles, what);
                if (inside)
                {
                    Contact contact = contacts.Particles[0];
                    AssertAtTheEntry(space, Origin, direction, contact.Time * length, new Vector3D(contact.PointX, contact.PointY, contact.PointZ), what);
                }
                else
                {
                    Vector3D end = bullet.Position();
                    Assert.AreEqual(0, Math.Sqrt(DoubleGeometry.Dot(DoubleGeometry.Minus(end, DoubleGeometry.At(Origin, path, 1)), DoubleGeometry.Minus(end, DoubleGeometry.At(Origin, path, 1)))),
                        1e-3, $"{what}: it went on to the end of its path");
                }
            }
        }

        /// <summary>
        /// A 20 m body <paramref name="along"/> metres along the line, square to it, whose surface the line passes 5 cm inside or outside: a sphere of radius
        /// 10, a cube of half side 10 entered through a face, as a box or a hull, and a capsule of radius 5 lying across the line.
        /// </summary>
        private static void Place<TWorld>(PhysicsSpace space, string kind, bool inside, Vector3D origin, Vector3D direction, double along) where TWorld : struct, IWorld
        {
            var forward = new Vector3((float)direction.X, (float)direction.Y, (float)direction.Z);
            Vector3 side = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ)), up = Vector3.Cross(forward, side);
            Quaternion turn = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                forward.X, forward.Y, forward.Z, 0, side.X, side.Y, side.Z, 0, up.X, up.Y, up.Z, 0, 0, 0, 0, 1)));
            (int shape, double surface) = kind switch
            {
                "sphere" => (space.Shapes.Sphere(10), 10.0),
                "box" => (space.Shapes.Box(new Vector3(10)), 10.0),
                "hull" => (space.Shapes.Hull(TestHulls.BoxCorners(new Vector3(10))), 10.0),
                _ => (space.Shapes.Capsule(Vector3.UnitZ, 5, 5), 5.0),
            };
            double offset = surface + (inside ? -0.05 : 0.05);
            Vector3D centre = DoubleGeometry.At(origin, direction, along);
            Entity<TWorld> body = TestBodies.Rock<TWorld>(shape, new Vector3D(centre.X - side.X * offset, centre.Y - side.Y * offset, centre.Z - side.Z * offset));
            body.Set(new RotationComponent { X = turn.X, Y = turn.Y, Z = turn.Z, W = turn.W });
        }

        /// <summary>
        /// The hit is at the body's surface, on the line, where the line first touches it, as the reference in doubles finds it. The stop tolerance is 1 cm
        /// square to the surface, so along a line meeting it at a glancing angle the hit may come up to 1 cm over that angle's cosine early.
        /// </summary>
        private static void AssertAtTheEntry(PhysicsSpace space, Vector3D origin, Vector3D direction, double distance, Vector3D point, string what)
        {
            ref readonly BodyEntry body = ref space.Bodies[0];
            double entry = DoubleGeometry.Enter(space, body, origin, direction, 2e12, 0, 0.01) ?? double.NaN;
            double cosine = (DoubleGeometry.DistanceAlong(space, body, origin, direction, entry - 1e-3, 0) - DoubleGeometry.DistanceAlong(space, body, origin, direction, entry, 0)) / 1e-3;
            double along = DoubleGeometry.Along(point, origin, direction);

            Assert.AreEqual(0, DoubleGeometry.Distance(space, body, point), 0.02, $"{what}: the point is at the surface");
            Assert.AreEqual(0, DoubleGeometry.FromLine(point, origin, direction), 0.02, $"{what}: the point is on the line");
            Assert.AreEqual(entry, along, 0.02 + 0.01 / cosine, $"{what}: the point is where the line enters, cosine {cosine}");
            Assert.AreEqual(along, distance, 0.02 + 2 * (MathF.BitIncrement((float)along) - (float)along), $"{what}: the distance is the point's, to float precision");
        }

        private readonly struct LongRayPassWorld : IWorld;

        private readonly struct LongLegWorld : IWorld;
    }
}
