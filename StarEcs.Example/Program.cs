using System.Collections.Concurrent;
using StarEcs;
using StarEcs.Scheduling;

namespace StarEcs.Example;

internal static class Program
{
    private static void Main()
    {
        Ecs.Initialize();
        try
        {
            Console.WriteLine("StarEcs example");
            Console.WriteLine("EntityWithOneComponent: SharedComponent");
            Console.WriteLine("EntityWithMultipleComponents: SharedComponent, ValueComponent, ManagedReferenceComponent");

            using (var world = Ecs.CreateWorld())
            {
                Entity<EntityWithMultipleComponents> entity = Ecs.Spawn<EntityWithMultipleComponents>();
                int[] entityVisits = [0];
                entity.Get<SharedComponent>().Value = 42;
                entity.Get<ValueComponent>().Value = 1.5f;
                entity.Get<ManagedReferenceComponent>().Value = "managed data";

                StaticExampleQueries.AddQuery(2).Complete();
                StaticExampleQueries.CountEntityQuery(entityVisits).Complete();
                new InstanceExampleQueries().PrefixQuery("main: ").Complete();

                Console.WriteLine(
                    $"MainWorld entity: {entity.Get<SharedComponent>().Value}, {entity.Get<ValueComponent>().Value}, {entity.Get<ManagedReferenceComponent>().Value}, visits {entityVisits[0]}");
                Console.WriteLine($"Alive before destroy: {entity.IsAlive}");
                Ecs.Destroy(entity);
                Console.WriteLine($"Alive after destroy: {entity.IsAlive}");

                Ecs.SpawnBuffered<EntityWithOneComponent>(out var pending);
                Ecs.SpawnBuffered<EntityWithOneComponent>();
                Ecs.Replay();
                Entity<EntityWithOneComponent> bufferedEntity = pending.Resolve();
                bufferedEntity.Get<SharedComponent>().Value = 9;
                Console.WriteLine($"Default buffer entity: {bufferedEntity.Get<SharedComponent>().Value}");
                Ecs.DestroyBuffered(bufferedEntity);
                Ecs.Replay();
                Console.WriteLine($"Default buffer entity alive after replayed destroy: {bufferedEntity.IsAlive}");
            }

            using (var world = Ecs.CreateWorld<ExampleWorld>())
            {
                Entity<ExampleWorld, EntityWithMultipleComponents> entity = Ecs.Spawn<ExampleWorld, EntityWithMultipleComponents>();
                int[] entityVisits = [0];
                entity.Get<SharedComponent>().Value = 7;
                entity.Get<ValueComponent>().Value = 2;
                entity.Get<ManagedReferenceComponent>().Value = "managed data";

                StaticExampleQueries.AddQuery<ExampleWorld>(3).Complete();
                StaticExampleQueries.CountEntityQuery<ExampleWorld>(entityVisits).Complete();
                new InstanceExampleQueries().PrefixQuery<ExampleWorld>("typed: ").Complete();

                Console.WriteLine($"Typed world entity: {entity.Get<SharedComponent>().Value}, {entity.Get<ManagedReferenceComponent>().Value}, visits {entityVisits[0]}");
                using MutationBuffer<ExampleWorld> buffer = Ecs.CreateBuffer<ExampleWorld>();
                buffer.Spawn<EntityWithOneComponent>(out var pending);
                buffer.Destroy(entity);
                buffer.Replay();
                Entity<ExampleWorld, EntityWithOneComponent> bufferedEntity = pending.Resolve();
                Console.WriteLine($"Explicit buffer entity defaults to: {bufferedEntity.Get<SharedComponent>().Value}");
                buffer.Destroy(bufferedEntity);
                buffer.Replay();
            }

            using (var world = Ecs.CreateWorld())
            {
                Entity<EntityWithMultipleComponents> entity = Ecs.Spawn<EntityWithMultipleComponents>();
                entity.Get<SharedComponent>().Value = 10;
                entity.Get<ValueComponent>().Value = 2;

                var simulationRules = new UpdatesRules(typeof(ExampleBaseStage));
                var reportRules = new UpdatesRules(typeof(ExampleReportStage));
                using var updates = UpdateRuntime.Create(simulationRules, reportRules);
                for (int tick = 1; tick <= 2; tick++)
                {
                    var context = new UpdateContext();
                    context.Set(new StageTrace());
                    context.Set(new UpdateMultiplier(tick));
                    updates.RunTickAsync(simulationRules, context).GetAwaiter().GetResult();
                    Console.WriteLine($"Simulation tick {tick}: {string.Join(" -> ", context.Get<StageTrace>().Steps)}; shared {entity.Get<SharedComponent>().Value}");
                }

                var reportContext = new UpdateContext();
                reportContext.Set(new StageTrace());
                updates.RunTickAsync(reportRules, reportContext).GetAwaiter().GetResult();
                Console.WriteLine($"Report profile: {string.Join(" -> ", reportContext.Get<StageTrace>().Steps)}");
            }

            var squares = new int[4];
            Scheduler.ParallelFor(0, squares.Length, index => squares[index] = index * index);
            var sum = 0;
            var loop = Scheduler.ParallelForEachAsync(squares, value => Interlocked.Add(ref sum, value));
            loop.Complete();
            Console.WriteLine($"Parallel sum: {sum}");
        }
        finally { Ecs.Dispose(); }
    }
}

