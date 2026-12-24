using System.Numerics;
using StarEcs.Scheduling;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Ray casts and range queries on random scenes, against brute force over every body, and from many threads at once.</summary>
public partial class PhysicsSpaceTest
{
    [TestClass]
    public class QueriesOnRandomScenes
    {
        [TestMethod]
        public void RayCastAndQueryRange_RandomScenes_MatchBruteForceOverEveryBody()
        {
            foreach (int seed in new[] { 1, 2, 3 })
            {
                using WorldLifetime<BruteWorld> world = Ecs.CreateWorld<BruteWorld>();
                var space = new PhysicsSpace();
                QueryScene scene = QueryScene.Build<BruteWorld>(space, seed, 300);

                int hits = 0;
                foreach ((Ray ray, string kind) in scene.Rays)
                {
                    string what = $"seed {seed}, {kind} ray {ray}";
                    bool found = space.RayCast(ray, out RayHit hit);
                    QueryScene.AssertMatchesBruteForce(space, ray, found, hit, what);
                    if (found) hits++;
                }

                Assert.IsGreaterThan(scene.Rays.Count / 4, hits, $"seed {seed}: most targeted rays hit something");
                var buffer = new RangeHit[512];
                foreach (RangeQuery query in scene.Ranges)
                {
                    int count = space.QueryRange(query, buffer);
                    Dictionary<Entity, float> brute = QueryScene.BruteRange(space, query);
                    Dictionary<Entity, float> found = Found(buffer, count);
                    Assert.AreSequenceEqual(brute.Keys.ToArray(), found.Keys.ToArray(), SequenceOrder.InAnyOrder, $"seed {seed}, query {query}");
                    foreach ((Entity entity, float distance) in brute) Assert.AreEqual(distance, found[entity], $"seed {seed}, query {query}");
                }
            }
        }

        [TestMethod]
        public void RayCastAndQueryRange_FromWorkerThreadsAndPlainThreads_MatchOneByOneAndAllocateNothing()
        {
            using WorldLifetime<ThreadedQueryWorld> world = Ecs.CreateWorld<ThreadedQueryWorld>();
            var space = new PhysicsSpace();
            QueryScene scene = QueryScene.Build<ThreadedQueryWorld>(space, 4, 300);
            Ray[] rays = [.. scene.Rays.Select(entry => entry.Ray)];
            RangeQuery[] ranges = [.. scene.Ranges];
            Answers expected = Answers.Of(space, rays, ranges);

            foreach (string how in new[] { "worker threads", "plain threads" })
            {
                for (int run = 0; run < 2; run++)
                {
                    var answers = new Answers(rays.Length, ranges.Length);
                    long allocating = 0;
                    using var collected = new ThreadLocal<bool>();
                    void Ask(int index)
                    {
                        // While other threads keep the collector busy, the runtime can add the unused rest of a thread's allocation buffer to the thread's
                        // allocation count, which would read as an allocation by a query. A collection on the thread first leaves it no buffer until it allocates.
                        if (!collected.Value)
                        {
                            collected.Value = true;
                            GC.Collect(0);
                        }

                        Span<RangeHit> hits = stackalloc RangeHit[Answers.MaxHits];
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        if (index < rays.Length) answers.Found[index] = space.RayCast(rays[index], out answers.Hits[index]);
                        else answers.Counts[index - rays.Length] = space.QueryRange(ranges[index - rays.Length], hits);
                        if (GC.GetAllocatedBytesForCurrentThread() != before) Interlocked.Increment(ref allocating);
                        if (index >= rays.Length) hits.CopyTo(answers.RangeHits[index - rays.Length]);
                    }

                    int total = rays.Length + ranges.Length;
                    if (how == "worker threads") Scheduler.ParallelFor(0, total, Ask);
                    else
                    {
                        Thread[] threads = [.. Enumerable.Range(0, 4).Select(part => new Thread(() => { for (int index = part; index < total; index += 4) Ask(index); }))];
                        foreach (Thread thread in threads) thread.Start();
                        foreach (Thread thread in threads) thread.Join();
                    }

                    expected.AssertSame(answers, how);
                    if (run == 1) Assert.AreEqual(0, allocating, $"{how}: casts and queries that allocated after the warm-up");
                }
            }
        }

