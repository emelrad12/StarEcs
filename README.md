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
- **Physics.** The optional [`StarEcs.Physics`](#physics) library moves and collides rigid bodies, immovable bodies and fast particles stored as ordinary entities.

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
var world = Ecs.CreateWorld<MainWorld>();

var reservation = Ecs.Spawn<MainWorld, Ship>();
reservation.Get<Fuel>().Value = 100;                  // a ref into the component array, checked at compile time
reservation.SetTag<Docked>();
Entity<MainWorld, Ship> ship = reservation.Commit();  // runs the spawn hooks; the entity is alive from here

// ... run the game ...

world.Dispose();  // not in a using block: after an exception, report it and end the process instead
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
- If a callback throws, `Complete()` reports the exception in an `AggregateException`. StarEcs supports one path: after any exception the world's state is unspecified, and the program is expected to end.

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

Direct mutations take effect immediately. Do not run them while a query is running on the same archetype. Buffered commands can be recorded concurrently from any thread, including from inside queries. A replay applies commands in order. A buffered destroy of an entity that is not alive, or a buffered spawn that fails validation, makes the replay throw, and the program is expected to end. A buffered spawn stages its values with `Set` and gets them at replay.

To get the handle of a buffered spawn, ask for a receipt:

```csharp
var spawn = Ecs.SpawnBuffered<MainWorld, Ship>();
spawn.Set(new Fuel { Value = 100 });
spawn.Commit(out var pending);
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

At commit, every validator of the entity's components and archetype runs first, read-only. If any calls `Fail`, `Commit` throws `SpawnValidationException` listing every failure, and the entity never becomes alive. Then the entity becomes alive and its `OnSpawned` hooks run (`IComponentSpawned<TSelf>`, `IArchetypeSpawned<TSelf>`), for effects outside the entity such as registering it with a tracker. Hooks do not write the entity, so their order does not matter.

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

## Physics

`StarEcs.Physics` is a collision and motion library for space games built on StarEcs. Bodies are ordinary entities: an archetype opts in with one component
group, and the library's queries step every archetype that has it. It is designed for a million bodies or more in a world, most of them particles.

### Body kinds

An archetype includes exactly one of three groups. Including two fails `Ecs.Initialize`.

| Group | What it is | Its components |
|---|---|---|
| `RigidBody` | A ship or a crate: forces and torques move and turn it | position, rotation, linear and angular velocity, mass, inertia, drag, wrench |
| `ImmovableBody` | An asteroid or a station: it collides as an infinite mass and is never written | position, rotation, and the `Collider` group |
| `Particle` | A projectile: a point with a sphere around it, moved along its velocity | position, linear velocity, mass, particle (radius, restitution, friction) |

A body collides when its archetype also includes a collider group:

| Group | For | Its components |
|---|---|---|
| `Collider` | A `RigidBody`. An `ImmovableBody` already has it | shape, collision filter |
| `ParticleCollider` | A `Particle`, which collides as its own sphere | collision filter, and the `Interceptor` tag |

```csharp
[WithGroup(typeof(RigidBody), typeof(Collider))] public partial struct Ship : IArchetype;
[WithGroup(typeof(ImmovableBody))] public partial struct Asteroid : IArchetype;
[WithGroup(typeof(Particle), typeof(ParticleCollider))] public partial struct Shell : IArchetype;
[WithGroup(typeof(RigidBody))] public partial struct Wreck : IArchetype;  // moves, and passes through everything
```

A body without a collider passes through everything, and no ray cast or range query finds it. The step moves it and does nothing else with it: finding
contacts is most of a tick's cost, and the queries that do it visit only archetypes with a collider. So leave the group out of whatever never collides. The
first step call throws if an archetype with a position has only a part of a collider, such as a shape and no filter. An archetype without a position is no
body, so it may keep either one for a use of its own.

A particle with the `Interceptor` tag is an interceptor, such as a point-defence round: it moves before the other particles and can hit them.

Positions are doubles, so a body can be a billion kilometres from the origin. Everything else is a float. The units are metres, kilograms, seconds and
radians. Velocities are in world space, and angular velocity, inertia, drag and torque are in the body's frame.

### Shapes

A shape is a set of spheres, capsules, boxes and convex hulls placed in the body's frame, registered once with the space's registry. A body names its shape
by id in `ShapeComponent`. Restitution and friction belong to the shape. Registration checks the definition and lists every problem in one exception.

```csharp
var space = new PhysicsSpace();
int hull = space.Shapes.Register(new ShapeDefinition(
    new[] { Primitive.Capsule(new Vector3(0, 0, -40), new Vector3(0, 0, 40), 12), Primitive.Box(new Vector3(0, 15, 0), Quaternion.Identity, new Vector3(10, 4, 20)) },
    Restitution: 0.2f, Friction: 0.5f));
```

`Primitive.Hull` takes 4 to 64 points and is the smallest convex solid around them. Points inside it or in the middle of its faces change nothing. Points
that all lie in one plane are refused. Registration works out the solid's faces and edges once, so list each hull once and share the shape between bodies.

A shape with a hollow, such as a carrier with a hangar, is made of several hulls, because one hull closes over every hollow it spans. Shapes may have
hundreds of pieces: one with more than 8 gets a tree of them at registration, so a body near it is tested only against the pieces it passes. A contact does
not say which piece was hit.

### A tick

A tick is three calls in this order, all with the same world. Each call runs its work on the StarEcs workers and returns when it is done.

```csharp
space.StepBodies<MainWorld>(1 / 20.0);  // move rigid bodies, find and resolve their contacts
// Read space.Contacts here: collision damage, effects.

space.StepInterceptors<MainWorld>();     // interceptors hit the particles where they stand
for (int buffer = 0; buffer < space.Contacts.BufferCount; buffer++)
{
    foreach (Contact hit in space.Contacts.GetBuffer(buffer))
    {
        if (hit.A.IsAlive) Ecs.Destroy(hit.A);  // the interceptor
        if (hit.B.IsAlive) Ecs.Destroy(hit.B);  // what it hit, which then takes no part in the particle phase
    }
}

space.StepParticles<MainWorld>();        // the other particles hit the bodies
// Read space.Contacts again: projectile hits.
```

`Contacts` holds the latest call's contacts, in one or more buffers: walk `GetBuffer(0)` to `GetBuffer(BufferCount - 1)`. A contact names both entities, and
gives the world point, the normal, the time within the tick, the overlap depth, the closing speed and the impulse. The step has already applied the response.
Game code reads contacts to apply damage or play effects. A tick may be 20 to 200 ms.

### Filters

`CollisionFilterComponent` holds the layers a body is on, the layers it collides with, and an optional group. Two bodies collide when each one's mask
covers the other's layers and they do not share a nonzero group. A ship and its own shells share a group so they never hit each other.

An entity never changes archetype, so to switch off the collisions of one that has a collider, set its `Layers` to zero: it then collides with nothing and no
query finds it. It still costs as much as a body that collides.

### Ray casts and range queries

`RayCast` finds the closest rigid or immovable body along a ray, optionally with a radius. `QueryRange` finds every body whose shape comes within a
radius of a point, and writes the hits into a buffer you supply. Both see bodies where the latest `StepBodies` left them: their answers hold from the end
of one `StepBodies` until the next starts. A body the game moves in between is seen where the step left it. Both may be called from any number of threads,
allocate nothing, and must not run while a step call is running. A ray's precision does not depend on its length.

`QueryParticleRange` does the same for particles, but only between `StepInterceptors` and `StepParticles`. It sees only the particles that some
interceptor's mask covered this tick, and with no interceptors it finds nothing.

### Determinism

With the scheduler single-threaded (`Ecs.Initialize(settings, SchedulerThreadingMode.SingleThreaded)`), two runs from the same state give the same
results bit for bit, contact lists included. Multi-threaded, contacts are found in an order that depends on timing, so results may differ slightly between
runs while each is valid.

### Limits

- **Spin is ignored in sweeps.** A body sweeps along its path turned as it was when the tick began; its new rotation takes effect next tick.
- **A contact ends a body's first path.** After its first contact a body goes on with its new velocity for the rest of the tick. If that second leg meets
  another body, both stop there with no contact and keep their velocities; the next tick reports the contact. A third body can still run into a stopped
  one, by at most one tick's travel, and is pushed out the next tick.
- **A particle stops against a light body.** A body's share of a particle's impulse lands after the phase, so a particle that hits a light body with
  little restitution stops at the contact for the rest of the tick. It never sinks in.
- **One contact point per pair a tick**, at the middle of the touching patch. A body lies still when one piece of it is pressed onto one flat face. Where
  several pieces touch, the contact moves from one patch to another between ticks and the body rocks, mostly by a few degrees. One pushed down hard for
  minutes without friction can tip over.
- **No joints, no sleeping, no continuous rotation.** Every body is stepped every tick.
- **Touching tolerance.** Surfaces count as touching within 1 cm, or 0.1% of the smaller shape for large ones.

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
| `StarEcs.Physics` | Optional collision and motion library |
| `StarEcs.Tests`, `StarEcs.Generators.Tests`, `StarEcs.Scheduling.Tests`, `StarEcs.Physics.Tests` | MSTest suites |
| `StarEcs.Benchmarks` | BenchmarkDotNet suites (run in Release) |