public readonly struct ExampleWorld;

[Archetype]
public partial struct EntityWithOneComponent;

[Archetype]
public partial struct EntityWithMultipleComponents;

[ComponentOf<EntityWithOneComponent>]
[ComponentOf<EntityWithMultipleComponents>]
public struct SharedComponent
{
    public int Value;
}

[ComponentOf<EntityWithMultipleComponents>]
public struct ValueComponent
{
    public float Value;
}

[ComponentOf<EntityWithMultipleComponents>]
public struct ManagedReferenceComponent
{
    public string? Value;
}

public static partial class StaticExampleQueries
{
    [Query<EntityWithMultipleComponents>]
    private static void Add(ref SharedComponent shared, in ValueComponent value, int multiplier)
    {
        shared.Value += (int)value.Value * multiplier;
    }

    [Query<EntityWithMultipleComponents>]
    private static void CountEntity<TWorld>(Entity<TWorld, EntityWithMultipleComponents> _, int[] entityVisits)
    {
        Interlocked.Increment(ref entityVisits[0]);
    }
}

public sealed partial class InstanceExampleQueries
{
    [Query<EntityWithMultipleComponents>]
    private void Prefix(ref ManagedReferenceComponent managed, string prefix)
    {
        managed.Value = prefix + managed.Value;
    }
}

[IsStage]
public sealed class ExampleBaseStage;

[IsStageThatUpdatesBefore<ExampleBaseStage>]
public sealed class ExampleBeforeStage;

[IsStageThatUpdatesIn<ExampleBaseStage>]
public sealed class ExampleInStage;

[IsStageThatUpdatesAfter<ExampleBaseStage>]
public sealed class ExampleAfterStage;

[IsStage]
public sealed class ExampleReportStage;

public readonly record struct UpdateMultiplier(int Value);

public sealed class StageTrace
{
    public ConcurrentQueue<string> Steps { get; } = new();
}

[IsManager]
public sealed class ExampleInputManager
{
    public ExampleInputManager(ManagerBag managers) { }

    public string Label => "main";
}

[IsManager]
[RequiresManager<ExampleInputManager>]
public sealed class ExampleStageManager
{
    private readonly ExampleInputManager _input;
    private int _simulationTicks;

    public ExampleStageManager(ManagerBag managers) => _input = managers.Get<ExampleInputManager>();

    [UpdatesIn<ExampleBeforeStage>]
    private void Before(UpdateContext context) => context.Get<StageTrace>().Steps.Enqueue("before");

    [UpdatesIn<ExampleBaseStage>]
    private void Base(UpdateContext context)
    {
        StaticExampleQueries.AddQuery(context.Get<UpdateMultiplier>().Value).Complete();
        context.Get<StageTrace>().Steps.Enqueue($"{_input.Label}:base#{++_simulationTicks}");
    }

    [UpdatesIn<ExampleInStage>]
    private void In(UpdateContext context) => context.Get<StageTrace>().Steps.Enqueue("in");

    [UpdatesIn<ExampleAfterStage>]
    private void After(UpdateContext context) => context.Get<StageTrace>().Steps.Enqueue("after");

    [UpdatesIn<ExampleReportStage>]
    private void Report(UpdateContext context) => context.Get<StageTrace>().Steps.Enqueue($"completed {_simulationTicks} simulation ticks");
}