        private readonly struct BruteWorld : IWorld;

        private readonly struct ThreadedQueryWorld : IWorld;
    }
}

/// <summary>The answers to a scene's rays and range queries, to compare one way of asking with another.</summary>
file sealed class Answers(int rays, int ranges)
{
    public const int MaxHits = 64;

    public readonly bool[] Found = new bool[rays];
    public readonly RayHit[] Hits = new RayHit[rays];
    public readonly int[] Counts = new int[ranges];
    public readonly RangeHit[][] RangeHits = [.. Enumerable.Range(0, ranges).Select(_ => new RangeHit[MaxHits])];

    public static Answers Of(PhysicsSpace space, Ray[] rays, RangeQuery[] ranges)
    {
        var answers = new Answers(rays.Length, ranges.Length);
        for (int index = 0; index < rays.Length; index++) answers.Found[index] = space.RayCast(rays[index], out answers.Hits[index]);
        for (int index = 0; index < ranges.Length; index++) answers.Counts[index] = space.QueryRange(ranges[index], answers.RangeHits[index]);
        return answers;
    }

    public void AssertSame(Answers other, string how)
    {
        Assert.AreSequenceEqual(Found, other.Found, how);
        Assert.AreSequenceEqual(Hits, other.Hits, how);
        Assert.AreSequenceEqual(Counts, other.Counts, how);
        for (int index = 0; index < Counts.Length; index++) Assert.AreSequenceEqual(RangeHits[index], other.RangeHits[index], $"{how}: range query {index}");
    }
}

