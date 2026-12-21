# Entities

An entity is one slot in one archetype's storage in one world, named by a handle that carries the slot and a generation. This document covers the handle types, liveness, spawn reservations, spawn hooks, destroying, tags, component destructors, the two mutation modes, and the synchronization rules callers keep. Archetypes and world markers are in [schema.md](schema.md). The arrays behind slots are in [storage.md](storage.md). Queries are in [queries.md](queries.md). Job scheduling is in [scheduler.md](scheduler.md), and stage and tick ordering is in [updates.md](updates.md).

## Handle types

There are three handle structs with one API. Each layer fixes one more type argument at compile time, so each is faster than the one before.

| Handle | Size | Stores | Component and tag access |
|---|---|---|---|
| `Entity<TWorld, TArchetype>` | 8 bytes | slot, generation | Unchecked; the analyzer proves membership |
| `Entity<TWorld>` | 12 bytes | archetype id, slot, generation | Checked at runtime against the archetype |
| `Entity` | 16 bytes | world id, archetype id, slot, generation | Checked at runtime, dispatched on the world id |

All three implement `IEntity` (`StarEcs/Ecs/IEntity.cs`). Its public members are `IsNone`, `IsAlive`, `Has<T>()`, `Get<T>()`, `Set<T>(in T)`, `Read<T>()`, `ArchetypeHasTag<T>()`, `HasTag<T>()`, `SetTag<T>()` and `ClearTag<T>()`. Generic code constrains on `where TEntity : struct, IEntity`, so each struct's own method is reached through a constrained call without boxing. The interface's internal members can be implemented only inside StarEcs, so no other type can be a handle. `IEntity<TWorld>` adds nothing; the two world-bound handles implement it, and world-typed entry points such as `DestroyContext<TWorld>.Destroy` constrain on it, so the compiler rejects another world's handle.

A default handle is none: generation 0. `IsNone` is true and `IsAlive` is false. A none handle throws from `Has`, the runtime-checked `Get` and all tag members. The typed handle's `Get` and `Set` do not check for none. The analyzer has already proven the access, and it stays a plain array read.

Handles compare by value. Two handles to one entity are equal once both are widened to the same form. `ToString` names the type arguments, for example `Entity<MainWorld, Ship>(slot 2, generation 3)`.

## Widening and narrowing

Widening is implicit: typed to world, world to plain, and typed to plain. Narrowing names the missing type argument, with a throwing and a trying form:

- `Entity.As<TWorld>()` and `Entity.TryAs<TWorld>(out ...)`
- `Entity.As<TWorld, TArchetype>()` and `Entity.TryAs<TWorld, TArchetype>(out ...)`
- `Entity<TWorld>.As<TArchetype>()` and `Entity<TWorld>.TryAs<TArchetype>(out ...)`

The throwing form raises `InvalidOperationException` naming both types. The trying form returns false. A world or archetype outside the schema throws from either form. A none handle narrows to none, and `TryAs` returns true for it, so an optional handle needs no branch. The throws sit in separate methods so that `As` inlines, because a query narrows a stored handle once per entity.

## Liveness and generations

Each archetype in each world keeps a `uint` generation per slot. A handle is alive when its generation is non-zero and equals the slot's current generation, read with a volatile load. An out-of-range slot is never alive.

- A fresh slot starts at generation 1. Destroying an entity sets the slot's generation to 0 and pushes the slot onto the free stack with its next generation. The next spawn into that slot uses that generation. An aborted reservation frees its slot the same way, so the generation it held is spent without ever being alive.
- If the next generation would wrap to 0, the slot is retired permanently. Its history records `uint.MaxValue`, so no handle can alias a reused slot. Direct spawn and replay both skip retired slots.
- Generation history survives world disposal. A recreated world continues each slot from its last generation, so a handle from an earlier lifetime is stale.
- `IsAlive` is a point-in-time answer. A structural change on another thread can change it right after the check. Callers that need liveness across a job exclude structural changes themselves.
- On the world and typed handles, `IsAlive` throws if the world is not active. The plain handle dispatches on its world id.

A plain `Entity` is meaningful for one program lifetime, because world and archetype ids are assigned by `Ecs.Initialize`. Handles have no serialization support.

