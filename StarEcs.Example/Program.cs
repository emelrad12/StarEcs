using StarEcs;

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
        int retired = _lifecycle.RetireFinished();
        Console.WriteLine($"Frame {input.Number}: created {_lifecycle.CreatedCount}, measured {summary.Count}, position {summary.PositionSum}, retired {retired}");
    }
}
