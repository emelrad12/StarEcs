# StarEcs

StarEcs is a parallel entity component system for .NET 11, built to iterate over large, mostly stable entity populations as fast as possible.

You write a function that handles one entity. A source generator turns it into a job that runs across all cores on StarEcs's own work-stealing scheduler. The hot path has no reflection, boxing, virtual dispatch or per-entity allocation.

## Features

- **Generated parallel queries.** Mark a method `[Query]` and call the generated `…Query<TWorld>()` method. The query runs on every core and returns a `JobHandle` you can wait on.
- **Component access checked at compile time.** A bundled analyzer proves that an archetype has every component a query or typed entity handle uses. An impossible access fails the build, so the hot path reads arrays without runtime checks.
- **Declarative schema.** Archetypes, components, tags and reusable component groups are declared with attributes. Startup checks the whole schema and reports every problem in one exception.
- **Moddable.** Any assembly can add components, tags or whole groups to an existing archetype with `[PartOf(...)]`. Queries that match by component pick up modded archetypes automatically.
- **Vectorized queries.** A `[VectorizedQuery]` callback receives `Span<T>` slices of consecutive entities plus a match mask, ready for AVX2.
- **Bitset tags.** Tags are per-entity on/off flags stored as one bit per entity, and parallel jobs can set them. Queries filter on tags 256 entities at a time, so skipping an entity costs almost nothing.
- **Direct and buffered mutation.** Spawn and destroy entities immediately, or record those changes from any thread and replay them later in one batch.
- **Spawn reservations and hooks.** An entity is reserved, written and then committed, so components and archetypes can validate its values and react to its creation at commit.
- **Component destructors.** A component can run cleanup when its entity is destroyed, such as destroying linked entities.
- **Three entity handles.** A typed 8-byte handle, a world-bound 12-byte handle and a plain 16-byte handle share one API. Each fixes more types at compile time and is faster. Generation counters detect stale handles.
- **Isolated worlds.** Each world is a type, and its storage lives in generic static fields. Worlds never share state and need no lookup, so several can run side by side, including in parallel test suites.
- **Lock-free scheduler.** [`StarEcs.Scheduling`](StarEcs.Scheduling/README.md) is a work-stealing job scheduler that uses no locks. You can use it on its own through `Scheduler.ParallelFor` and `Scheduler.ParallelForEach`.
- **Staged game updates.** You can optionally run a game tick as a graph of stages and managers. Stages that do not depend on each other run at the same time.

## Requirements

- .NET 11 on x64.
- A CPU that supports x86-64-v3, which includes AVX2, BMI1, BMI2, FMA, F16C, LZCNT and MOVBE. StarEcs uses these instructions directly, with no fallback, and refuses to start without them.

## Setup

Reference the runtime, and reference the generator as an analyzer:

```xml
<ItemGroup>
  <ProjectReference Include="StarEcs\StarEcs\StarEcs.csproj" />
  <ProjectReference Include="StarEcs\StarEcs.Generators\StarEcs.Generators.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

Keep analyzers enabled. The analyzer's proofs are what make unchecked component access safe. With `RunAnalyzers=false`, an invalid access compiles and reads the wrong memory.

## Usage

### Declare the schema

Components are structs, and they may hold managed references. Archetypes list their components directly or through groups.

```csharp
using StarEcs;

[Component] public struct Position { public Vector2 Value; }
[Component] public struct Velocity { public Vector2 Value; }
[Component] public struct Fuel { public float Value; }
[Tag] public struct Docked;

[ComponentGroup, WithComponent(typeof(Position), typeof(Velocity))]
public struct Motion;

[WithGroup(typeof(Motion)), WithComponent(typeof(Fuel)), WithTag(typeof(Docked))]
public struct Ship : IArchetype;

[WithGroup(typeof(Motion))]
public struct Asteroid : IArchetype;

public struct MainWorld : IWorld;
```

An entity keeps its archetype for life, so you cannot add or remove components at runtime. For state that turns on and off, use a tag.

### Start up, create a world, spawn

```csharp
Ecs.Initialize(new EcsSettings { Assemblies = [typeof(Ship).Assembly] });
using (var world = Ecs.CreateWorld<MainWorld>())
{
    Entity<MainWorld, Ship> ship;
    using (var reservation = Ecs.Spawn<MainWorld, Ship>())
    {
        reservation.Get<Fuel>().Value = 100;   // a ref into the component array, checked at compile time
        reservation.SetTag<Docked>();
        ship = reservation.Commit();           // runs the spawn hooks; the entity is alive from here
    }

    // ... run the game ...
}
Ecs.Dispose();
```

`Assemblies` lists the game and mod assemblies. StarEcs discovers archetypes, worlds, managers and stages only in those assemblies. Every call names its world, because there is no default world.

### Queries

Put queries in a `partial` type. An `in` parameter reads a component, a `ref` parameter writes one, and plain parameters are passed in by the caller.

```csharp
public static partial class Flight
{
    // Every archetype with Position and Velocity (ships and asteroids), except docked entities.
    [Query, IfNotTag(typeof(Docked))]
    private static void Move(ref Position position, in Velocity velocity, float deltaTime) => position.Value += velocity.Value * deltaTime;