## Spawning and destroying directly

A spawn has three steps: reserve, write, commit. Validation and other spawn hooks run at commit, so they see the values the spawner wrote rather than defaults.

```csharp
using var reservation = Ecs.Spawn<MainWorld, Ship>();
reservation.Get<Fuel>().Value = 100;
reservation.SetTag<Docked>();
Entity<MainWorld, Ship> ship = reservation.Commit();
```

`Ecs.Spawn<TWorld, TArchetype>()` returns a `SpawnReservation<TWorld, TArchetype>` (`StarEcs/Ecs/SpawnReservation.cs`). It throws if the world is not active, or if a destructor or spawn hook of the same world is running.

- **Reserve.** The reservation takes a slot the way every spawn does: a free slot first, last in first out; otherwise the used length advances and the arrays grow. The slot's alive bit stays clear and its generation stays 0, so queries do not visit it and no handle to it is alive. Its components are default and its tags clear. Fresh array elements are already default, and a reused slot was reset when its previous occupant was destroyed or aborted, so reserving does not clear it again.
- **Write.** The reservation has the typed handle's access members: `Get<T>()`, `Set<T>(in T)`, `Read<T>()`, `HasTag<T>()`, `SetTag<T>()` and `ClearTag<T>()`. They are unchecked and proven by the analyzer, as on `Entity<TWorld, TArchetype>`. `reservation.Entity` is the handle the entity will have. Its `IsAlive` is false until commit, but its component and tag access reaches the reserved slot, because no handle's access checks liveness. A parent and child being built together can therefore store each other's handles.
- **Commit.** `Commit()` runs the archetype's validators (see Spawn hooks below). If every validator passes, the slot's generation is written, its alive bit is set and the active count rises. The entity's `OnSpawned` hooks then run, and `Commit` returns the live typed handle. If any validator fails, the reservation is aborted and `Commit` throws `SpawnValidationException` listing every failure.
- **Abort.** `Dispose()` on a reservation that is still open aborts it: its components and tags are reset, and the slot is freed with the generation after the reserved one, so a kept `reservation.Entity` never matches a later occupant of that slot. A generation that would wrap retires the slot, as a destroy does. `Dispose()` after `Commit()` does nothing, so `using` is the normal form: an exception thrown while the entity is being written leaves the block through `Dispose` and never commits a half-written entity. `Commit()` on a reservation that was already committed or aborted throws `InvalidOperationException`.

A reservation is a `ref struct`, so it cannot be stored in a field, captured or kept past the method that opened it. Each world counts its open reservations. Disposing a world while one is still open is a fatal error: the world faults, is released, and disposal throws `InvalidOperationException` (see [architecture.md](architecture.md)). A reservation that is never committed or disposed is a bug in the caller, and StarEcs makes it loud rather than trying to recover from it. On a faulted world, `Dispose()` of an open reservation does nothing, so a `using` block never hides the fatal error while it unwinds.

Reservations may be nested: one may be opened, written and committed while another is open, which is how a parent's children are spawned before the parent commits. Reserving, committing and aborting are structural operations of the archetype, under the rules in Caller-managed synchronization below.