/// <summary>
/// A seeded scene of immovable bodies of every shape kind, from 0.1 m to 100 km, a quarter of them a billion metres from the origin, with rays and range
/// queries aimed at them, and brute-force answers over every body with the primitive math the index uses.
/// </summary>
file sealed class QueryScene
{
    private static readonly uint[] Masks = [TestBodies.AllLayers, 1, 2, 4, 3, 6];

    public readonly List<(Ray Ray, string Kind)> Rays = [];
    public readonly List<RangeQuery> Ranges = [];
    private readonly List<(Vector3D Position, double Size)> _bodies = [];

    public static QueryScene Build<TWorld>(PhysicsSpace space, int seed, int count) where TWorld : struct, IWorld
    {
        var random = new Random(seed);
        var scene = new QueryScene();
        for (int index = 0; index < count; index++)
        {
            double size = 0.1 * Math.Pow(1e6, random.NextDouble());
            bool far = random.NextDouble() < 0.25;
            var position = new Vector3D((far ? 1e9 : 0) + Spread(random), (far ? -1e9 : 0) + Spread(random), (far ? 5e8 : 0) + Spread(random));
            Entity<TWorld> rock = TestBodies.Rock<TWorld>(RandomShape(space, random, (float)size), position, 1u << random.Next(3), TestBodies.AllLayers, (uint)random.Next(3));
            Quaternion turn = Quaternion.Normalize(new Quaternion(Signed(random), Signed(random), Signed(random), Signed(random)));
            rock.Set(new RotationComponent { X = turn.X, Y = turn.Y, Z = turn.Z, W = turn.W });
            scene._bodies.Add((position, size));
        }

        space.StepBodies<TWorld>(0.1);
        for (int index = 0; index < 600; index++) scene.AddRays(space, random, index % 6);
        for (int index = 0; index < 400; index++)
        {
            (Vector3D position, double size) = scene.Body(random);
            Vector3 offset = Direction(random) * (float)(size * 3 * random.NextDouble());
            float radius = index % 5 == 0 ? 0 : (float)(size * 3 * random.NextDouble());
            scene.Ranges.Add(new RangeQuery(position.X + offset.X, position.Y + offset.Y, position.Z + offset.Z, radius, Masks[random.Next(Masks.Length)], (uint)random.Next(3)));
        }

        return scene;
    }

    private void AddRays(PhysicsSpace space, Random random, int kind)
    {
        (Vector3D position, double size) = Body(random);
        uint mask = Masks[random.Next(Masks.Length)], group = (uint)random.Next(3);
        Vector3 outward = Direction(random);
        Vector3D outside = Offset(position, outward * (float)(size * (1.5 + 2.5 * random.NextDouble())));
        Vector3 toward = Vector3.Normalize(-outward + Direction(random) * 0.3f);
        float length = (float)(size * (1 + 9 * random.NextDouble()));
        switch (kind)
        {
            case 0:
                Rays.Add((MakeRay(outside, toward, length, 0, mask, group), "aimed"));
                break;
            case 1:
                Rays.Add((MakeRay(outside, toward, length, (float)(size * 0.2 * random.NextDouble()), mask, group), "aimed with a radius"));
                break;
            case 2:
                Rays.Add((MakeRay(outside, toward, 0, 0, mask, group), "zero-length near a body"));
                Rays.Add((MakeRay(position, toward, 0, 0, mask, group), "zero-length inside a body"));
                break;
            case 3:
                Rays.Add((MakeRay(position, Direction(random), length, 0, mask, group), "starting inside a body"));
                break;
            case 4:
                // Find a point on a surface, then start there pointing in and pointing out.
                if (space.RayCast(MakeRay(outside, toward, length * 2, 0, TestBodies.AllLayers, 0), out RayHit hit))
                {
                    var onSurface = new Vector3D(hit.PointX, hit.PointY, hit.PointZ);
                    Rays.Add((MakeRay(onSurface, toward, length, 0, mask, group), "on a surface pointing in"));
                    Rays.Add((MakeRay(onSurface, -toward, length, 0, mask, group), "on a surface pointing out"));
                }

                break;
            default:
                // Along an axis in either sign, so every zero component of the direction carries a sign, and from outside the whole index.
                Vector3 axis = random.Next(3) switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ } * (random.Next(2) == 0 ? 1 : -1);
                Rays.Add((MakeRay(Offset(position, -axis * (float)(size * 3)), axis, (float)(size * 6), 0, mask, group), "axis-parallel"));
                // From outside the whole index: from 1e10 m away straight at a body, and from 6e9 m away passing three sizes beside one.
                Vector3D beyond = Offset(position, outward * 1e10f);
                Rays.Add((MakeRay(beyond, -outward, 2e10f, 0, mask, group), "from outside the index"));
                Vector3D aside = Offset(Offset(position, outward * 3e9f), Square(outward) * (float)(size * 3));
                Rays.Add((MakeRay(aside, -outward, 6e9f, 0, mask, group), "from outside the index, passing beside"));
                Rays.Add((MakeRay(beyond, outward, 6e9f, 0, mask, group), "from outside the index, pointing away"));
                break;
        }
    }

    /// <summary>The entry of the first body the ray touches and how far along it, or -1, from the reference in doubles over every body.</summary>
    /// <summary>
    /// Checks a cast against the reference in doubles over every body. A ray that starts inside a body, or touching it and moving in, hits at zero the body it
    /// is deepest in. Otherwise the cast finds the first body it touches: within the touching band of its surface, never past a surface that the ray reaches,
    /// and never beyond the first such surface. A ray that comes within the band of a body without reaching its surface may hit it or pass it by: both are
    /// within the tolerance.
    /// </summary>
    public static void AssertMatchesBruteForce(PhysicsSpace space, Ray ray, bool found, in RayHit hit, string what)
    {
        List<Touch> touches = BruteRay(space, ray);
        if (touches.Where(touch => touch.Along == 0).OrderByDescending(touch => touch.Depth).ThenBy(touch => touch.Entry).Select(touch => (Touch?)touch).FirstOrDefault()
            is { } inside)
        {
            Assert.IsTrue(found, $"{what}: it starts in body {inside.Entry}");
            Assert.AreEqual(space.Bodies[inside.Entry].Entity, hit.Entity, $"{what}: the body it is deepest in");
            Assert.AreEqual(0f, hit.Distance, what);
            return;
        }

        double firstSurface = touches.Select(touch => touch.Surface ?? double.PositiveInfinity).DefaultIfEmpty(double.PositiveInfinity).Min();
        if (!found)
        {
            Assert.IsTrue(double.IsPositiveInfinity(firstSurface), $"{what}: it reaches a surface {firstSurface} along it");
            return;
        }

        Entity entity = hit.Entity;
        Touch touched = touches.SingleOrDefault(touch => space.Bodies[touch.Entry].Entity == entity);
        Assert.AreEqual(entity, space.Bodies[touched.Entry].Entity, $"{what}: it comes within the band of the body it hit");
        double centreAlong = AssertTouching(space, touched.Entry, ray, hit, what);
        Assert.IsLessThanOrEqualTo(firstSurface + 2 * Band(space, space.Bodies[touched.Entry], ray), centreAlong, $"{what}: no later than the first surface at {firstSurface}");
    }

    /// <summary>Every body the ray comes within the touching band of: where it does, where it reaches the surface if it does, and how deep it starts.</summary>
    private static List<Touch> BruteRay(PhysicsSpace space, Ray ray)
    {
        var origin = new Vector3D(ray.OriginX, ray.OriginY, ray.OriginZ);
        Vector3D direction = DoubleGeometry.Of(ray.Direction);
        var touches = new List<Touch>();
        for (int index = 0; index < space.BodyCount; index++)
        {
            ref readonly BodyEntry body = ref space.Bodies[index];
            if (!CollisionFilter.Sees(ray.Mask, ray.Group, body.Layers, body.Group) || !body.Entity.IsAlive) continue;
            double bound = space.Table.Shapes[body.Shape].BoundRadius, band = Band(space, body, ray);
            var position = new Vector3D(body.StartX + body.Path.X, body.StartY + body.Path.Y, body.StartZ + body.Path.Z);
            double nearest = Math.Clamp(DoubleGeometry.Along(position, origin, direction), 0, ray.Length);
            Vector3D gap = DoubleGeometry.Minus(position, DoubleGeometry.At(origin, direction, nearest));
            if (Math.Sqrt(DoubleGeometry.Dot(gap, gap)) > bound + ray.Radius + 1) continue;
            if (DoubleGeometry.Enter(space, body, origin, direction, ray.Length, ray.Radius, band) is not { } along) continue;

            double? surface = DoubleGeometry.Enter(space, body, origin, direction, ray.Length, ray.Radius, band, level: 0);
            double depth = along == 0 ? Math.Max(-DoubleGeometry.DistanceAlong(space, body, origin, direction, 0, ray.Radius), 0) : 0;
            touches.Add(new Touch(index, along, surface, depth));
        }

        return touches;
    }

    /// <summary>
    /// The ray's ball at the hit, found from the hit's point and normal, is on the ray, touches the body's surface within the band and has not passed the
    /// surface, which advancement never does; its distance is the hit's. Returns how far along the ray the ball is.
    /// </summary>
    private static double AssertTouching(PhysicsSpace space, int entry, Ray ray, in RayHit hit, string what)
    {
        ref readonly BodyEntry body = ref space.Bodies[entry];
        double band = Band(space, body, ray), allowed = 2 * band;
        var origin = new Vector3D(ray.OriginX, ray.OriginY, ray.OriginZ);
        Vector3D direction = DoubleGeometry.Of(ray.Direction);
        var centre = new Vector3D(hit.PointX + hit.NormalX * ray.Radius, hit.PointY + hit.NormalY * ray.Radius, hit.PointZ + hit.NormalZ * ray.Radius);
        double centreAlong = DoubleGeometry.Along(centre, origin, direction);
        Assert.AreEqual(0, DoubleGeometry.FromLine(centre, origin, direction), allowed, $"{what}: the ball is on the ray");
        Assert.AreEqual(0, DoubleGeometry.DistanceAlong(space, body, origin, direction, centreAlong, ray.Radius), allowed, $"{what}: the ball touches the surface");
        if (DoubleGeometry.Enter(space, body, origin, direction, ray.Length, ray.Radius, band, level: 0) is { } surface)
            Assert.IsLessThanOrEqualTo(surface + allowed, centreAlong, $"{what}: no later than the surface at {surface}");
        Assert.AreEqual(centreAlong, hit.Distance, allowed + 2 * (MathF.BitIncrement(hit.Distance) - hit.Distance), $"{what}: the distance is the ball's");
        return centreAlong;
    }

    private readonly record struct Touch(int Entry, double Along, double? Surface, double Depth);

    /// <summary>How near a surface counts as touching: the casts' tolerance for a ball of the ray's radius against the body's primitives, at their own scale.</summary>
    private static double Band(PhysicsSpace space, in BodyEntry body, Ray ray) =>
        Math.Max(0.01, 0.001 * ray.Radius) + 1e-6 * (space.Table.Shapes[body.Shape].BoundRadius + ray.Radius);

    public static Dictionary<Entity, float> BruteRange(PhysicsSpace space, RangeQuery query)
    {
        ShapeTable table = space.Table;
        var found = new Dictionary<Entity, float>();
        for (int index = 0; index < space.BodyCount; index++)
        {
            ref readonly BodyEntry body = ref space.Bodies[index];
            if (!CollisionFilter.Sees(query.Mask, query.Group, body.Layers, body.Group) || !body.Entity.IsAlive) continue;
            var offset = new Vector3((float)(body.StartX + body.Path.X - query.CentreX), (float)(body.StartY + body.Path.Y - query.CentreY), (float)(body.StartZ + body.Path.Z - query.CentreZ));
            float distance = ShapeMath.DistanceToOrigin(table, table.Shapes[body.Shape], body.EndRotation, offset);
            if (distance <= query.Radius) found.Add(body.Entity, distance);
        }

        return found;
    }

    private (Vector3D Position, double Size) Body(Random random) => _bodies[random.Next(_bodies.Count)];

    private static int RandomShape(PhysicsSpace space, Random random, float size) => random.Next(6) switch
    {
        0 => space.Shapes.Sphere(size),
        1 => space.Shapes.Register(new ShapeDefinition(new[] { Primitive.Capsule(Direction(random) * -size, Direction(random) * size, size * 0.3f) }, 0, 0)),
        2 => space.Shapes.Register(new ShapeDefinition(new[] { Primitive.Box(Vector3.Zero, Quaternion.Identity, new Vector3(size, size * 0.5f, size * 0.2f)) }, 0, 0)),
        3 => space.Shapes.Hull(TestHulls.Cloud(random, 12, new Vector3(size, size * 0.6f, size * 0.3f), onSurface: true)),
        4 => space.Shapes.Register(new ShapeDefinition(TestHulls.Tube(walls: 6, lengths: 2, inner: size * 0.5f, outer: size * 0.8f, halfLength: size * 0.6f), 0, 0)),
        _ => space.Shapes.Register(new ShapeDefinition(
            new[] { Primitive.Sphere(Vector3.Zero, size * 0.5f), Primitive.Box(Direction(random) * size, Quaternion.Identity, new Vector3(size * 0.4f)) }, 0, 0)),
    };

    private static Ray MakeRay(Vector3D origin, Vector3 direction, float length, float radius, uint mask, uint group) =>
        new(origin.X, origin.Y, origin.Z, Vector3.Normalize(direction), length, radius, mask, group);

    private static Vector3D Offset(Vector3D position, Vector3 by) => new(position.X + by.X, position.Y + by.Y, position.Z + by.Z);

    private static Vector3 Square(Vector3 direction) => Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.X) < 0.5f ? Vector3.UnitX : Vector3.UnitY));

    private static double Spread(Random random) => (random.NextDouble() - 0.5) * 2e5;

    private static float Signed(Random random) => (float)(random.NextDouble() * 2 - 1);

    private static Vector3 Direction(Random random) => Vector3.Normalize(new Vector3(Signed(random), Signed(random), Signed(random)) + new Vector3(1e-3f));
}
