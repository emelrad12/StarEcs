# Staged updates

`UpdateRuntime` runs a host's update methods in an order declared by stage attributes. A host registers one or more update profiles, and each tick runs one profile to completion. StarEcs owns no clock: the host calls `RunTick` when it wants a tick. The runtime orders the methods, runs them on scheduler threads and reports their failures. Scheduling itself is in [scheduler.md](scheduler.md), and the ECS jobs that update methods start are in [queries.md](queries.md).

## Declaring stages

A stage is a class, usually empty, that names a point in the update. It must be concrete, not generic, and must not declare instance fields anywhere in its hierarchy, so it carries metadata only. A stage is one of two kinds:

- **Base stage**, marked `[IsStage]`. A profile can request it by listing it in `UpdatesRules`.
- **Related stage**, marked with one or more of `[IsStageThatUpdatesBefore(...)]`, `[IsStageThatUpdatesIn(...)]` or `[IsStageThatUpdatesAfter(...)]`. Each attribute can be repeated and names one or more stage types. A related stage is never also a base stage, and a class with neither marker is not a stage.

The relation kinds mean:

| Attribute on stage X | Ordering |
|---|---|
| `Before(T)` | X finishes before T starts. |
| `In(T)` | X starts after T's methods have run, and X finishes before T finishes. X's methods run inside T. |
| `After(T)` | X starts after T finishes. |

`StageCatalog` in `StarEcs/Updates/StagePlan.cs` validates the declarations. Startup rejects a stage that has a relation with an empty list, a null entry, a repeated kind and target pair, a relation to itself, a relation to a type that is not a registered stage, or a cycle among the relations.

## Declaring managers and update methods

A manager is a concrete class that derives from `Manager`. It names the managers it needs as the parameters of its constructor, and `ManagerBag` (`StarEcs/Updates/ManagerBag.cs`) constructs each manager once, after those it names. The program's [`Hooks`](hooks.md) are a manager too, which StarEcs makes itself. Exactly one constructor takes only managers, or nothing; any other, such as one that a test calls with mocks, takes at least one thing that is none. An abstract class that derives from `Manager` is no manager itself, but what several have in common. A missing manager and a circle of managers that need each other are refused before any is constructed. `ManagerBag.Managers` lists those that it constructed and those that the host handed over, and `Get` finds one by its type. Disposal runs in reverse construction order, and disposing the bag twice throws. A constructor that throws propagates at once, and the managers already built are not disposed. A `Dispose` that throws propagates at once, and the managers after it in disposal order are not disposed. A failure at startup or shutdown is a bug the host stops on, so StarEcs adds no clean-up to make the half-built or half-disposed set consistent (see the error-handling rules in [architecture.md](architecture.md)).

A host can make managers itself and hand them to `UpdateRuntime.Create`. This is for what has to exist before StarEcs starts, such as the loaded mods, whose assemblies StarEcs needs. They are there before any other manager is constructed, and their update methods run like those of others. The bag neither constructs nor disposes them. A manager that only the host can make derives from `HostManager`: it needs no constructor that takes managers, and leaving it out is refused at startup.

An update method is a method on a manager marked `[UpdatesIn(typeof(Stage))]`. It must be an instance method, `void`, non-generic, not `async`, and take exactly one `UpdateContext` parameter. It may be private. The .NET rule that asks for a static method (CA1822) is silent on update methods, through a suppressor that ships with the generators. Annotated methods inherited from a base class are rejected, so an update method is always declared on the manager that runs it. The stage must be a registered stage.

The analyzer reports a manager without a usable constructor, or an update method in a class that is none (SECS026), and an update method that has the wrong shape or names a type that is no stage (SECS027). `UpdateRuntime.Create` checks these again, together with what only the whole program shows: whether each stage and manager is in a listed assembly, circles of managers, inherited update methods, and the relations between stages.

