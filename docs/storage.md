# Storage

Storage holds the component values, slot generations and tag bits of every entity in one world. Each archetype is one logical table, stored as several plain arrays, and the arrays are reached through closed generic static fields rather than through lookups. This document owns the layout and the access paths. Schema rules that decide what a table contains are in [schema.md](schema.md). Handle validation, tags and mutation are in [entities.md](entities.md), and the query walk over the slots is in [queries.md](queries.md).

## Archetype storage layout

- Storage is chunkless. Each archetype in each world is one table with two counters: `ActiveCount`, the number of live entities, and `UsedLength`, one past the highest slot ever allocated in normal operation. An open reservation's slot is within `UsedLength` but not counted in `ActiveCount`. `UsedLength` does not shrink after destruction.
- A struct-layout component has one contiguous, strongly typed array, `T[]`, per component type. The table holds one array per component rather than one array of rows, because the CLR must know the exact type and location of managed references, and a raw heterogeneous allocation cannot represent them safely.
- Entity slot `i` is conceptually `ComponentA[i]`, `ComponentB[i]` and so on. All arrays of an archetype share the same indices and the same capacity. Destroying an entity never moves another entity's values.
- The generation array holds one `uint` per slot. Generation `0` means the slot is vacant. A nonzero value is the live generation. A slot's first live generation is `1`.
- Bit arrays hold one bit per slot in `ulong` words: one alive array, one array per tag declared on the archetype, and one all-zero array used for excluded tags the archetype lacks. Slot `s` is bit `s % 64` of word `s / 64`. Every bit array's word count is the capacity in words rounded up to a multiple of 4, so 256-slot AVX2 loads never pass the end. Bits at or past `UsedLength` are always zero.
- A destroyed slot is recorded on a free-slot stack as `(slot, nextGeneration)`. The stack entry keeps the generation the slot will get next, because the live generation array holds zero for vacant slots.

### Spawn and destroy

- Reserving a slot pops the free-slot stack first (LIFO) and keeps that slot's stored next generation in the reservation. Only when the stack is empty does it extend `UsedLength` and grow capacity if needed. The generation array keeps 0 and the alive bit stays clear while the slot is reserved, so a reserved slot looks vacant to queries and liveness checks. A parallel array, `Reserved`, holds the generation each open direct reservation will commit, or 0, which is how a commit or abort tells an open reservation from a closed one; each archetype also counts its open reservations for world disposal. A replayed spawn takes its slot the same way but needs no `Reserved` entry, because it commits within the replay.
- Committing writes the reserved generation, sets the alive bit and increments `ActiveCount`.
- Aborting resets every component element and tag bit of the slot to default and pushes `(slot, reservedGeneration + 1)`, so the reserved generation is spent. If that would wrap to zero, the slot is retired instead.
- A fresh slot's generation is its history plus one. If that wraps to zero, the slot is retired and skipped. Retirement is what keeps a stale handle from ever matching a later occupant.
- Destroying an entity resets every component element of its slot to `default`, clears its alive bit, writes zero to its generation, and pushes `(slot, nextGeneration)`. If `nextGeneration` would wrap to zero, the slot is not pushed, so it is retired.
- Reset happens at destroy and abort, not at reserve. A freed slot is already default when it is reused, and a new slot is default because nothing has written to it.

LIFO reuse keeps ordinary fragmentation low. The cost of a large permanent population collapse is that queries scan vacant slots up to `UsedLength`; this is accepted.

### Generation history

`ArchetypeState<TWorld, TArchetype>.GenerationHistory` keeps each slot's last generation across disposal, at four bytes per slot up to the greatest used length. A world recreated from the same marker continues each slot's generation sequence instead of restarting at `1`, so handles from the earlier lifetime never validate against the new one. Retired slots keep the `uint.MaxValue` marker in the history and stay retired.

### Capacity

- An archetype starts at zero capacity. No component array is allocated until one entity slot is requested, so an unused archetype holds no allocation in any world.
- On first use, the required slot count is rounded up to a power of two, with a minimum of 256 (`StorageArrays.MinimumCapacity`). Later growth rounds the required count to the next power of two. Every capacity is therefore a multiple of 256, so a vectorized query's pieces and the 256-slot bit-array blocks never run past the arrays.
- Capacity is derived from the generation array's `Length`. There is no separate `Capacity` field and no public API that reserves capacity.
- Growth replaces every array of the archetype, one at a time. A caller must exclude every access to that archetype while growth runs, which is why structural operations are the caller's to schedule (see [entities.md](entities.md)). An exception partway, such as running out of memory, leaves the arrays inconsistent and faults the world; growth does not stage arrays to stay all-or-nothing, because a world in that state is not used again.

## Static storage topology

Hot-path state lives in closed generic static classes, one set per world marker and archetype. There is no world instance field and no runtime registry on the hot path.

