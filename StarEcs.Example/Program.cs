using StarEcs;
using StarEcs.Physics.Legacy;

namespace StarEcs.Example;

internal static class Program
{
    private static void Main()
    {
        Ecs.Initialize();
        try
        {
            using var world = Ecs.CreateWorld<SimulationWorld>();
            var rules = new UpdatesRules(typeof(SimulationStage));
            using var updates = UpdateRuntime.Create(rules);

            for (var frame = 1; frame <= 4; frame++)
            {
                var context = new UpdateContext();
                context.Set(new FrameInput(frame, 1));
                updates.RunTickAsync(rules, context).GetAwaiter().GetResult();
            }
        }
        finally { Ecs.Dispose(); }
    }
}

public readonly struct SimulationWorld;

[Archetype]
public partial struct MovingEntity;

[ComponentOf<MovingEntity>]
public struct Position
{
    public int Value;
}

[ComponentOf<MovingEntity>]
public struct Velocity
{
    public int Value;
}

[IsStage]
public sealed class SimulationStage;

[IsStageThatUpdatesBefore<SimulationStage>]
public sealed class CreateStage;

[IsStageThatUpdatesIn<SimulationStage>]
public sealed class MeasureStage;

[IsStageThatUpdatesAfter<SimulationStage>]
public sealed class FinishStage;

public readonly record struct FrameInput(int Number, int Step);
public readonly record struct FrameSummary(int Count, int PositionSum);

[IsManager]
public sealed class LifecycleManager : IDisposable
{
    private readonly MutationBuffer<SimulationWorld> _buffer;
    private readonly List<Entity<SimulationWorld, MovingEntity>> _entities = new();

    public LifecycleManager(ManagerBag _) => _buffer = Ecs.CreateBuffer<SimulationWorld>();

    public int CreatedCount { get; private set; }

    [UpdatesIn<CreateStage>]
    private void Create(UpdateContext _)
    {
        _buffer.Spawn<MovingEntity>(out var pending);
        _buffer.Replay();
        var entity = pending.Resolve();
        entity.Get<Position>().Value = 0;
        entity.Get<Velocity>().Value = 1;
        _entities.Add(entity);
        CreatedCount++;
    }

    public int RetireFinished()
    {
        var retired = 0;
        for (var index = _entities.Count - 1; index >= 0; index--)
        {
            Entity<SimulationWorld, MovingEntity> entity = _entities[index];
            if (entity.Get<Position>().Value < 3) continue;
            _buffer.Destroy(entity);
            _entities.RemoveAt(index);
            retired++;
        }

        _buffer.Replay();
        return retired;
    }

    public void Dispose() => _buffer.Dispose();
}

[IsManager]
public sealed partial class MotionManager
{
    public MotionManager(ManagerBag _) { }

    [UpdatesIn<SimulationStage>]
    private void Advance(UpdateContext context) => AdvanceQuery<SimulationWorld>(context.Get<FrameInput>().Step).Complete();

    [Query<MovingEntity>]
    private void Advance<TWorld>(ref Position position, in Velocity velocity, int step) => position.Value += velocity.Value * step;
}

[IsManager]
public sealed partial class SummaryManager
{
    public SummaryManager(ManagerBag _) { }

    [UpdatesIn<MeasureStage>]
    private void Measure(UpdateContext context)
    {
        var totals = new int[2];
        MeasureQuery<SimulationWorld>(totals).Complete();
        context.Set(new FrameSummary(totals[0], totals[1]));
    }

    [Query<MovingEntity>]
    private void Measure<TWorld>(in Position position, int[] totals)
    {
        Interlocked.Increment(ref totals[0]);
        Interlocked.Add(ref totals[1], position.Value);
    }
}

[IsManager]
[RequiresManager<LifecycleManager>]
public sealed class ReportManager
{
    private readonly LifecycleManager _lifecycle;

    public ReportManager(ManagerBag managers) => _lifecycle = managers.Get<LifecycleManager>();

    [UpdatesIn<FinishStage>]
    private void Report(UpdateContext context)
    {
        FrameInput input = context.Get<FrameInput>();
        FrameSummary summary = context.Get<FrameSummary>();
        ContactSummary contacts = context.Get<ContactSummary>();
        int retired = _lifecycle.RetireFinished();
        Console.WriteLine($"Frame {input.Number}: created {_lifecycle.CreatedCount}, measured {summary.Count}, position {summary.PositionSum}, retired {retired}");
        Console.WriteLine($"  physics: contacts begun {contacts.Begun}, body x {contacts.BodyX:0.00}, beam distance {contacts.BeamDistance:0.00}");
    }
}

[Archetype]
public partial struct RigidEntity;

