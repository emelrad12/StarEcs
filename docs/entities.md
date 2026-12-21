# Entities

An entity is one slot in one archetype's storage in one world, named by a handle that carries the slot and a generation. This document covers the handle types, liveness, spawning and destroying, tags, component destructors, the two mutation modes, and the synchronization rules callers keep. Archetypes and world markers are in [schema.md](schema.md). The arrays behind slots are in [storage.md](storage.md). Queries are in [queries.md](queries.md). Job scheduling is in [scheduler.md](scheduler.md), and stage and tick ordering is in [updates.md](updates.md).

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

- A fresh slot starts at generation 1. Destroying an entity sets the slot's generation to 0 and pushes the slot onto the free stack with its next generation. The next spawn into that slot uses that generation.
- If the next generation would wrap to 0, the slot is retired permanently. Its history records `uint.MaxValue`, so no handle can alias a reused slot. Direct spawn and replay both skip retired slots.
- Generation history survives world disposal. A recreated world continues each slot from its last generation, so a handle from an earlier lifetime is stale.
- `IsAlive` is a point-in-time answer. A structural change on another thread can change it right after the check. Callers that need liveness across a job exclude structural changes themselves.
- On the world and typed handles, `IsAlive` throws if the world is not active. The plain handle dispatches on its world id.

A plain `Entity` is meaningful for one program lifetime, because world and archetype ids are assigned by `Ecs.Initialize`. Handles have no serialization support.

## Spawning and destroying directly

`Ecs.Spawn<TWorld, TArchetype>()` returns an `Entity<TWorld, TArchetype>` (`DirectStorage<TWorld, TArchetype>.Spawn`, `StarEcs/Ecs/Storage.cs`). It throws if the world is not active or a destructor of the same world is running. The entity has default components and every tag clear. Fresh array elements are already default, and a reused slot was reset when its previous entity was destroyed, so spawn does not clear it again. The slot's alive bit is set. A free slot is taken first, last in first out; otherwise the used length advances and the arrays grow.

Growth allocates every array of the archetype before publishing any of them: generations, each component array, the alive and zero words, and each tag's bits. A failed allocation therefore publishes nothing. Capacities are powers of two from 256 (`StorageArrays.MinimumCapacity`), so every capacity is a multiple of the largest vector size.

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

## Component destructors

A component implementing `IComponentDestructor` runs code when an entity holding it is destroyed:

```csharp
void OnDestroy<TWorld>(Entity<TWorld> entity, DestroyContext<TWorld> context) where TWorld : struct, IWorld;
```

- Destructors run on a direct destroy, on a replayed destroy, and on world disposal (`StarEcs/Ecs/ComponentDestructor.cs`, `StarEcs/Ecs/Destruction.cs`).
- The entity is still alive while they run. Its components can be read and written, and its slot is reset and freed afterwards. The order of one entity's destructors is unspecified.
- The world is a type argument because component types are shared by every world.
- Each destructor component has a `DestructorInvoker<TWorld>` in the archetype's storage. It makes a constrained call on the stored element, so the component is neither copied nor boxed. Each destructor component of a destroyed entity costs one virtual call.
- A columnar component implements `IColumnarDestructor<TRef>`, a static abstract `OnDestroy` that takes its generated `Ref` view (see [storage.md](storage.md)).

`DestroyContext<TWorld>` is a `ref struct`, and it is how a destructor affects other entities.

- `Destroy<TEntity>(in TEntity)` queues a destroy of a handle bound to the world. A plain `Entity` is narrowed first with `As<TWorld>()`, which yields none for none.
- Queued entities are destroyed first in, first out, before the operation that ran the destructor returns (`Destruction<TWorld>.Drain`). There is no recursion.
- Queuing a dead entity, an entity already queued or destroyed by this operation, or the entity being destroyed does nothing. A `Seen` set makes each entity queue once.
- A default context throws. Only the context a destructor receives can queue.

A destructor may read and write live entities, queue destroys and record into mutation buffers. It may not spawn, destroy or replay directly in its own world, or dispose that world. Those calls throw `InvalidOperationException` through `Destruction<TWorld>.ThrowIfRunning`, because the world is mid-change. Other worlds are unaffected.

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

Failures differ by path. An exception from a destructor during a direct destroy or a replay propagates; the world's state is then unspecified, so it is fatal. During world disposal every remaining destructor still runs, and their exceptions are collected. After storage is released, one exception is rethrown as itself, and several (or any combined with job failures) are rethrown as one `AggregateException` (`ThrowDisposalFailures`, `StarEcs/Ecs/Ecs.cs`).

## Direct and buffered mutation

**Direct** mutation applies at once and takes the structural path above. Callers coordinate it with queries and other mutations of the same archetype. The core API has no bulk direct scope; buffered replay is the bulk path.

**Buffered** mutation records a command and changes nothing until replay. A `MutationCommand` is a small value struct holding an operation, an archetype id, a slot, a generation and a pending id. No delegates, boxing or per-command allocation are involved (`StarEcs/Ecs/MutationBuffer.cs`).

- Each world owns a default buffer. `Ecs.SpawnBuffered<TWorld, TArchetype>()`, `Ecs.DestroyBuffered(entity)` and `Ecs.Replay<TWorld>()` operate on it.
- `Ecs.CreateBuffer<TWorld>()` creates an explicit `MutationBuffer<TWorld>`, registered with the world. It has `Spawn<TArchetype>()`, `Destroy<TEntity>(in TEntity)` for a handle of its world, `Replay()` and `Dispose()`.
- Commands are immutable once recorded. There is no cancel, edit or clear.