| Class | Holds |
|---|---|
| `WorldState<TWorld>` | Lifetime flags, the world's `JobGroup`, the default mutation buffer, the set of explicit buffers, the per-world archetype storages, and resolved pending results. |
| `ArchetypeState<TWorld, TArchetype>` | `ActiveCount`, `UsedLength`, `Generations`, `GenerationHistory`, the free-slot stack, `AliveWords` and `ZeroWords`. |
| `ComponentArray<TWorld, TArchetype, TComponent>` | The `TComponent[]` of a struct-layout component. `GetUnchecked(slot)` returns a ref into it with no bounds check. |
| `ComponentColumns<TWorld, TArchetype, TComponent>` | The `ColumnSet` of a columnar component. |
| `TagArray<TWorld, TArchetype, TTag>` | The bit words of one tag, or null while the archetype lacks the tag. |
| `ArchetypeStorage<TWorld, TArchetype>` | The archetype's structural operations: growth, slot reset, clearing, spawn and destroy, and buffered dispatch. |

A distinct world marker produces a distinct set of these statics. Parallel test worlds are therefore isolated, and generated code addresses the arrays directly without a world lookup. A world that is not in use holds no arrays.

### Building storage

When a world is created, `WorldState<TWorld>.Create` builds one `ArchetypeStorage` per schema archetype and one `ComponentStorage` per component of that archetype. These are closed generic instances created once by reflection, so a mod's archetypes and components take the same path as the game's. Structural operations cost one virtual call per component. Generated queries and bare `Get<TComponent>()` on typed handles bypass the storage objects and address the closed arrays directly.

### Cross-archetype tables

Code that addresses an entity by runtime ids needs to find an archetype's current array for a component. Two tables provide that:

- Each world keeps one `ArchetypeTable<TWorld, TMember, TEntry>` per component, indexed by runtime archetype id. Storage updates the entry wherever it publishes a grown array.
- A second table, `ArchetypeTable<TMember, TEntry>`, spans all worlds and is indexed by world id and archetype id. The plain `Entity` handle uses it, so the plain handle reads one more array than the world handle.

The world registry is a separate lifecycle structure indexed by world id. The plain handle uses it for liveness checks and destroys. Creating a world registers it and disposing it unregisters it. The typed and world handles never touch the registry.

### Lifecycle

- `CreateWorld` sets the world's lifetime flag and builds its storage. Component arrays stay at zero capacity until first use.
- Disposal of a world that is not faulted first checks its buffers: one that still holds commands makes disposal throw and change nothing, because nothing has gone bad and the caller can replay first. It then completes the world's jobs, runs the destructors of every live entity (see [entities.md](entities.md)), and releases storage: component arrays, live generation arrays and free-slot arrays, and every mutation buffer's commands and staged spawn values.
- An open direct reservation, a failed job or a destructor exception met during disposal faults the world. Disposal then runs nothing further, releases the storage as for a faulted world, and throws that error.
- Disposal of a faulted world waits for its outstanding jobs and drops their failures, runs no destructors, drops buffered commands and ignores open reservations, then releases the storage. It does not throw. See [architecture.md](architecture.md).
- The generation history survives every disposal, faulted or not, so the same marker can be created again with its slot sequences intact. A slot reserved when its world was released keeps generation 0, so the history retires it.

## Columnar components

A component declared with `ComponentLayout.Columns` (see [schema.md](schema.md)) is stored as one array per field, a column, rather than as an array of structs. The point is vector access: a vectorized query reads a field as a contiguous `Vector256<T>` run, which a struct array would force to gather.

### Column arrays

- Columns are ordered by the ordinal order of the field names, and that order is the column index.
- One `ColumnSet` exists per world, archetype and columnar component. It holds the column arrays, the element at which each column starts, and the capacity. The `ColumnSet` object stays the same while the world lives. Growth publishes new arrays and starts into it, and disposal releases them.
- Every column of a `ColumnSet` holds the capacity from its start, so a column is handled like a component array of its own type.

### Placed columns

A column of a type without managed references is allocated as a pinned array (`GC.AllocateArray<T>(..., pinned: true)`), with one page of slack past its capacity. Column `k` of `n` starts at an element whose address offset in its 4 KiB page is `64 × ⌊64k / n⌋` (`ColumnPlacement.GetTarget`). The columns of one component are spread across the page on cache-line boundaries, and no two of them overlap in the low 12 address bits.

The reason is 4 KiB aliasing: a load is first checked against older stores by its low 12 address bits. Columns allocated a few dozen bytes apart in those bits made loads wait for unrelated stores. A column whose type is or contains managed references cannot be pinned, so it keeps a plain array starting at element 0 with no placement. Struct-layout component arrays are not placed.

### Columnar API

The generator adds these members to a columnar component (`Body` below is an example):