Update methods are synchronous. A method that starts ECS jobs must complete them before it returns (see [Scheduled invocation state](#scheduled-invocation-state) for why the runtime cannot do this for it).

## Profiles

`UpdatesRules` is a profile: a set of base stages. It copies its list, rejects nulls and duplicates, and registers a profiler name made of the base stage names joined with `+`. A profile requests base stages only. `UpdateRuntime.Create` compiles each profile by activating every stage that has a relation to an active stage, repeatedly, until nothing changes. A profile that activates a stage without a stage it waits for is rejected at startup, even when another profile activates that one, so a profile can never run a stage whose prerequisite is missing.

Profiles are compiled once, when the runtime is created. A tick uses the compiled graph and does not rebuild it.

## Ordering

Each stage in a profile becomes three events: `start`, `updated` and `finished`. `StageCatalog.BuildGraph` adds these edges:

- `start → updated → finished` for every stage, so a stage's `updated` event follows its methods running.
- For `Before(T)` on X: `X.finished → T.start`.
- For `In(T)` on X: `T.updated → X.start` and `X.finished → T.finished`.
- For `After(T)` on X: `T.finished → X.start`.

A stage with no update methods completes its start event at once. Stages with no ordering between them run concurrently. A stage that is `After` a `Before` target can overlap that target, because it starts only when the target itself has finished.

The runtime does not infer which components conflict. Stage relations are how a host orders ECS access between stages; two stages that touch the same components must be related.

## UpdateRuntime and RunTick

`UpdateRuntime.Create(params UpdatesRules[])` discovers stages and managers in the assemblies that `EcsSettings` lists, so StarEcs must be initialized first. A second overload first takes the managers that the host made itself. It builds the managers, compiles each profile, creates one delegate per update method, and caches everything in an `UpdateTick` per profile.

`RunTick(rules, context)` runs one tick and returns when it has finished. The rules are checked against the registered profiles, and an unregistered one throws. Ticks run one at a time: the runtime is idle, running or disposed. A tick started while another is running throws, and so does one on a disposed runtime.

Within a tick (`StarEcs/Updates/UpdateTick.cs`):

1. The tick marks its start for the profiler, and copies the predecessor counts into a per-tick array.
2. Every event with no predecessors is readied. Readying a start event with methods queues them: the calling thread keeps one method to run itself, and the rest go to the scheduler's workers through `Scheduler.QueueDetached`.
3. A thread that finishes a method decrements its stage's method count. When the count reaches zero, it completes the stage's start event, and that readies its successors. A thread keeps one ready method to run itself and queues the others.
4. Once the calling thread has nothing of its own to run, it waits with the same loop as a job handle (`CompletionWaiter`), running queued work meanwhile. The tick ends when the event count reaches zero.

Thread placement follows from this. A chain of stages with one method each never leaves the thread that started the tick. Methods that become ready together spread across workers.

**Failures.** A method that throws records its exception on a lock-free stack and sets the tick's failed flag. Methods that have already started run to completion. Methods that have not started are skipped, and their events still complete so the tick can end. When the tick ends with failures, `RunTick` throws an `AggregateException` with the message "One or more update methods failed." that holds every failure, oldest first. The runtime does not mark itself failed, because the host stops on the exception; running another tick after one is unsupported. A method whose exception is caught inside `RunFrom` never reaches the scheduler, so a detached item does not throw.

**Waiting inside methods.** A method may wait for an ECS job it started. The waiting thread runs queued work meanwhile, which may be another update method, so a method can be held up by one it picked up. This cannot deadlock, and the cost is the added delay. Waiting for a job another method started can deadlock, for the reason [scheduler.md](scheduler.md#public-api) gives.

**Execution context.** The host's `ExecutionContext`, including `AsyncLocal` values, does not flow to scheduler workers. Methods must not rely on it.

**Disposal.** `Dispose` refuses to run during a tick, and a second `Dispose` throws. It frees each method's `GCHandle`, then disposes the managers. If `UpdateRuntime.Create` fails after discovery, it propagates the failure without disposing what it had built.

## UpdateContext

`UpdateContext` is the per-tick value bag a host passes to `RunTick`. It is keyed by exact type, so a value set as a base type is not found under a derived type. `Set<T>` replaces a value of the same type (last write wins), `Get<T>` throws `KeyNotFoundException` when the value is missing, and `TryGet<T>` reports it. Null values are rejected.

Values are read by methods running on several threads. The bag is thread-safe, but a mutable value inside it is the caller's to synchronize. The bag currently stores values in a `ConcurrentDictionary`, which takes locks internally on writes. That conflicts with the no-heavy-synchronization rule in [scheduler.md](scheduler.md#no-heavy-synchronization). Replacing it is open work.

A host creates a fresh context per tick, and the managers and graph are reused:

```csharp
var rules = new UpdatesRules(typeof(SimulationStage));
using var updates = UpdateRuntime.Create(rules);
for (var frame = 1; frame <= 4; frame++)
{
    var context = new UpdateContext();
    context.Set(new FrameInput(frame, 1));
    updates.RunTick(rules, context);
}
```

## Allocation per tick

A steady-state tick allocates nothing on the calling thread. `UpdateRuntimeTest.RunTick_SteadyState_AllocatesNothingOnCallingThread` checks this with `GC.GetAllocatedBytesForCurrentThread`. What the runtime does allocate:

- At creation: the compiled graph, the method delegates, one `UpdateMethod` with its `GCHandle` for each update method and each profile that runs its stage, and the per-tick arrays.
- Per tick: nothing. The predecessor counts are copied into an array that already exists, and the per-tick counters are reset in place.
- On failure: the `AggregateException`, and the `JobFailure` nodes for each failure.

The profiler's span and marker writes go to preallocated rings and do not allocate.

## Scheduled invocation state

Each update method has one `UpdateMethod` for every profile that runs its stage, created with the runtime. It is the context of a detached scheduler item: the item's function is `UpdateMethod.Run`, and its context is a `GCHandle` to the `UpdateMethod`, allocated when the method is created and freed when the runtime is disposed. Queuing a method therefore needs no allocation, and running it finds its stage's tick through the handle.

An update method invocation is not a scheduler job. It has no `JobState` and no `JobHandle`, so the tick, not a handle, tracks its completion, through the event counters described above. Failures from an invocation are caught inside `UpdateTick.RunFrom` and pushed onto the tick's `JobFailure` stack. The tick's per-tick state is shared by all of its methods and is reset by the next tick. Only one tick runs at a time, which is why that state needs no allocation and no lock.

## Profiling ticks and stages

Each tick writes a `TickStart` marker with the profile's name and the tick number, and a `TickEnd` marker when it finishes. Each stage writes a `StageStart` marker when its start event is readied and a `StageEnd` marker when its finished event completes. Each method runs inside an `UpdateMethod` span named `Manager.Method` from the method's declaring type. The calling thread's wait for the rest of the tick is a `Wait` event with the profile's name. The methods and the wait of the thread that runs the tick are recorded only if it is the one that initialized the scheduler, because other threads have no lane. A profiler capture (`SchedulerProfiler.CaptureTicks`) counts ticks of the profile whose name matches. See [scheduler.md](scheduler.md#profiler) for the capture and live APIs.

## Rules and invariants

- Stages carry no instance fields. A stage is a key for ordering, and its instance state would be shared across ticks in a way that is not visible from the graph.
- A method is an instance method on the manager that declares it. Inherited update methods are rejected so the graph cannot change under a subclass.
- Ticks never overlap on one runtime. The per-tick state and the failure flag depend on it.
- A method that fails stops the tick's unstarted work, and the host must treat a tick failure as the end of the runtime: there is no recovery path inside StarEcs, and no check that the host stopped.
- Stage relations are the only ordering between update methods. Adding a relation changes which methods can run together, so a relation change is a behavior change.
- An update method finishes its ECS jobs before returning, or accepts that a sibling method runs in the wait.

## Code map

- `StarEcs/Updates/UpdateRuntime.cs`: `UpdateRuntime`: creation, discovery, `RunTick`, the tick state machine, disposal.
- `StarEcs/Updates/UpdateTick.cs`: `UpdateTick`, `UpdateMethod`: the per-tick event graph walk, method queueing, failure stack.
- `StarEcs/Updates/StagePlan.cs`: `StageCatalog`, `StagePlan`: stage validation, profile compilation, the event graph.
- `StarEcs/Updates/UpdateDeclarations.cs`: `IsStageAttribute`, `IsStageThatUpdatesBeforeAttribute`, `IsStageThatUpdatesInAttribute`, `IsStageThatUpdatesAfterAttribute`, `UpdatesInAttribute`.
- `StarEcs/Updates/UpdatesRules.cs`: `UpdatesRules`: a profile's base stages and profiler name.
- `StarEcs/Updates/UpdateContext.cs`: `UpdateContext`: the per-tick value bag.
- `StarEcs/Updates/Manager.cs`: `Manager`, `HostManager`: what managers derive from.
- `StarEcs/Updates/ManagerBag.cs`: `ManagerBag`: manager construction in dependency order, lookup and disposal.
- `StarEcs.Generators/UpdateMethodSuppressor.cs`: silences CA1822 on update methods.
- `StarEcs.UpdateFixtures/FixtureDeclarations.cs`: `ModStage`, `ModManager`: a mod-style stage and manager used by discovery tests.

## Testing

- `StarEcs.Tests/Updates/UpdateRuntimeTest.cs`: stage phase order, one-thread and worker placement, failure aggregation, the steady-state allocation check, startup rejections (cycles, missing and duplicate relations, invalid signatures, inherited methods, null stages), discovery across assemblies, and profiler capture of ticks.
- `StarEcs.Tests/Updates/StageCatalogTest.cs`: stage validation and profile compilation.
- `StarEcs.Tests/Updates/UpdateContextTest.cs` and `UpdatesRulesTest.cs`: context keying, null rejection and concurrent replacement; rule snapshots and duplicate base stages.
- `StarEcs.Tests/Updates/ManagerBagTest.cs`: which constructor is used, managers from the host, lookup and disposal.
- `StarEcs.Generators.Tests/EcsAnalyzerTest.Managers.cs`: what the analyzer reports about managers and update methods.
- `StarEcs.Tests/Updates/UpdateDeclarationsTest.cs`: where the stage and update attributes may be used.
- `StarEcs.Tests/Updates/ImplicitUseAnnotationTest.cs`: the attributes' implicit-use annotations.
- `StarEcs.Tests/ThreadUseTest.cs`: the scan that keeps update work off the .NET thread pool.