Growth replaces the archetype's arrays one at a time: generations, the reserved generations of open reservations, each component's array (a columnar component's columns together, so a reader never sees them at two capacities), the alive and zero words, and each tag's bits. An exception while it runs, such as running out of memory, leaves the arrays inconsistent and faults the world; nothing is undone. Capacities are powers of two from 256 (`StorageArrays.MinimumCapacity`), so every capacity is a multiple of the largest vector size.

`Ecs.Destroy(entity)` calls the handle's own `DestroyDirect`, so the typed handle keeps its direct path. Destroying a none handle, or one that is not alive, throws `InvalidEntityException`; invalid destroys are never ignored. The destroy runs the entity's destructors while it is alive, then resets its components and tags, clears its alive bit, sets its generation to 0 and frees the slot. An archetype without destructor components skips the destructor machinery.

## Tags

A tag is a struct without instance fields marked `[Tag]`. Each entity has an on/off bit for each tag its archetype declares. Setting or clearing it never changes the archetype. Declaration and membership are in [schema.md](schema.md).

- Each archetype has one bit array per tag and one alive array. Slot `s` is bit `s % 64` of word `s / 64` (`StarEcs/Ecs/TagStorage.cs`, `TagBits`).
- The word count is the capacity in words rounded up to a multiple of 4, so a 256-slot vector load never runs past the array.
- The bit arrays grow with the generation array and are released with the world. A destroyed slot's bit is cleared in every tag array.
- Tag ids are dense from 0 per archetype, in ordinal order of the tags' full names (`Tag<TArchetype, TTag>.Id`). There is no limit on the number of tags.

The access members are on `IEntity`, so every handle has them.

- `HasTag<T>()` is a volatile read of the bit.
- `SetTag<T>()` and `ClearTag<T>()` are `Interlocked.Or` and `Interlocked.And` on the word. Sixty-four neighbouring entities share a word, so jobs may change tags of the same or neighbouring entities concurrently, at the cost of contention on that word. These atomic operations are the only concurrent tag writes.
- Every tag access is bounds-checked, unlike typed component access. None of them checks liveness.
- A none handle throws. The typed handle's membership is proven by the analyzer (`SECS015`). The world and plain handles throw `InvalidOperationException` when the archetype lacks the tag.
- `ArchetypeHasTag<T>()` asks whether the archetype declares the tag. It needs no proof, and a type that is no tag answers false.

Tags must not be read or written while their archetype spawns, destroys, grows, replays or clears. Growth copies the bit arrays, so a write to the old array is lost. Tags have no data, no initial values and no destructors. Query filters on tags are in [queries.md](queries.md).

```csharp
[Tag] public struct Dead;

[WithComponent(typeof(Position)), WithTag(typeof(Dead))]
public partial struct Ship : IArchetype;

entity.SetTag<Dead>();
bool dead = entity.HasTag<Dead>();
```

## Spawn hooks

Code runs when an entity is committed, in two phases. Both component types and archetypes can take part:

| Phase | Component | Columnar component | Archetype |
|---|---|---|---|
| Validate | `IComponentValidator<TSelf>` | `IColumnarValidator<TReadOnlyRef>` | `IArchetypeValidator<TSelf>` |
| OnSpawned | `IComponentSpawned<TSelf>` | `IColumnarSpawned<TReadOnlyRef>` | `IArchetypeSpawned<TSelf>` |

```csharp
static abstract void Validate<TWorld>(in TSelf component, ReadOnlyEntity<TWorld> entity, ValidationContext context) where TWorld : struct, IWorld;
static abstract void OnSpawned<TWorld>(in TSelf component, Entity<TWorld> entity) where TWorld : struct, IWorld;

// On an archetype:
static abstract void Validate<TWorld>(ReadOnlyEntity<TWorld, TSelf> entity, ValidationContext context) where TWorld : struct, IWorld;
static abstract void OnSpawned<TWorld>(Entity<TWorld, TSelf> entity) where TWorld : struct, IWorld;
```

The members are static, and the component arrives as `in` (a columnar component as its generated `ReadOnlyRef` view), so a hook cannot write its own component. The world is a type argument because component types are shared by every world. An archetype's hooks take the typed handle or view, so their component access is proven by the analyzer, as on any typed handle.

**Validate** runs first. It decides whether the entity may exist.

- It receives a `ReadOnlyEntity`, a `ref struct` view with `Has<T>()`, `Read<T>()` and `HasTag<T>()` and nothing that writes. The compiler therefore keeps validators read-only, and none can keep the view.
- A problem is reported with `context.Fail(message)`. Every validator of the entity runs, even after a failure, so one exception lists every problem. A default `ValidationContext` throws.
- A failure is an expected outcome of a direct commit: the reservation is aborted and `Commit` throws `SpawnValidationException`. Its `Failures` list gives each failure's archetype, the component or archetype whose validator reported it, and the message.
- A validator that throws, rather than calling `Fail`, has a bug. Its exception propagates from `Commit` with the reservation still open, and the reservation's `Dispose` aborts it.

**OnSpawned** runs once the entity is alive and every validator has passed. It is for effects outside the entity, such as registering it with a tracker or recording into a mutation buffer.

- It receives the live handle, so it can store it. It must not write the entity's components or tags. That rule is documented rather than enforced, because a tracker needs the real handle.
- Hooks read the entity but do not change it, so their order does not matter, and StarEcs leaves it unspecified. Every validator runs before any `OnSpawned`.
- An exception from `OnSpawned` is fatal, as from a destructor. The world faults and the exception propagates; the entity stays alive and the remaining hooks do not run. Expected failures belong in `Validate`.

While a world's spawn hooks run, a direct reserve, commit, destroy or replay in that world, and its disposal, throw `InvalidOperationException`, as they do while its destructors run. A hook records into a mutation buffer instead. Other worlds are unaffected.

Rules checked at `Initialize`:

- A hook interface's `TSelf` names the implementing type itself.
- A columnar component implements the columnar forms, taking its own `ReadOnlyRef`, and a struct-layout component implements the struct forms.
- The archetype forms are implemented only by archetypes.
- Tags and groups implement no hook form, since neither is a component or an archetype.

A mod can add a component hook to its own components, including components it adds to another assembly's archetype with `[PartOf]`. An archetype's own hooks are declared on its struct, so a mod cannot add archetype hooks to an archetype it does not own.

Each hook has an invoker in the archetype's storage, as a destructor does: one virtual call per hook per committed entity, with no copy or boxing. An archetype without hooks skips the hook machinery, so its commit costs what a spawn did before hooks existed.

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

## Component destructors

A component implementing `IComponentDestructor` runs code when an entity holding it is destroyed:

```csharp
void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld;
```

- Destructors run on a direct destroy, on a replayed destroy, and when a world that is not faulted is disposed (`StarEcs/Ecs/ComponentDestructor.cs`, `StarEcs/Ecs/Destruction.cs`).
- The entity is still alive while they run. Its components can be read and written, and its slot is reset and freed afterwards. The order of one entity's destructors is unspecified.
- The world is a type argument because component types are shared by every world.
- Each destructor component has a `DestructorInvoker<TWorld>` in the archetype's storage. It makes a constrained call on the stored element, so the component is neither copied nor boxed. Each destructor component of a destroyed entity costs one virtual call.
- A columnar component implements `IColumnarDestructor<TRef>`, a static abstract `OnDestroy` that takes its generated `Ref` view (see [storage.md](storage.md)).

`DestroyContext<TWorld>` is a `ref struct`, and it is how a destructor affects other entities.

- `Destroy<TEntity>(in TEntity)` queues a destroy of a handle bound to the world. A plain `Entity` is narrowed first with `As<TWorld>()`, which yields none for none.
- Queued entities are destroyed first in, first out, before the operation that ran the destructor returns (`Destruction<TWorld>.Drain`). There is no recursion.
- Queuing a dead entity, an entity already queued or destroyed by this operation, or the entity being destroyed does nothing. A `Seen` set makes each entity queue once.
- A default context throws. Only the context a destructor receives can queue.

A destructor may read and write live entities, queue destroys and record into mutation buffers. It may not reserve, commit, destroy or replay directly in its own world, or dispose that world. Those calls throw `InvalidOperationException` through the world's guard, `WorldGuard<TWorld>`, because the world is mid-change. Other worlds are unaffected.

A component is shared by every world, so one that holds another entity's handle stores a plain `Entity` and narrows it in the destructor:

```csharp
[Component]
public struct TrailLink : IComponentDestructor
{
    public Entity Trail;

    public readonly void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld =>
        context.Destroy(Trail.As<TWorld>());
}
```

An exception from a destructor faults the world and propagates, whatever ran it. The destroy that ran it stops there: the entity's other destructors, the slot's release and any queued destroys do not run, and the guard is not lifted, because the world is faulted and nothing will use it again. During world disposal the exception also stops the remaining destructors; the world is then released as a faulted world, and disposal throws it.

## Direct and buffered mutation

**Direct** mutation applies at once and takes the structural path above. Callers coordinate it with queries and other mutations of the same archetype. The core API has no bulk direct scope; buffered replay is the bulk path.

**Buffered** mutation records a command and changes nothing until replay. A `MutationCommand` is a small value struct holding an operation, an archetype id, a slot, a generation, a pending id and, for a spawn, the location of its staged values. No delegates, boxing or per-command allocation are involved (`StarEcs/Ecs/MutationBuffer.cs`).

- Each world owns a default buffer. `Ecs.SpawnBuffered<TWorld, TArchetype>()`, `Ecs.DestroyBuffered(entity)` and `Ecs.Replay<TWorld>()` operate on it.
- `Ecs.CreateBuffer<TWorld>()` creates an explicit `MutationBuffer<TWorld>`, registered with the world. It has `Spawn<TArchetype>()`, `Destroy<TEntity>(in TEntity)` for a handle of its world, `Replay()` and `Dispose()`.
- Commands are immutable once recorded. There is no cancel, edit or clear.

### Buffered spawns

A buffered spawn has the same three steps as a direct one, but its writes are recorded and land at replay:

```csharp
using var reservation = buffer.Spawn<Ship>();
reservation.Set(new Fuel { Value = 100 });
reservation.SetTag<Docked>();
reservation.Commit(out PendingEntity<MainWorld, Ship> pending);
```

`Spawn<TArchetype>()` returns a `BufferedSpawn<TWorld, TArchetype>`, a `ref struct` (`StarEcs/Ecs/BufferedSpawn.cs`). It reserves no slot, because a slot can only be taken during a structural operation, and recording runs on any thread.

- `Set<T>(in T)` stages a component value, and `SetTag<T>()` stages a tag. There is no `Get`, because no slot exists to return a reference into. A component set twice keeps its last value. Membership is proven by the analyzer, as on the typed handle.
- Values are staged per thread, per buffer slot and per component type, in typed storage, so a component holding managed references is staged as it is, with no boxing and no per-value allocation. Staged storage is reused after replay, as command chunks are.
- `Commit()` records an untracked spawn. `Commit(out PendingEntity<TWorld, TArchetype> pending)` records a tracked one.
- `Dispose()` without a commit records nothing. Values it staged are left unreferenced and dropped at the next replay. Nothing counts open buffered spawns, because a count would put shared atomic state on the lock-free recording path, and an abandoned buffered spawn changes nothing.
- The spawn's command is recorded when it opens, so it keeps its place among the thread's commands, and the commit fills it in. A replay skips a spawn that is still open, and its later `Set`, `SetTag` or `Commit` throws, because the replay took its chunk. Disposing its buffer closes the chunk the same way. Until then an open spawn counts as a command, so the buffer is not empty; a disposed one does not.
- `Commit()` and `Commit(out …)` on a spawn already committed or disposed throw `InvalidOperationException`, as do `Set` and `SetTag`.
- A staged value may hold handles to entities that already exist. It cannot refer to an entity still pending in a buffer, because that entity has no handle until replay. Entities spawned by one replay are linked afterwards, through `PendingEntity.Resolve`.

**Recording is lock-free.** `MutationCommandList` (`StarEcs/Ecs/MutationCommandList.cs`) holds commands in chunks of 2,048 commands, about 48 KB, which keeps each chunk off the large object heap. A buffer takes one of eight slots at creation, and each thread keeps one open chunk per slot, so a thread can record into up to eight buffers without starting a chunk at each switch. Staged values follow the same per-thread, per-slot layout. Producers share only the compare-exchange that links a chunk. A thread reuses its chunk after replay, so steady recording allocates nothing. A thread's own commands replay in the order it recorded them. Chunks replay in link order, so commands from different threads interleave by chunk.

**Replay** runs in this order:

1. It throws if a destructor or spawn hook of the same world is running, even for an empty buffer.
2. The chunks and their staged values are taken and closed. A command recorded by a destructor or hook during this replay waits for the next replay.
3. `MutationReplay.Apply` runs each command in order, growing storage as it goes. A spawn takes a slot as a direct reservation does, writes its staged values and tags, runs the archetype's validators, and makes the entity alive. A destroy checks that its entity is alive, which also catches a second destroy of one entity, runs its destructors and frees the slot.
4. After every command has applied, the `OnSpawned` hooks of the spawned entities run, in command order. Destroys queued by destructors run next. Tracked spawns are published last.

Any failure in step 3 or 4 faults the world, and the replay throws it partly applied; its chunks and staged values are dropped. That covers a buffered destroy of an entity that is not alive and a buffered spawn that fails validation, which throws `SpawnValidationException`. There is no check of the whole command set before applying, and no put-back for a retry: an invalid command is a bug, it cannot be cancelled, and a retry would fail the same way. Capacity is not prepared before replay.

Explicit buffers dispose once. An empty buffer releases its chunks, with any values abandoned spawns staged, and unregisters itself. Disposing a buffer that still holds commands throws and discards nothing; it closes its chunks, so a buffered spawn still open in it throws on its next use.

### Buffered entity handles

A buffered spawn is committed in one of two forms.

- `Commit()` is untracked and the default. It allocates no pending id and no result entry.
- `Commit(out PendingEntity<TWorld, TArchetype> pending)` is tracked. `PendingEntity` is a read-only struct holding a pending id. `Resolve()` returns the spawned `Entity<TWorld, TArchetype>`. It throws if the buffer has not replayed successfully, and throws again on a second resolve, because resolution consumes the result.

Pending ids are unique across a world's lifetimes. Each thread reserves a block of 256 from the world's shared counter, so a tracked spawn takes neither the world lock nor the counter on the hot path. Unused ids in a block are skipped. After replay applies every command, staged results are published under one lock. Unresolved results are cleared at world disposal.

A pending entity cannot be a destroy target, and no overload accepts one. A buffered destroy takes only an existing live handle; one that is not alive when its replay reaches it faults the world.

## Caller-managed synchronization

StarEcs has no runtime permission system and no conflict detection for queries, components, archetypes or buffers.

- Callers coordinate overlapping reads and writes of the same components. Bare `Get`, `Set` and `Read`, and query callbacks, depend on that coordination.
- Callers exclude conflicting access while an archetype reserves, commits, aborts, destroys, grows, replays or clears. Completing its queries before a structural change is the usual ordering.
- Writing an open reservation's slot does not conflict with a query over its archetype, because queries visit only alive slots and vectorized callbacks write only matched lanes. The reservation's writes still need exclusion from structural changes of the archetype, because growth replaces its arrays.
- A replay requires exclusion of conflicting access to every archetype it touches, for its whole duration. Overlapping replays are ordered by the caller. Replays of buffers with disjoint archetype sets may run concurrently.
- Concurrent buffer appends are supported. Parallel producers submit independent mutations: they do not target the same existing entity and do not depend on another buffered command's result.
- Replay and buffer or world disposal require the caller to exclude overlapping buffer operations. Nothing enforces this.
- Bare component access checks neither liveness, world activity nor membership at runtime. The analyzer guards the typed handle, and running consumers with analyzers disabled is unsupported.

StarEcs does check world activity and faults, handle validity on a direct destroy and during replay, the destructor and spawn hook guard, reuse of a closed reservation, pending receipt use, disposal with pending commands and disposal with open reservations.

## Rules and invariants

- Generation 0 means none. Liveness is a generation compare. Never reuse a retired slot.
- Destroy resets components and tags, clears the alive bit and advances the generation together. An abort resets components and tags and advances the generation together. A free slot is always default, which a reservation relies on.
- A reserved slot is not alive: its alive bit is clear and its generation is 0 until commit. Only a commit makes it alive, and only after every validator has passed.
- Every validator of an entity runs before any `OnSpawned` hook. Hooks do not write the entity, so their order is unspecified and does not matter.
- Disposing a world with an open direct reservation faults it; the world is still released.
- After a fatal error the world is faulted. StarEcs never repairs it: every later checked operation throws, and only disposal remains.
- Bit-array word counts are multiples of 4, so 256-slot vector loads stay in bounds.
- Concurrent tag writes use atomic `Or` and `And`. Structural paths use unsynchronized bit operations, which the caller's exclusion makes safe.
- A destructor runs while its entity is alive, and queued destroys drain before the outer operation returns. A destructor may not start a direct structural change in its own world.
- Buffer commands are immutable. A replay applies them in order, and any failure while applying faults the world.
- Typed `Get` and `Set` are unchecked and safe only because the analyzer proves membership.
- Destroys go through the handle's own path (`IEntity.DestroyDirect`, `DestroyBuffered`). Do not bypass them with direct array writes.

## Code map

- `StarEcs/Ecs/IEntity.cs`: `IEntity`, `IEntity<TWorld>`, `EntityHandle`.
- `StarEcs/Ecs/Entity.cs`: `Entity`, `Entity<TWorld>`, `Entity<TWorld, TArchetype>`, `EntityStorage<TWorld, TArchetype>`.
- `StarEcs/Ecs/Ecs.cs`: `Ecs` static API (spawn, destroy, buffered forms, `CreateBuffer`), world disposal failures.
- `StarEcs/Ecs/SpawnReservation.cs`: `SpawnReservation<TWorld, TArchetype>`, reserve, commit and abort.
- `StarEcs/Ecs/BufferedSpawn.cs`: `BufferedSpawn<TWorld, TArchetype>` and value staging.
- `StarEcs/Ecs/SpawnHooks.cs`: the validator and spawned interfaces, `ReadOnlyEntity<TWorld>`, `ReadOnlyEntity<TWorld, TArchetype>`, `ValidationContext`, `SpawnValidationFailure`, `SpawnValidationException`, the hook invokers and `SpawnHookLayout`.
- `StarEcs/Ecs/WorldGuard.cs`: `WorldGuard<TWorld>`, which makes direct structural changes and disposal throw while a world's destructors, hooks or replay run.
- `StarEcs/Ecs/Storage.cs`: `ArchetypeState`, `ArchetypeStorage`, `DirectStorage`, `UntypedStorage`, `ArchetypeTable`, slot allocation and growth.
- `StarEcs/Ecs/TagStorage.cs`: `TagBits`, `TagStorage`.
- `StarEcs/Ecs/Tag.cs`: `Tag<TArchetype, TTag>`.
- `StarEcs/Ecs/ComponentDestructor.cs`: `IComponentDestructor`, `IColumnarDestructor<TRef>`, `DestroyContext<TWorld>`.
- `StarEcs/Ecs/Destruction.cs`: `DestructorInvoker`, `Destruction<TWorld>`.
- `StarEcs/Ecs/MutationBuffer.cs`: `MutationBuffer<TWorld>`, `PendingEntity`, `MutationCommand`, `MutationReplay`.
- `StarEcs/Ecs/MutationCommandList.cs`: `MutationCommandList`, `CommandChunk`.

## Testing

- `StarEcs.Tests/Ecs/EntityTest.cs`, `EntityFamilyTest*.cs`: narrowing, none behaviour, equality and tag access on each handle.
- `StarEcs.Tests/Ecs/TagTest.cs`, `TagStorageTest.cs`: tag ids, bit-array sizing, growth and reset on destroy.
- `StarEcs.Tests/Ecs/ColumnarDestructorTest.cs`, `DestroyContextTest.cs`: destructor order, queued destroys and disposal.
- `StarEcs.Tests/Ecs/SpawnReservationTest.cs`: reserve, write, commit and abort; slot reuse and generations after an abort; nested reservations; closed-reservation misuse; disposal with an open reservation.
- `StarEcs.Tests/Ecs/SpawnHooksTest.cs`, `ColumnarSpawnHooksTest.cs`: validator and `OnSpawned` invocation for components, columnar components and archetypes; failure collection; the guard; hooks on direct and replayed spawns; a replayed spawn failing validation and an `OnSpawned` exception faulting the world.
- `StarEcs.Tests/Ecs/BufferedSpawnTest.cs`: staged values (managed included), tags, last-write-wins, abandoned buffered spawns, spawns left open across a replay or a buffer disposal, parallel staging and release of staged values at replay and at buffer disposal.
- `StarEcs.Tests/Ecs/EcsTest.Buffered.cs`, `MutationBuffer*Tests.cs`, `MutationCommandLayoutTests.cs`: replay order and failures, receipts, buffer lifecycle and command layout.
- `StarEcs.Tests/Ecs/WorldFaultTest.cs`: the fault exception and its inner error on each kind of checked operation, no-op aborts on a faulted world, faulted disposal and recreating the marker. Each fault source is tested where it arises: jobs in `JobHandleTests.cs`, destructors in `WorldLifetimeTest.cs`, hooks in `SpawnHooksTest.cs`, replays in `MutationBuffer*Tests.cs`.
- `StarEcs.Tests/Ecs/WorldEntityTest.cs`, `WorldLifetimeTest.cs`: handles across world lifetimes.