[Archetype]
public partial struct FixedEntity;

[Archetype]
public partial struct ProbeEntity;

[ComponentOf<RigidEntity>]
[ComponentOf<FixedEntity>]
[ComponentOf<ProbeEntity>]
public struct Pose : IPhysicsComponent<Pose, Transform2D>
{
    public Transform2D Value;

    public static ref Transform2D Data(ref Pose component) => ref component.Value;
}

[ComponentOf<RigidEntity>]
[ComponentOf<ProbeEntity>]
public struct Motion : IPhysicsComponent<Motion, Velocity2D>
{
    public Velocity2D Value;

    public static ref Velocity2D Data(ref Motion component) => ref component.Value;
}

[ComponentOf<RigidEntity>]
public struct Mass : IPhysicsComponent<Mass, Body2D>
{
    public Body2D Value;

    public static ref Body2D Data(ref Mass component) => ref component.Value;
}

[ComponentOf<RigidEntity>]
[ComponentOf<FixedEntity>]
public struct Collider : IPhysicsComponent<Collider, Collider2D>
{
    public Collider2D Value;

    public static ref Collider2D Data(ref Collider component) => ref component.Value;
}

[ComponentOf<ProbeEntity>]
public struct Probe : IPhysicsComponent<Probe, Caster2D>
{
    public Caster2D Value;

    public static ref Caster2D Data(ref Probe component) => ref component.Value;
}

public readonly record struct ContactSummary(int Begun, float BodyX, float BeamDistance);

/// <summary>A body drifts into a fixed barrier while a probe beam measures the barrier from the far side.</summary>
[IsManager]
public sealed class PhysicsManager : IDisposable
{
    private const float TimeStep = 1 / 60f;

    private readonly PhysicsWorld<SimulationWorld> _physics = PhysicsWorld.Create<SimulationWorld>(new PhysicsSettings());
    private readonly Entity<SimulationWorld, RigidEntity> _body;

    public PhysicsManager(ManagerBag _)
    {
        _physics.AddDynamicBodies<RigidEntity, Pose, Motion, Mass, Collider>();
        _physics.AddStaticBodies<FixedEntity, Pose, Collider>();
        _physics.AddCasters<ProbeEntity, Pose, Motion, Probe>();

        _body = Ecs.Spawn<SimulationWorld, RigidEntity>();
        _body.Get<Pose>().Value.Position = new(-1, 0);
        _body.Get<Motion>().Value.Linear = new(30, 0);
        _body.Get<Mass>().Value = new() { Mass = 1, Inertia = 0.1f };
        _body.Get<Collider>().Value.Shape = Shape2D.Circle(0.5f);

        Entity<SimulationWorld, FixedEntity> barrier = Ecs.Spawn<SimulationWorld, FixedEntity>();
        barrier.Get<Pose>().Value.Position = new(0.5f, 0);
        barrier.Get<Collider>().Value.Shape = Shape2D.Polygon([new(0, -2), new(0.5f, -2), new(0.5f, 2), new(0, 2)]);

        Entity<SimulationWorld, ProbeEntity> probe = Ecs.Spawn<SimulationWorld, ProbeEntity>();
        probe.Get<Pose>().Value = new() { Position = new(5, 0), Rotation = MathF.PI };
        probe.Get<Probe>().Value = new() { Mode = CasterMode.Beam, Length = 10 };
    }

    [UpdatesIn<SimulationStage>]
    private void Step(UpdateContext context)
    {
        _physics.Step(TimeStep);
        ContactCounter contacts = new();
        _physics.DispatchContactBegins<RigidEntity, FixedEntity, ContactCounter>(contacts).Complete();
        BeamReader beam = new();
        _physics.DispatchCastHits<ProbeEntity, FixedEntity, BeamReader>(beam).Complete();
        context.Set(new ContactSummary(contacts.Count, _body.Get<Pose>().Value.Position.X, beam.Distance));
    }

    public void Dispose() => _physics.Dispose();
}

public sealed class ContactCounter : IContactBeginHandler<SimulationWorld, RigidEntity, FixedEntity>
{
    private int _count;

    public int Count => _count;

    public void OnContactBegin(Entity<SimulationWorld, RigidEntity> a, Entity<SimulationWorld, FixedEntity> b, in ContactBeginEvent contact) =>
        Interlocked.Increment(ref _count);
}

public sealed class BeamReader : ICastHitHandler<SimulationWorld, ProbeEntity, FixedEntity>
{
    public float Distance { get; private set; }

    public void OnCastHit(Entity<SimulationWorld, ProbeEntity> caster, Entity<SimulationWorld, FixedEntity> target, in CastHitEvent hit) => Distance = hit.Distance;
}
