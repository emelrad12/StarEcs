using System.Globalization;
using System.Numerics;
using BenchmarkDotNet.Attributes;
using StarEcs.Physics;
using StarEcs.Scheduling;

namespace StarEcs.Benchmarks;

/// <summary>
/// Seven physics scenes: an invocation is one tick of the three step calls, or one batch of public queries issued from a parallel loop. Each case builds only
/// its own scene. The environment variable <c>STARECS_PHYSICS_BENCHMARK_SCALE</c> scales every count, 1 when unset; a smoke run that only proves the scenes
/// run sets it to a few hundredths.
/// </summary>
[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
public class PhysicsBenchmarks
{
    private const double Seconds = 0.05;
    private const uint BodyLayer = 1, ParticleLayer = 2, InterceptorLayer = 4;

    private static readonly double Scale = double.TryParse(Environment.GetEnvironmentVariable("STARECS_PHYSICS_BENCHMARK_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture,
        out double scale) ? scale : 1;

    private WorldLifetime<PhysicsBenchmarkWorld> _world = null!;
    private PhysicsSpace _space = null!;
    private Random _random = null!;
    private Ray[] _rays = [];
    private RangeQuery[] _ranges = [];
    private int[] _found = [];
    private Action<int> _castRay = null!, _queryRange = null!;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    [GlobalSetup(Target = nameof(MotionOnly))]
    public void SetupMotionOnly()
    {
        Start();
        Grid(Count(100_000), spacing: 10);
        WarmUp();
    }

    /// <summary>100,000 rigid bodies far enough apart that they never touch: the motion step and an index with nothing to find.</summary>
    [Benchmark]
    public void MotionOnly() => Tick();

    [GlobalSetup(Target = nameof(ParticlesFewHits))]
    public void SetupParticlesFewHits()
    {
        Start();
        float extent = Grid(Count(10_000), spacing: 50);
        Particles(Count(1_000_000), extent, interceptors: 0);
        WarmUp();
    }

    /// <summary>A million particles among 10,000 rigid bodies 50 m apart, so few of them hit anything.</summary>
    [Benchmark]
    public void ParticlesFewHits() => Tick();

    [GlobalSetup(Target = nameof(ParticlesAndInterceptors))]
    public void SetupParticlesAndInterceptors()
    {
        Start();
        float extent = Grid(Count(10_000), spacing: 50);
        Particles(Count(1_000_000), extent, interceptors: Count(10_000));
        WarmUp();
    }

    /// <summary>As <see cref="ParticlesFewHits"/>, with 10,000 interceptors aimed at the particles, so the interceptor phase indexes every one of them.</summary>
    [Benchmark]
    public void ParticlesAndInterceptors() => Tick();

    [GlobalSetup(Target = nameof(DenseClusters))]
    public void SetupDenseClusters()
    {
        Start();
        int shape = _space.Shapes.Register(new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 1) }, 0.5f, 0.3f));
        int perCluster = 1000, clusters = Math.Max(1, Count(100_000) / perCluster);
        for (int cluster = 0; cluster < clusters; cluster++)
        {
            var centre = new Vector3(cluster % 10 * 200, cluster / 10 % 10 * 200, cluster / 100 * 200);
            for (int index = 0; index < perCluster; index++)
            {
                Vector3 offset = Inside() * 25;
                Ship(shape, centre + offset, -Vector3.Normalize(offset + new Vector3(1e-3f)) * 10 + Inside() * 2);
            }
        }

        WarmUp();
    }

    /// <summary>100,000 rigid bodies in clusters of a thousand falling in on themselves: many contacts a tick, chained and at once.</summary>
    [Benchmark]
    public void DenseClusters() => Tick();

    [GlobalSetup(Target = nameof(CraftInHangar))]
    public void SetupCraftInHangar()
    {
        Start();
        Ship(_space.Shapes.Register(new ShapeDefinition(Hangar(), 1, 0)), Vector3.Zero, Vector3.Zero, mass: 1e12, inertia: 1e16f);
        int craft = _space.Shapes.Register(new ShapeDefinition(Craft(), 1, 0));
        const int across = 5, up = 5;
        int count = Count(300), along = (count + across * up - 1) / (across * up);
        for (int index = 0; index < count; index++)
        {
            var at = new Vector3((index % across - (across - 1) / 2f) * 18, (index / across % up - (up - 1) / 2f) * 10, (index / (across * up) - (along - 1) / 2f) * 16);
            Ship(craft, at, Inside() * 20, mass: 1e4, inertia: 2e5f);
        }

        // By now the craft have left the grid they start in.
        for (int tick = 0; tick < 100; tick++) Tick();
    }

    /// <summary>
    /// 300 craft of 50 convex hulls each flying about in a closed hangar of 100 hulls, with 24 corners a hull as the pieces of a ship model have. They bounce off
    /// its walls and each other without losing speed, so every tick finds each craft among the hangar's pieces and close to a few others.
    /// </summary>
    [Benchmark]
    public void CraftInHangar() => Tick();

    [GlobalSetup(Target = nameof(RayCasts))]
    public void SetupRayCasts()
    {
        Start();
        float extent = Grid(Count(10_000), spacing: 20);
        _space.StepBodies<PhysicsBenchmarkWorld>(Seconds);
        _rays = new Ray[Count(1_000_000)];
        for (int index = 0; index < _rays.Length; index++)
        {
            Vector3 from = Uniform(extent);
            _rays[index] = new Ray(from.X, from.Y, from.Z, Vector3.Normalize(Inside() + new Vector3(1e-3f)), 500, 0, BodyLayer, 0);
        }

        _found = new int[_rays.Length];
        _castRay = index => _found[index] = _space.RayCast(_rays[index], out _) ? 1 : 0;
    }

    /// <summary>A million public ray casts of 500 m against 10,000 rigid bodies 20 m apart, from a parallel loop.</summary>
    [Benchmark]
    public void RayCasts() => Scheduler.ParallelFor(0, _rays.Length, _castRay);

    [GlobalSetup(Target = nameof(RangeQueriesAbout1))]
    public void SetupRangeQueriesAbout1() => SetupRanges(1);

    [GlobalSetup(Target = nameof(RangeQueriesAbout10))]
    public void SetupRangeQueriesAbout10() => SetupRanges(10);

    [GlobalSetup(Target = nameof(RangeQueriesAbout100))]
    public void SetupRangeQueriesAbout100() => SetupRanges(100);

    /// <summary>100,000 range queries against 10,000 rigid bodies 20 m apart, from a parallel loop, each finding about one body.</summary>
    [Benchmark]
    public void RangeQueriesAbout1() => Scheduler.ParallelFor(0, _ranges.Length, _queryRange);

    /// <summary>As <see cref="RangeQueriesAbout1"/>, each finding about ten.</summary>
    [Benchmark]
    public void RangeQueriesAbout10() => Scheduler.ParallelFor(0, _ranges.Length, _queryRange);

    /// <summary>As <see cref="RangeQueriesAbout1"/>, each finding about a hundred.</summary>
    [Benchmark]
    public void RangeQueriesAbout100() => Scheduler.ParallelFor(0, _ranges.Length, _queryRange);

    [GlobalCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        Ecs.Dispose();
    }

    /// <summary>The bodies 20 m apart, and queries spread through them whose sphere holds about <paramref name="bodies"/> bodies at that spacing.</summary>
    private void SetupRanges(int bodies)
    {
        Start();
        const float spacing = 20;
        float extent = Grid(Count(10_000), spacing);
        _space.StepBodies<PhysicsBenchmarkWorld>(Seconds);
        float radius = spacing * MathF.Cbrt(3f * bodies / (4 * MathF.PI));
        _ranges = new RangeQuery[Count(100_000)];
        for (int index = 0; index < _ranges.Length; index++)
        {
            Vector3 centre = Uniform(extent - radius);
            _ranges[index] = new RangeQuery(centre.X, centre.Y, centre.Z, radius, BodyLayer, 0);
        }

        _found = new int[_ranges.Length];
        _queryRange = index =>
        {
            Span<RangeHit> hits = stackalloc RangeHit[256];
            _found[index] = _space.QueryRange(_ranges[index], hits);
        };
    }

    private void Start()
    {
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly, typeof(PhysicsSpace).Assembly] }, SchedulerMode.Features());
        SchedulerMode.Validate(Scheduler.Engine);
        _world = Ecs.CreateWorld<PhysicsBenchmarkWorld>();
        _space = new PhysicsSpace();
        _random = new Random(1);
    }

    /// <summary>Runs a few ticks, so every array the space keeps has grown to what the scene needs before anything is measured.</summary>
    private void WarmUp()
    {
        for (int tick = 0; tick < 3; tick++) Tick();
    }

    private void Tick()
    {
        _space.StepBodies<PhysicsBenchmarkWorld>(Seconds);
        _space.StepInterceptors<PhysicsBenchmarkWorld>();
        _space.StepParticles<PhysicsBenchmarkWorld>();
    }

    /// <summary>A cube of rigid bodies <paramref name="spacing"/> metres apart, centred on the origin, moving slowly; returns the cube's half side.</summary>
    private float Grid(int count, float spacing)
    {
        int side = (int)MathF.Ceiling(MathF.Cbrt(count));
        int shape = _space.Shapes.Register(new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 2) }, 0.5f, 0.3f));
        float half = side * spacing / 2;
        for (int index = 0; index < count; index++)
        {
            var at = new Vector3(index % side, index / side % side, index / (side * side)) * spacing - new Vector3(half);
            Ship(shape, at, Inside());
        }

        return half;
    }

    /// <summary>
    /// Particles spread through the cube of half side <paramref name="extent"/> at 1 km/s in all directions, able to hit the bodies, and interceptors among
    /// them aimed at the particles' layer.
    /// </summary>
    private void Particles(int count, float extent, int interceptors)
    {
        for (int index = 0; index < count; index++)
            Bullet(Uniform(extent), Vector3.Normalize(Inside() + new Vector3(1e-3f)) * 1000, ParticleLayer, BodyLayer, interceptor: false);
        for (int index = 0; index < interceptors; index++)
            Bullet(Uniform(extent), Vector3.Normalize(Inside() + new Vector3(1e-3f)) * 2000, InterceptorLayer, ParticleLayer, interceptor: true);
    }

    /// <summary>A room 100 m wide, 60 m high and 200 m long inside, its walls 100 slabs 2 m thick.</summary>
    private static Primitive[] Hangar()
    {
        var half = new Vector3(50, 30, 100);
        var slabs = new List<Primitive>();
        for (int side = -1; side <= 1; side += 2)
        {
            for (int along = 0; along < 8; along++)
            {
                float z = (along - 3.5f) * 25;
                for (int across = 0; across < 4; across++)
                    slabs.Add(Slab(new Vector3((across - 1.5f) * 25, side * (half.Y + 1), z), Vector3.UnitY * side, new Vector3(12.5f, 1, 12.5f)));
                for (int up = -1; up <= 1; up += 2)
                    slabs.Add(Slab(new Vector3(side * (half.X + 1), up * 15, z), Vector3.UnitX * side, new Vector3(15, 1, 12.5f)));
            }

            for (int across = -1; across <= 1; across += 2)
                slabs.Add(Slab(new Vector3(across * 25, 0, side * (half.Z + 1)), Vector3.UnitZ * side, new Vector3(25, 1, 30)));
        }

        return [.. slabs];
    }

    /// <summary>A slab facing <paramref name="outward"/>, with cut corners and a bevel around its outer face.</summary>
    private static Primitive Slab(Vector3 centre, Vector3 outward, Vector3 half)
    {
        Quaternion turn = outward.Y != 0 ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, outward.Y > 0 ? 0 : MathF.PI)
            : outward.X != 0 ? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -outward.X * MathF.PI / 2) : Quaternion.CreateFromAxisAngle(Vector3.UnitX, outward.Z * MathF.PI / 2);
        var points = new List<Vector3>();
        foreach ((float y, float size) in new[] { (-1f, 1f), (0f, 1f), (1f, 0.95f) })
        {
            foreach ((float x, float z) in new[] { (1f, 0.98f), (0.98f, 1f), (-0.98f, 1f), (-1f, 0.98f), (-1f, -0.98f), (-0.98f, -1f), (0.98f, -1f), (1f, -0.98f) })
                points.Add(centre + Vector3.Transform(new Vector3(x * size, y, z * size) * half, turn));
        }

        return Primitive.Hull(points.ToArray());
    }

    /// <summary>A craft 16 m long and 12 m wide of 50 pieces: a body of 14, two wings of 10, four engines of 3 and four fins.</summary>
    private static Primitive[] Craft()
    {
        var pieces = new List<Primitive>();
        for (int ring = 0; ring < 14; ring++)
        {
            float z = (ring - 6.5f) * 16 / 14, size = 0.5f + 0.5f * MathF.Sin(MathF.PI * (ring + 1) / 15);
            pieces.Add(Barrel(new Vector3(0, 0, z), new Vector3(1.6f * size, 1.4f * size, 8f / 14)));
        }

        foreach (int side in new[] { -1, 1 })
        {
            for (int rib = 0; rib < 10; rib++)
                pieces.Add(Barrel(new Vector3(side * (1.4f + rib * 0.46f), 0, 1 + rib * 0.2f), new Vector3(0.24f, 0.2f, 2.5f - rib * 0.18f)));
            foreach (float up in new[] { -0.8f, 0.8f })
            {
                for (int part = 0; part < 3; part++) pieces.Add(Barrel(new Vector3(side * 2.2f, up, 3 + part * 1.4f), new Vector3(0.6f, 0.6f, 0.7f) * (1 - part * 0.1f)));
                pieces.Add(Barrel(new Vector3(side * 1.2f, up * 2.4f, 6), new Vector3(0.12f, 0.9f, 1)));
            }
        }

        return [.. pieces];
    }

    /// <summary>A prism of twelve sides that lies along the z axis and fills a box of the half extents given.</summary>
    private static Primitive Barrel(Vector3 centre, Vector3 half)
    {
        var points = new Vector3[24];
        for (int index = 0; index < points.Length; index++)
        {
            (float sin, float cos) = (MathF.Sin(index / 2 * MathF.PI / 6), MathF.Cos(index / 2 * MathF.PI / 6));
            points[index] = centre + new Vector3(cos, sin, index % 2 * 2 - 1) * half;
        }

        return Primitive.Hull(points);
    }

    private static void Ship(int shape, Vector3 at, Vector3 velocity, double mass = 1000, float inertia = 1000)
    {
        SpawnReservation<PhysicsBenchmarkWorld, PhysicsBenchmarkShip> ship = Ecs.Spawn<PhysicsBenchmarkWorld, PhysicsBenchmarkShip>();
        ship.Set(new PositionComponent { X = at.X, Y = at.Y, Z = at.Z });
        ship.Set(new RotationComponent { W = 1 });
        ship.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
        ship.Set(new MassComponent { Kilograms = mass });
        ship.Set(new InertiaComponent { X = inertia, Y = inertia, Z = inertia });
        ship.Set(new ShapeComponent { Id = shape });
        ship.Set(new CollisionFilterComponent { Layers = BodyLayer, Mask = BodyLayer | ParticleLayer });
        ship.Commit();
    }

    private static void Bullet(Vector3 at, Vector3 velocity, uint layers, uint mask, bool interceptor)
    {
        SpawnReservation<PhysicsBenchmarkWorld, PhysicsBenchmarkBullet> bullet = Ecs.Spawn<PhysicsBenchmarkWorld, PhysicsBenchmarkBullet>();
        bullet.Set(new PositionComponent { X = at.X, Y = at.Y, Z = at.Z });
        bullet.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
        bullet.Set(new MassComponent { Kilograms = 0.1 });
        bullet.Set(new ParticleComponent { Radius = 0.05f, Restitution = 0.2f });
        bullet.Set(new CollisionFilterComponent { Layers = layers, Mask = mask });
        if (interceptor) bullet.SetTag<Interceptor>();
        bullet.Commit();
    }

    private static int Count(int full) => Math.Max(1, (int)(full * Scale));

    private Vector3 Uniform(float extent) =>
        new Vector3((float)_random.NextDouble() * 2 - 1, (float)_random.NextDouble() * 2 - 1, (float)_random.NextDouble() * 2 - 1) * extent;

    private Vector3 Inside()
    {
        while (true)
        {
            var point = new Vector3((float)_random.NextDouble() * 2 - 1, (float)_random.NextDouble() * 2 - 1, (float)_random.NextDouble() * 2 - 1);
            if (point.LengthSquared() <= 1) return point;
        }
    }
}

internal readonly struct PhysicsBenchmarkWorld : IWorld;

/// <summary>A rigid body for the physics benchmarks.</summary>
[WithGroup(typeof(RigidBody), typeof(Collider))]
public partial struct PhysicsBenchmarkShip : IArchetype;

/// <summary>A particle for the physics benchmarks; an interceptor with the <see cref="Interceptor"/> tag.</summary>
[WithGroup(typeof(Particle), typeof(ParticleCollider))]
public partial struct PhysicsBenchmarkBullet : IArchetype;
