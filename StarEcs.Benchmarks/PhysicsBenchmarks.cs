using System.Globalization;
using System.Numerics;
using BenchmarkDotNet.Attributes;
using StarEcs.Physics;
using StarEcs.Scheduling;

namespace StarEcs.Benchmarks;

/// <summary>
/// Six physics scenes: an invocation is one tick of the three step calls, or one batch of public queries issued from a parallel loop. Each case builds only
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
    private RayHit[] _hits = [];
    private RangeQuery[] _ranges = [];
    private int[] _found = [];
    private Action<int> _castRay = null!, _queryRange = null!;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    internal bool UseAccelerator { get; init; }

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

    [GlobalSetup(Targets = [nameof(RayCasts), nameof(RayBatch)])]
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
        _hits = new RayHit[_rays.Length];
    }

    /// <summary>A million public ray casts of 500 m against 10,000 rigid bodies 20 m apart, from a parallel loop.</summary>
    [Benchmark]
    public void RayCasts() => Scheduler.ParallelFor(0, _rays.Length, _castRay);

    /// <summary>The rays of <see cref="RayCasts"/> in one call.</summary>
    [Benchmark]
    public void RayBatch() => _space.RayCast(_rays, _hits);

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
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly, typeof(PhysicsSpace).Assembly], UseAccelerator = UseAccelerator }, SchedulerMode.Features());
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

    private static void Ship(int shape, Vector3 at, Vector3 velocity)
    {
        SpawnReservation<PhysicsBenchmarkWorld, PhysicsBenchmarkShip> ship = Ecs.Spawn<PhysicsBenchmarkWorld, PhysicsBenchmarkShip>();
        ship.Set(new PositionComponent { X = at.X, Y = at.Y, Z = at.Z });
        ship.Set(new RotationComponent { W = 1 });
        ship.Set(new LinearVelocityComponent { X = velocity.X, Y = velocity.Y, Z = velocity.Z });
        ship.Set(new MassComponent { Kilograms = 1000 });
        ship.Set(new InertiaComponent { X = 1000, Y = 1000, Z = 1000 });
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