**Recording is lock-free.** `MutationCommandList` (`StarEcs/Ecs/MutationCommandList.cs`) holds commands in chunks of 2,048 commands, about 48 KB, which keeps each chunk off the large object heap. A buffer takes one of eight slots at creation, and each thread keeps one open chunk per slot, so a thread can record into up to eight buffers without starting a chunk at each switch. Producers share only the compare-exchange that links a chunk. A thread reuses its chunk after replay, so steady recording allocates nothing. A thread's own commands replay in the order it recorded them. Chunks replay in link order, so commands from different threads interleave by chunk.

**Replay** runs in this order:

1. It throws if a destructor of the same world is running, even for an empty buffer.
2. The chunks are taken and closed. A command recorded by a destructor during this replay waits for the next replay.
3. `MutationReplay.Validate` checks the whole command set first. Each destroy must name an entity that is alive and not already destroyed by this replay. An invalid destroy fails the whole replay, applies nothing and puts the chunks back, so the caller can retry.
4. `MutationReplay.Apply` runs each command in order through the direct spawn and destroy paths, growing storage as it goes. A destroy runs its destructors just before freeing the slot.
5. Destroys queued by destructors run after every command has applied. Tracked spawns are published then.

A failure in step 4 is fatal: the replay is partly applied and its chunks are dropped. Capacity is not prepared before replay.

Explicit buffers dispose once. An empty buffer unregisters itself. Disposing a buffer that still holds commands throws and discards nothing. Buffered spawns create only default components; initial values come from later code or tracked receipts.

### Buffered entity handles

Buffered spawn has two forms.

- `Spawn<TArchetype>()` is untracked and the default. It allocates no pending id and no result entry.
- `Spawn<TArchetype>(out PendingEntity<TWorld, TArchetype> pending)` is tracked. `PendingEntity` is a read-only struct holding a pending id. `Resolve()` returns the spawned `Entity<TWorld, TArchetype>`. It throws if the buffer has not replayed successfully, and throws again on a second resolve, because resolution consumes the result.

Pending ids are unique across a world's lifetimes. Each thread reserves a block of 256 from the world's shared counter, so a tracked spawn takes neither the world lock nor the counter on the hot path. Unused ids in a block are skipped. After replay applies every command, staged results are published under one lock. Unresolved results are cleared at world disposal.

A pending entity cannot be a destroy target, and no overload accepts one. A buffered destroy takes only an existing live handle, and an invalid one fails the replay.

## Caller-managed synchronization

StarEcs has no runtime permission system and no conflict detection for queries, components, archetypes or buffers.

- Callers coordinate overlapping reads and writes of the same components. Bare `Get`, `Set` and `Read`, and query callbacks, depend on that coordination.
- Callers exclude conflicting access while an archetype spawns, destroys, grows, replays or clears. Completing its queries before a structural change is the usual ordering.
- A replay requires exclusion of conflicting access to every archetype it touches, for its whole duration. Overlapping replays are ordered by the caller. Replays of buffers with disjoint archetype sets may run concurrently.
- Concurrent buffer appends are supported. Parallel producers submit independent mutations: they do not target the same existing entity and do not depend on another buffered command's result.
- Replay and buffer or world disposal require the caller to exclude overlapping buffer operations. Nothing enforces this.
- Bare component access checks neither liveness, world activity nor membership at runtime. The analyzer guards the typed handle, and running consumers with analyzers disabled is unsupported.

StarEcs does check world activity, handle validity on destroy, replay validation, the destructor guard, pending receipt use and disposal with pending commands.

## Rules and invariants

- Generation 0 means none. Liveness is a generation compare. Never reuse a retired slot.
- Destroy resets components and tags, clears the alive bit and advances the generation together. A free slot is always default, which spawn relies on.
- Bit-array word counts are multiples of 4, so 256-slot vector loads stay in bounds.
- Concurrent tag writes use atomic `Or` and `And`. Structural paths use unsynchronized bit operations, which the caller's exclusion makes safe.
- A destructor runs while its entity is alive, and queued destroys drain before the outer operation returns. A destructor may not start a direct structural change in its own world.
- Buffer commands are immutable, and a replay validates every command before applying any.
- Typed `Get` and `Set` are unchecked and safe only because the analyzer proves membership.
- Destroys go through the handle's own path (`IEntity.DestroyDirect`, `DestroyBuffered`). Do not bypass them with direct array writes.

## Code map

- `StarEcs/Ecs/IEntity.cs`: `IEntity`, `IEntity<TWorld>`, `EntityHandle`.
- `StarEcs/Ecs/Entity.cs`: `Entity`, `Entity<TWorld>`, `Entity<TWorld, TArchetype>`, `EntityStorage<TWorld, TArchetype>`.
- `StarEcs/Ecs/Ecs.cs`: `Ecs` static API (spawn, destroy, buffered forms, `CreateBuffer`), world disposal failures.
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
- `StarEcs.Tests/Ecs/EcsTest.Buffered.cs`, `MutationBuffer*Tests.cs`, `MutationCommandLayoutTests.cs`: replay validation, receipts, buffer lifecycle and command layout.
- `StarEcs.Tests/Ecs/WorldEntityTest.cs`, `WorldLifetimeTest.cs`: handles across world lifetimes.