    // Ships only, with the entity's handle.
    [Query(typeof(Ship))]
    private static void Strand<TWorld>(Entity<TWorld, Ship> ship, in Fuel fuel) where TWorld : struct, IWorld
    {
        if (fuel.Value <= 0)
        {
            Ecs.DestroyBuffered(ship);   // safe from parallel jobs; applied at Replay
        }
    }
}
```

```csharp
JobHandle move = Flight.MoveQuery<MainWorld>(deltaTime);
JobHandle strand = Flight.StrandQuery<MainWorld>();   // touches different components, so both run at once
move.Complete();
strand.Complete();
Ecs.Replay<MainWorld>();                               // apply the queued destroys
```

- `[Query(typeof(A), typeof(B))]` runs over the named archetypes. `[Query]` with no arguments runs over every archetype that has the queried components, and `[Without(...)]` excludes some of them.
- `[IfTag(...)]` and `[IfNotTag(...)]` filter entities by their tags.
- `Weight = JobWeightHint.Tiny` through `Huge` tells the scheduler how long the whole query takes on one thread, from about 0.5 µs (`Tiny`) to 5 ms (`Huge`). The scheduler uses it to decide how many threads share the query; a `Tiny` query runs on the calling thread. Without a weight, a query is treated as `Huge` and spread over every thread, so declare quick queries.
- Instance methods on classes work too: `manager.MoveQuery<MainWorld>(dt)`.
- If a callback throws, `Complete()` reports the exception in an `AggregateException`, and the world is faulted: every later operation on it throws, with the failure as the inner exception, until you dispose it. StarEcs never tries to repair a world after a fatal error.

### Vectorized queries

`[VectorizedQuery]` takes the same archetype arguments and `Weight` as `[Query]`, plus a required `VectorSize`: the callback receives spans of that many consecutive entities. The spans include entities that did not match, so write only to matched lanes. When `batch.IsFull` is false, blend your results with the lane mask:

```csharp
[Component] public struct Heat { public float Value; }
[Component] public struct Cooling { public float Rate; }
[WithComponent(typeof(Heat), typeof(Cooling))] public struct Reactor : IArchetype;

[VectorizedQuery(typeof(Reactor), VectorSize = 8)]
private static void Cool(QueryBatch batch, Span<Heat> heat, ReadOnlySpan<Cooling> cooling)
{
    var values = MemoryMarshal.Cast<Heat, float>(heat);
    var original = Vector256.Create<float>(values);
    var updated = original - Vector256.Create<float>(MemoryMarshal.Cast<Cooling, float>(cooling));
    if (!batch.IsFull)
    {
        updated = Vector256.ConditionalSelect(batch.LaneMask<float>(0), updated, original);
    }

    updated.CopyTo(values);
}
```

To get entity handles in a vectorized query, take `QueryBatch<TWorld, TArchetype>` and call `batch.GetEntity(index)`.

### Mutation

| | Direct | Buffered |
|---|---|---|
| Spawn | `Ecs.Spawn<MainWorld, Ship>()` … `Commit()` | `Ecs.SpawnBuffered<MainWorld, Ship>()` … `Commit()` |
| Destroy | `Ecs.Destroy(entity)` | `Ecs.DestroyBuffered(entity)` |
| Applied | immediately | at `Ecs.Replay<MainWorld>()` |

Direct mutations take effect immediately. Do not run them while a query is running on the same archetype. Buffered commands can be recorded concurrently from any thread, including from inside queries. A replay applies commands in order. A buffered destroy of an entity that is not alive, or a buffered spawn that fails validation, faults the world: the replay throws, and every later operation on that world throws until it is disposed. A buffered spawn stages its values with `Set` and gets them at replay.

To get the handle of a buffered spawn, ask for a receipt:

```csharp
using (var reservation = Ecs.SpawnBuffered<MainWorld, Ship>())
{
    reservation.Set(new Fuel { Value = 100 });
    reservation.Commit(out var pending);
}
Ecs.Replay<MainWorld>();
Entity<MainWorld, Ship> ship = pending.Resolve();
```

The calls above use each world's default buffer. `Ecs.CreateBuffer<MainWorld>()` gives you a separate buffer that you replay on its own schedule.

### Entity handles

```csharp
Entity<MainWorld, Ship> typed = reservation.Commit();            // fastest; Get<T>() is proven at compile time
Entity<MainWorld> inWorld = typed;                              // any archetype; Has<T>() / Get<T>() checked at runtime
Entity anywhere = typed;                                        // any world; the kind to store inside components

