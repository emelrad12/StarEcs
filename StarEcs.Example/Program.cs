using StarEcs;

namespace StarEcs.Example;

internal static class Program
{
    private static void Main()
    {
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(Program).Assembly] });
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

public readonly struct SimulationWorld : IWorld;

[Component]
public struct Position
{
    public int Value;
}

[Component]
public struct Velocity
{
    public int Value;
}

/// <summary>A marker: anchored entities have a velocity but do not move.</summary>
[Component]
public struct Anchored;

/// <summary>A compile-time bundle that both archetypes use; it expands into its components and does not exist at runtime.</summary>
[ComponentGroup, WithComponent(typeof(Position), typeof(Velocity))]
public struct Motion;

/// <summary>A marker for entities that exist only as long as the moving entity they follow.</summary>
[Component]
public struct Trail;

/// <summary>
/// Destroys its entity's trail along with it, in the same destroy or replay. Components are shared by every world but entity handles are not, so the
/// trail's handle sits in a world-generic <see cref="TrailHandle{TWorld}"/>.
/// </summary>
[Component]
public struct TrailLink : IComponentDestructor
{
    public TrailHandle? Handle;

    public readonly void OnDestroy<TWorld>(AnyEntity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld
    {
        if (Handle is TrailHandle<TWorld> handle) context.Destroy(handle.Trail);
    }
}

public abstract class TrailHandle;

public sealed class TrailHandle<TWorld>(AnyEntity<TWorld> trail) : TrailHandle where TWorld : struct, IWorld
{
    public AnyEntity<TWorld> Trail { get; } = trail;
}

[WithGroup(typeof(Motion)), WithComponent(typeof(TrailLink))]
public struct MovingEntity : IArchetype;

[WithGroup(typeof(Motion)), WithComponent(typeof(Anchored))]
public struct BeaconEntity : IArchetype;

[WithComponent(typeof(Trail))]
public struct TrailEntity : IArchetype;

[IsStage]
public sealed class SimulationStage;

[IsStageThatUpdatesBefore(typeof(SimulationStage))]
public sealed class CreateStage;

[IsStageThatUpdatesIn(typeof(SimulationStage))]
public sealed class MeasureStage;

[IsStageThatUpdatesAfter(typeof(SimulationStage))]
public sealed class FinishStage;

public readonly record struct FrameInput(int Number, int Step);
public readonly record struct FrameSummary(int Count, int AnchoredCount, int PositionSum);

[IsManager]
public sealed class LifecycleManager : IDisposable
{
    private readonly MutationBuffer<SimulationWorld> _buffer;
    private readonly List<Entity<SimulationWorld, MovingEntity>> _entities = new();
    private readonly List<Entity<SimulationWorld, TrailEntity>> _trails = new();

    public LifecycleManager(ManagerBag _)
    {
        _buffer = Ecs.CreateBuffer<SimulationWorld>();
        Ecs.Spawn<SimulationWorld, BeaconEntity>().Get<Velocity>().Value = 1;
    }

    public int CreatedCount { get; private set; }

    public int TrailCount => _trails.Count;

    [UpdatesIn(typeof(CreateStage))]
    private void Create(UpdateContext _)
    {
        _buffer.Spawn<MovingEntity>(out var pending);
        _buffer.Spawn<TrailEntity>(out var pendingTrail);
        _buffer.Replay();
        var entity = pending.Resolve();
        var trail = pendingTrail.Resolve();
        entity.Get<Position>().Value = 0;
        entity.Get<Velocity>().Value = 1;
        entity.Get<TrailLink>().Handle = new TrailHandle<SimulationWorld>(trail);
        _entities.Add(entity);
        _trails.Add(trail);
        CreatedCount++;
    }

    /// <summary>Retires finished entities. Their trails go in the same replay, through <see cref="TrailLink"/>'s destructor.</summary>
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
        _trails.RemoveAll(trail => !trail.IsAlive);
        return retired;
    }

    public void Dispose() => _buffer.Dispose();
}

[IsManager]
public sealed partial class MotionManager
{
    public MotionManager(ManagerBag _) { }

    [UpdatesIn(typeof(SimulationStage))]
    private void Advance(UpdateContext context) => AdvanceQuery<SimulationWorld>(context.Get<FrameInput>().Step).Complete();

    /// <summary>Runs over every archetype with a position and a velocity, except anchored ones.</summary>
    [Query, Without(typeof(Anchored))]
    private void Advance<TWorld>(ref Position position, in Velocity velocity, int step) where TWorld : struct, IWorld => position.Value += velocity.Value * step;
}

[IsManager]
public sealed partial class SummaryManager
{
    public SummaryManager(ManagerBag _) { }

    [UpdatesIn(typeof(MeasureStage))]
    private void Measure(UpdateContext context)
    {
        var totals = new int[3];
        MeasureQuery<SimulationWorld>(totals).Complete();
        context.Set(new FrameSummary(totals[0], totals[1], totals[2]));
    }

    /// <summary>Measures every entity with a position, whatever its archetype, and asks the entity itself whether it is anchored.</summary>
    [Query]
    private void Measure<TWorld>(AnyEntity<TWorld> entity, in Position position, int[] totals) where TWorld : struct, IWorld
    {
        Interlocked.Increment(ref totals[0]);
        if (entity.Has<Anchored>()) Interlocked.Increment(ref totals[1]);
        Interlocked.Add(ref totals[2], position.Value);
    }
}

[IsManager]
[RequiresManager(typeof(LifecycleManager))]
public sealed class ReportManager
{
    private readonly LifecycleManager _lifecycle;

    public ReportManager(ManagerBag managers) => _lifecycle = managers.Get<LifecycleManager>();

    [UpdatesIn(typeof(FinishStage))]
    private void Report(UpdateContext context)
    {
        FrameInput input = context.Get<FrameInput>();
        FrameSummary summary = context.Get<FrameSummary>();
        int retired = _lifecycle.RetireFinished();
        Console.WriteLine(
            $"Frame {input.Number}: created {_lifecycle.CreatedCount}, measured {summary.Count} ({summary.AnchoredCount} anchored), position {summary.PositionSum}, retired {retired}, trails {_lifecycle.TrailCount}");
    }
}