| Member | Used by | Meaning |
|---|---|---|
| `Body.Ref` | `[Query]` (write) | A `ref struct` with one `ref` field per column at the entity's slot, plus `Load()` and `Store(in Body)` for the whole value. |
| `Body.ReadOnlyRef` | `[Query]` (read) | The same with `ref readonly` fields. |
| `Body.Columns` | `[VectorizedQuery]` (write) | One `Column<T>` per field over the piece. |
| `Body.ReadOnlyColumns` | `[VectorizedQuery]` (read) | One `ReadOnlyColumn<T>` per field. |
| `Body.Of(entity)` | Bare access | The entity's `Body.Ref`, for the plain, world and typed handles. |

`Column<T>` (in `StarEcs/Ecs/Columns.cs`) has:

- `Span`: the piece's elements, `VectorSize` long, from the piece's first slot. It covers every slot of the piece, matched or not.
- `Load(index)`: a `Vector256<T>` at `index`.
- `Store(index, value)`: writes the vector. Unless the piece is full, it keeps the old element in every lane whose entity did not match, so the masked-lane rule of [queries.md](queries.md) holds without the callback's help.
- `StoreUnmasked(index, value)`: writes every lane, for a caller that knows all lanes matched.

`Load` and `Store` take an index that is a multiple of `Vector256<T>.Count` with the whole vector inside the piece. Otherwise they throw `ArgumentOutOfRangeException`. A type that `Vector256` does not support throws `NotSupportedException` when its lane count is read. `ReadOnlyColumn<T>` has `Span` and `Load` only.

Columnar components have no single element, so `Get<TComponent>()` is an error: `SECS018` when the component is known at compile time, and `InvalidOperationException` when reached generically. Whole values go through `Set<TComponent>(in value)` and `Read<TComponent>()`, which gather or scatter the columns on every handle. Query view forms are checked by `SECS019` (see [queries.md](queries.md)).

## Bare component access

Bare access reads a component through a handle without a query.

- `ref TComponent Entity<TWorld, TArchetype>.Get<TComponent>()` returns `ComponentArray<...>.GetUnchecked(slot)`. It performs no runtime validation: it does not check world lifetime, slot bounds, generation, liveness or membership. The analyzer's proof (see [schema.md](schema.md)) is the membership check, and `IsAlive` is the liveness check.
- `Entity<TWorld>.Get<TComponent>()` looks up the component array through the world's cross-archetype table, and throws `InvalidOperationException` when the archetype lacks the component or the handle is none.
- `Entity.Get<TComponent>()` does the same through the plain handle's two-dimensional table, reached through runtime dispatch on the world id.
- `Has<TComponent>()` answers membership for each handle. A type that is no component anywhere answers false.

The caller must ensure that the entity belongs to the active world, that the component belongs to its archetype, that no conflicting job is running, and that no structural operation can replace the backing arrays while the reference is in use. StarEcs checks none of these on the typed handle. Both bare access and generated queries rely on caller-managed synchronization; see [entities.md](entities.md).

A `ref` returned by `Get` is a plain managed reference into an array, so it is valid only until the array is replaced by growth or released by disposal.

## Rules and invariants

- Hot-path state stays in closed generic statics per world and archetype; no lookup, registry or world instance on the query or typed-handle path.
- Every capacity is a power of two of at least 256, and every bit array's word count is a multiple of 4, because vectorized queries and the 256-slot walk read whole blocks.
- A destroyed or aborted slot is reset to `default` at that time; a reservation relies on free slots already being default.
- A reserved slot keeps generation 0 and a clear alive bit until commit, so nothing but its reservation and the handle it exposes reaches it.
- A slot whose generation would wrap is retired for good, and generation history survives world disposal, so a stale handle never matches.
- Growth replaces every array of an archetype; callers exclude all access to it while it runs.
- Pinned, placed columns are only for unmanaged column types; managed columns keep plain arrays.

## Code map

- `StarEcs/Ecs/Storage.cs`: the storage classes, `ArchetypeStorage` operations, `StorageArrays` and the cross-archetype tables.
- `StarEcs/Ecs/Columns.cs`: `ColumnSet`, `ColumnPlacement`, `Column<T>`, `ReadOnlyColumn<T>` and `GeneratedColumns`.
- `StarEcs/Ecs/Entity.cs`: the bare access paths.

## Testing

- `StarEcs.Tests/Ecs/StorageLayoutTests.cs` and `StorageLifetimeTests.cs`: layout, capacity, reuse, retirement, disposal.
- `StarEcs.Tests/Ecs/Columnar*.cs`, `ColumnTest.cs` and `ColumnPlacementTest.cs`: columns, placement and columnar access.

## Not built yet

- Flattening nested struct fields of a columnar component into columns of their own (`[Flatten]`); a nested struct field is one column.
- `Vector128` helpers on columns; only `Vector256` loads and stores exist.