if (anywhere.TryAs<MainWorld, Ship>(out var ship) && ship.IsAlive)
{
    ship.Get<Fuel>().Value += 10;
}
```

Converting to a less specific handle is implicit. Converting back uses `As` (which throws on a mismatch) or `TryAs`. `IsAlive` compares the handle's generation with the slot's, so a handle to a destroyed entity never reaches the entity that reused its slot.

### Component destructors

```csharp
[Component]
public struct TrailLink : IComponentDestructor
{
    public Entity Trail;

    public readonly void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld => context.Destroy(Trail.As<TWorld>());
}
```

Destructors run whenever their entity is destroyed: directly, by a replay, or when the world is disposed. The entity is still alive and readable while they run. Destroys a destructor queues run before the original destroy returns.

### Spawn hooks

```csharp
[Component]
public struct Hull : IComponentValidator<Hull>
{
    public float Integrity;

    public static void Validate<TWorld>(in Hull hull, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld
    {
        if (hull.Integrity <= 0) context.Fail("Integrity must be positive.");
    }
}
```

At commit, every validator of the entity's components and archetype runs first, read-only. If any calls `Fail`, the reservation is aborted and `Commit` throws `SpawnValidationException` listing every failure. Then the entity becomes alive and its `OnSpawned` hooks run (`IComponentSpawned<TSelf>`, `IArchetypeSpawned<TSelf>`), for effects outside the entity such as registering it with a tracker. Hooks do not write the entity, so their order does not matter.

### Extending archetypes from a mod

```csharp
[PartOf(typeof(Ship))] public struct Cargo { public int Units; }
[Tag, PartOf(typeof(Ship))] public struct Smuggler;
```

The mod's assembly must be listed in `EcsSettings.Assemblies`. Ships then have `Cargo` and `Smuggler`, and typed handles and queries can use them like any other component or tag.

### Staged updates

Stages are marker classes, and managers declare the stage each of their update methods runs in. The runtime builds each manager once and runs a whole tick's stage graph:

```csharp
[IsStage] public sealed class SimulationStage;
[IsStageThatUpdatesAfter(typeof(SimulationStage))] public sealed class RenderStage;

[IsManager]
public sealed class FlightManager
{
    public FlightManager(ManagerBag managers) { }

    [UpdatesIn(typeof(SimulationStage))]
    private void Advance(UpdateContext context) => Flight.MoveQuery<MainWorld>(context.Get<FrameTime>().Seconds).Complete();
}
```

```csharp
var rules = new UpdatesRules(typeof(SimulationStage));
using var updates = UpdateRuntime.Create(rules);
var context = new UpdateContext();
context.Set(new FrameTime(1 / 60f));
updates.RunTick(rules, context);
```

`RunTick` blocks until the tick has finished. The calling thread runs methods itself and hands the methods ready alongside them to the scheduler's workers, so a tick allocates nothing and a chain of stages never leaves one thread. While it waits, the calling thread runs queued work too, and so does a method waiting for an ECS job, which may then run another update method first. The methods in one stage run concurrently. Related stages run before, inside or after the stage they name, and stages unrelated to each other run in parallel.

## Things to know

- **You own synchronization.** StarEcs does not detect conflicting access. Do not run queries that write the same component at the same time. Finish an archetype's queries before you spawn or destroy entities in it directly, or use buffered mutation instead.
- **No nested waiting.** A query callback must not schedule or wait for another job.
- **Shut down on the starting thread.** Call `Ecs.Dispose()` on the thread that called `Ecs.Initialize`. In an async `Main`, an `await` can resume on a different thread.
- **One live world per world type.** Disposing a world first completes its jobs. It throws if a buffer still holds commands that were never replayed.
- **List every assembly.** Typed access trusts the compile-time proof. An archetype extended by an assembly missing from `EcsSettings.Assemblies` compiles, but reads empty storage.

## Repository layout

| Project | Contents |
|---|---|
| `StarEcs` | Runtime: schema, storage, entity handles, mutation, staged updates |
| `StarEcs.Generators` | Query source generator and the analyzer that proves component access |
| `StarEcs.Scheduling` | Standalone lock-free job scheduler |
| `StarEcs.Tests`, `StarEcs.Generators.Tests`, `StarEcs.Scheduling.Tests` | MSTest suites |
| `StarEcs.Benchmarks` | BenchmarkDotNet suites (run in Release) |
