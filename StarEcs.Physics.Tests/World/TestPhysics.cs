using System.Collections.Concurrent;
using System.Numerics;

namespace StarEcs.Physics.Tests.World;

/// <summary>An ECS world plus a physics world with every test archetype registered; disposes both in the required order.</summary>
internal sealed class TestPhysics<TWorld> : IDisposable
{
    internal const float TimeStep = 1 / 60f;

    internal static readonly PhysicsSettings NoDrag = new() { DefaultLinearDrag = 0, DefaultAngularDrag = 0 };

    private readonly WorldLifetime<TWorld> _ecs;
    private bool _physicsDisposed;

    internal TestPhysics(PhysicsSettings? settings = null, bool register = true)
    {
        _ecs = Ecs.CreateWorld<TWorld>();
        Physics = PhysicsWorld.Create<TWorld>(settings ?? NoDrag);
        if (register)
        {
            Physics.AddDynamicBodies<TestShip, TestPose, TestMotion, TestMass, TestShape>();
            Physics.AddDynamicBodies<TestRock, TestPose, TestMotion, TestMass, TestShape>();
            Physics.AddStaticBodies<TestWall, TestPose, TestShape>();
            Physics.AddMoving<TestDebris, TestPose, TestMotion>();
            Physics.AddCasters<TestShot, TestPose, TestMotion, TestCast>();
        }
    }

    internal PhysicsWorld<TWorld> Physics { get; }

    internal void Run(int steps)
    {
        for (var step = 0; step < steps; step++)
        {
            Physics.Step(TimeStep);
        }
    }

    internal Entity<TWorld, TestShip> Ship(Vector2 position, Vector2 velocity = default, Shape2D? shape = null, float mass = 1, float inertia = 1, float restitution = 0)
    {
        Entity<TWorld, TestShip> ship = Ecs.Spawn<TWorld, TestShip>();
        ship.Get<TestPose>().Value.Position = position;
        ship.Get<TestMotion>().Value.Linear = velocity;
        ship.Get<TestMass>().Value = new() { Mass = mass, Inertia = inertia };
        ship.Get<TestShape>().Value = new() { Shape = shape ?? Shape2D.Circle(0.5f), Restitution = restitution };
        return ship;
    }

    internal Entity<TWorld, TestRock> Rock(Vector2 position, Vector2 velocity = default, Shape2D? shape = null, float mass = 1, float inertia = 1, float restitution = 0)
    {
        Entity<TWorld, TestRock> rock = Ecs.Spawn<TWorld, TestRock>();
        rock.Get<TestPose>().Value.Position = position;
        rock.Get<TestMotion>().Value.Linear = velocity;
        rock.Get<TestMass>().Value = new() { Mass = mass, Inertia = inertia };
        rock.Get<TestShape>().Value = new() { Shape = shape ?? Shape2D.Circle(0.5f), Restitution = restitution };
        return rock;
    }

    internal Entity<TWorld, TestWall> Wall(Vector2 position, Shape2D shape, float rotation = 0)
    {
        Entity<TWorld, TestWall> wall = Ecs.Spawn<TWorld, TestWall>();
        wall.Get<TestPose>().Value = new() { Position = position, Rotation = rotation };
        wall.Get<TestShape>().Value = new() { Shape = shape };
        return wall;
    }

    internal Entity<TWorld, TestDebris> Debris(Vector2 position, Vector2 velocity = default, float angularVelocity = 0)
    {
        Entity<TWorld, TestDebris> debris = Ecs.Spawn<TWorld, TestDebris>();
        debris.Get<TestPose>().Value.Position = position;
        debris.Get<TestMotion>().Value = new() { Linear = velocity, Angular = angularVelocity };
        return debris;
    }

    internal Entity<TWorld, TestShot> Shot(Vector2 position, Vector2 velocity, CasterMode mode = CasterMode.Projectile, float length = 0, float rotation = 0)
    {
        Entity<TWorld, TestShot> shot = Ecs.Spawn<TWorld, TestShot>();
        shot.Get<TestPose>().Value = new() { Position = position, Rotation = rotation };
        shot.Get<TestMotion>().Value = new() { Linear = velocity, Drag = new() { Enabled = true } };
        shot.Get<TestCast>().Value = new() { Mode = mode, Length = length };
        return shot;
    }

    internal void DisposePhysics()
    {
        _physicsDisposed = true;
        Physics.Dispose();
    }

    public void Dispose()
    {
        try
        {
            if (!_physicsDisposed)
            {
                Physics.Dispose();
            }
        }
        finally
        {
            _ecs.Dispose();
        }
    }
}

/// <summary>Collects every event kind it is dispatched; safe for the parallel dispatch jobs.</summary>
internal sealed class EventRecorder<TWorld, TA, TB> : IContactBeginHandler<TWorld, TA, TB>, IContactEndHandler<TWorld, TA, TB>, IContactHitHandler<TWorld, TA, TB>,
    ISensorBeginHandler<TWorld, TA, TB>, ISensorEndHandler<TWorld, TA, TB>, ICastHitHandler<TWorld, TA, TB>
    where TA : struct, IArchetypeSchema<TA>
    where TB : struct, IArchetypeSchema<TB>
{
    internal ConcurrentQueue<(Entity<TWorld, TA> A, Entity<TWorld, TB> B, ContactBeginEvent Event)> Begins { get; } = [];

    internal ConcurrentQueue<(Entity<TWorld, TA> A, Entity<TWorld, TB> B)> Ends { get; } = [];

    internal ConcurrentQueue<(Entity<TWorld, TA> A, Entity<TWorld, TB> B, ContactHitEvent Event)> Hits { get; } = [];

    internal ConcurrentQueue<(Entity<TWorld, TA> Sensor, Entity<TWorld, TB> Visitor)> SensorBegins { get; } = [];

    internal ConcurrentQueue<(Entity<TWorld, TA> Sensor, Entity<TWorld, TB> Visitor)> SensorEnds { get; } = [];

    internal ConcurrentQueue<(Entity<TWorld, TA> Caster, Entity<TWorld, TB> Target, CastHitEvent Event)> CastHits { get; } = [];

    public void OnContactBegin(Entity<TWorld, TA> a, Entity<TWorld, TB> b, in ContactBeginEvent contact) => Begins.Enqueue((a, b, contact));

    public void OnContactEnd(Entity<TWorld, TA> a, Entity<TWorld, TB> b, in ContactEndEvent contact) => Ends.Enqueue((a, b));

    public void OnContactHit(Entity<TWorld, TA> a, Entity<TWorld, TB> b, in ContactHitEvent hit) => Hits.Enqueue((a, b, hit));

    public void OnSensorBegin(Entity<TWorld, TA> sensor, Entity<TWorld, TB> visitor, in SensorBeginEvent overlap) => SensorBegins.Enqueue((sensor, visitor));

    public void OnSensorEnd(Entity<TWorld, TA> sensor, Entity<TWorld, TB> visitor, in SensorEndEvent overlap) => SensorEnds.Enqueue((sensor, visitor));

    public void OnCastHit(Entity<TWorld, TA> caster, Entity<TWorld, TB> target, in CastHitEvent hit) => CastHits.Enqueue((caster, target, hit));

    /// <summary>Dispatches every contact and sensor event kind for this archetype pair and waits for the handlers.</summary>
    internal EventRecorder<TWorld, TA, TB> Collect(PhysicsWorld<TWorld> physics)
    {
        physics.DispatchContactBegins<TA, TB, EventRecorder<TWorld, TA, TB>>(this).Complete();
        physics.DispatchContactEnds<TA, TB, EventRecorder<TWorld, TA, TB>>(this).Complete();
        physics.DispatchContactHits<TA, TB, EventRecorder<TWorld, TA, TB>>(this).Complete();
        physics.DispatchSensorBegins<TA, TB, EventRecorder<TWorld, TA, TB>>(this).Complete();
        physics.DispatchSensorEnds<TA, TB, EventRecorder<TWorld, TA, TB>>(this).Complete();
        return this;
    }

    internal void Clear()
    {
        Begins.Clear();
        Ends.Clear();
        Hits.Clear();
        SensorBegins.Clear();
        SensorEnds.Clear();
        CastHits.Clear();
    }
}
