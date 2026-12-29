# Queries

A query is a static or instance method marked `[Query]` (per entity) or `[VectorizedQuery]` (per vector of entities). The source generator (`StarEcs.Generators`) turns each one into a method on the declaring type that schedules a job over the matching archetypes' slots and returns a `JobHandle`. The analyzer (`EcsAnalyzer`) reports every invalid query, every unproven component or tag access, and the schema, spawn and manager mistakes it can see, as `SECS` diagnostics. This document covers how a query is declared, what the generator emits, the diagnostics, filters, vectorized queries, weight hints and scheduling. Schema membership is in [schema.md](schema.md). Columnar views are in [storage.md](storage.md). Entity handles and tags are in [entities.md](entities.md). Job splitting and completion are in [scheduler.md](scheduler.md).

## Declaring a query

```csharp
[Component] public struct Heat { public float Value; }
[Component] public struct Cooling { public float Rate; }

public static partial class ShipSystem
{
    [Query(typeof(Ship), Weight = JobWeightHint.Small)]
    private static void Integrate<TWorld>(ref Position position, in Velocity velocity, float dt) where TWorld : struct, IWorld =>
        position.Value += velocity.Value * dt;

    [VectorizedQuery(typeof(Ship), VectorSize = 8)]
    private static void Cool<TWorld>(QueryBatch batch, Span<Heat> heat, ReadOnlySpan<Cooling> cooling) where TWorld : struct, IWorld { /* ... */ }
}
```

The class must be `partial`, and so must every containing type. A `[Query]` callback can be `static` or an instance method of a class. An instance callback's target is retained by the generated method.

**Attribute arguments.** `[Query]` and `[VectorizedQuery]` take the archetypes to visit (`params Type[]`). With none, the query visits every archetype in the world that has all of its components and none of its `[Without]` components. With archetypes, it visits exactly those. Both attributes take `Weight` (`JobWeightHint`, default `Huge`). `[VectorizedQuery]` also requires `VectorSize`. A method may carry one of the two attributes, never both (`StarEcs/Ecs/Schema.cs`).

**Callback rules** (`QueryReader.GetQueryDeclarationViolation`). The method must be a concrete, ordinary, non-async method that returns `void`. It declares at most one type parameter, and that parameter is the world, constrained exactly to `struct, IWorld` (see [the query's world](#the-querys-world)). Its containing type is non-generic and `partial`. An instance callback must be in a class. A type cannot hold two query callbacks with the same name, because the generated members are named after the callback.

**Parameter kinds.** The reader classifies each parameter:

| Parameter | Kind | Notes |
|---|---|---|
| `in T` | Read component | `T` must be a struct marked `[Component]` and proven to belong to every named archetype |
| `ref T` | Write component | Same proof as `in T` |
| `T` by value | Uniform | Never a component. It is an argument passed to every call, stored in the job |
| `Entity<TWorld, TArchetype>` by value | Typed handle | Only with exactly one named archetype. `TWorld` is the callback's type parameter or a world |
| `Entity<TWorld>` by value | World handle | Otherwise, with the same choice of world. At most one entity parameter |
| `Span<T>` / `ReadOnlySpan<T>` | Write or read span | `[VectorizedQuery]` only. `T` is the component, with the same proof as `in T` |
| `QueryBatch`, `QueryBatch<TWorld>`, `QueryBatch<TWorld, TArchetype>` | Batch | `[VectorizedQuery]` only, exactly one, with the same choice of world |
| `Body.Ref` / `Body.ReadOnlyRef` | Columnar view | Per entity; `Columns` / `ReadOnlyColumns` for vectorized |

A component is never taken by value (SECS008). A forgotten `in` or `ref` would otherwise turn the component into a uniform, one value for every entity, and the query would compile and compute the wrong thing. To pass one component value to every call on purpose, pass its fields or a struct of the program's own. Uniforms must be storable independently of the world, so a uniform containing the callback's type parameter, a pointer, or a ref struct is rejected. A component may be bound once per query. A component excluded by `[Without]` cannot also be a queried component.

**Argument-free queries** need at least one component parameter: `in`, `ref`, a span or a columnar view. They match archetypes at runtime by those components, so a query without one would have nothing to match. `[Without]` is allowed only here.

### The query's world

A query runs in one world at a time. Its callback says which in one of two ways:

- **The handle names it.** A callback that takes an `Entity<MainWorld, Ship>`, an `Entity<MainWorld>` or the matching `QueryBatch` runs only in `MainWorld`. It declares no type parameter, and the generated method has none either: `StrandQuery()`. The callback can pass its handle to any code of that world as it is, and no call can name another world, because that does not compile.
- **The call names it.** Every other query has a generated method that is generic over the world, `MoveQuery<MainWorld>(deltaTime)`. A callback that needs handles in any world declares the parameter itself and takes an `Entity<TWorld, Ship>`. That form is for libraries, whose queries run in the worlds of the programs that use them. A callback without a handle needs no type parameter, and since nothing in it says which world it is for, each call does.

```csharp
[Query(typeof(Ship))]
private static void Strand(Entity<MainWorld, Ship> ship, in Fuel fuel) { /* ... */ }                                       // StrandQuery()

[Query(typeof(Ship))]
private static void Survey<TWorld>(Entity<TWorld, Ship> ship, in Fuel fuel) where TWorld : struct, IWorld { /* ... */ }    // SurveyQuery<MainWorld>()
```

A callback that declares the type parameter and names a world in its handle all the same is an error (SECS008). It would be generic over a world that it does not run in.

## What the generator emits

`EcsGenerator` is an `IIncrementalGenerator`. For each query it emits, in a file named after the declaring type:

- A job state struct `__StarEcs<Method>State<TWorld>`, implementing `IRangeJob` for a single archetype or `IArchetypeRangeJob` for several. It holds the target and the uniforms. It fetches the archetype's arrays when a range starts and hands them to the visitor.
- A visitor struct `__StarEcs<Method>Visitor<TWorld>`, implementing `ISlotVisitor` (per entity) or `IBatchVisitor` (vectorized). Its `VisitWord` or `Visit` method holds the callback's inlined body. The vector size is a constant of the visitor type, so the JIT compiles the loop for that size.
- For a query over several archetypes, the type lists that say which. A query that names its archetypes gets `__StarEcs<Method>StateArchetypes`. An argument-free one gets `__StarEcs<Method>StateComponents` and `__StarEcs<Method>StateWithout`, and `IfTags` and `IfNotTags` lists when it has filters.
- The public method `<Method>Query<TWorld>(uniforms...)`, which returns `JobHandle`. It is `static` when the callback is. It validates the world first. When no entity is alive in the queried archetypes it then returns `default` without scheduling. Otherwise it sizes the job and schedules it through `Ecs.ScheduleRange`, `GeneratedQuery.ScheduleNamed` or `GeneratedQuery.ScheduleMatching`; the last two make both checks themselves.

A query whose handle names its world gets the same members without the `TWorld` parameter: each closes over that world instead.

Generated names follow fixed patterns so that diagnostics and profiler labels stay stable. The job's profiler name is the declaring type's short name and the method, `Manager.Method`.

**One file per declaring type.** Each type that declares an emitted query gets its own file, named `<namespace>.<outer>+<inner>.Queries.g.cs` (`QueryFileModel`, `StarEcs.Generators/QueryModel.cs`). Hint names that differ only in case are made unique. A type's file changes only when its own queries change.

**Incremental pipeline.** The pipeline (`StarEcs.Generators/EcsGenerator.cs`) uses `ForAttributeWithMetadataName` for `[Query]` and `[VectorizedQuery]`. Each query becomes a `QueryModel` made only of strings, enums, bools and `EquatableArray` values. The models hold no `ISymbol`, `Location`, `SyntaxNode` or `Compilation`, so equal models produce equal output and Roslyn reuses the cached output. The generator emits no diagnostics. It emits only queries whose shape is valid. A query that fails only a membership proof is still emitted, and the analyzer's error fails the build.

Calling the generated method is the only public surface. The generated code is a contract with the generator, not an API for consumers to call directly.

**Walk.** The visitor reaches the walk through `GeneratedQuery.WalkSlots` (per entity) or `WalkBatches` (vectorized) (`StarEcs/Ecs/GeneratedQuery.cs`). The walk takes the archetype's alive words, the filter tags' words, and a slot range. It combines them in aligned 256-slot blocks with AVX2 (`Vector256`, `Avx2.ShiftLeftLogicalVariable`), clips the blocks at the range's edges, and skips empty blocks. `WalkSlots` gives each non-empty word to the visitor whole, and the visitor loops over the set bits with `TrailingZeroCount` and unrolls a full word. `WalkBatches` gives the visitor each piece of `VectorSize` slots that has a match, with the piece's match mask. A generation is read only when the callback takes an entity handle, so queries that do not need handles never touch the generation array.

## Analyzer diagnostics

All `SECS` diagnostics are reported by `EcsAnalyzer` (`StarEcs.Generators/EcsAnalyzer.cs`), so the generator stays incremental. Each diagnostic has severity Error and category `StarEcs.Schema`. The definitions are in `StarEcs.Generators/Diagnostics.cs`.

| ID | Title | Meaning |
|---|---|---|
| SECS005 | Component does not belong to entity archetype | A typed handle's `Get`, `Set` or `Read`, a columnar component's `Of`, or the same access through a spawn reservation, a buffered spawn or a read-only entity names a component the archetype cannot be proven to have. Also reported for a method group or a conditional access. |
| SECS006 | Invalid query callback | The method breaks a declaration rule: not void, async, generic beyond the world, non-partial container, shared name, both attributes, an argument-free query without a component, a vectorized query with no `QueryBatch` or no `VectorSize`, or a `VectorSize` that is not a power of two from 1 to 256. |
| SECS007 | Query target is not an archetype | A named target is null, not a struct, not an `IArchetype`, generic, a ref struct, or not accessible from generated code. The message says which. |
| SECS008 | Invalid query parameter | A parameter breaks a parameter rule: a component that is not a struct, is not marked `[Component]`, is taken by value or is not proven in an archetype, a `ref` or `in` uniform, a span in a per-entity query, a `QueryBatch` in a per-entity query, a columnar view passed by reference, an entity parameter that does not match the archetype count, a handle or batch that names a world in a callback generic over its world, or a uniform that cannot be stored. |
| SECS009 | Duplicate query component | The same component is bound by two parameters. |
| SECS011 | Repeated attribute type | A type appears twice in one attribute list: an archetype in `[Query]`, a `[Without]` component, or a tag across `[IfTag]` and `[IfNotTag]`. |
| SECS013 | Component group cycle | Membership cannot be proven because component groups form a cycle. The message lists the cycle. |
| SECS014 | Invalid [Without] | `[Without]` on a method that is not a query or on a query with archetypes, an empty `[Without]`, a non-struct or generic type, or a component that is also queried. |
| SECS015 | Tag does not belong to entity archetype | A typed handle's `HasTag`, `SetTag` or `ClearTag` names a tag the archetype cannot be proven to declare, or a named query's `[IfTag]`/`[IfNotTag]` tag is not declared by one of its archetypes. |
| SECS016 | Invalid tag filter | A filter has no tag, names a non-tag, or appears on a method without `[Query]` or `[VectorizedQuery]`. |
| SECS017 | Columnar component is not partial | A columnar component, or one of its containing types, is not `partial`, so its generated views cannot be emitted. |
| SECS018 | Columnar component used as a struct | A columnar component is taken as `in`, `ref`, a value, a span, or by `Get`, which has no single element to return. The message names the view to use instead. |
| SECS019 | Columnar view in the wrong query form | A `Ref` or `ReadOnlyRef` view in a vectorized query, or a `Columns` or `ReadOnlyColumns` view in a per-entity query. |
| SECS020 | Invalid schema declaration | An archetype, component, group, tag or world breaks a declaration rule: its role, its shape, what its attributes name, its columnar fields, its destructor or its spawn hooks. The rules are in [schema.md](schema.md). |
| SECS021 | Member reaches archetype more than once | A component or tag reaches one archetype by several paths. The message lists them. It is reported at the archetype, or, for an archetype of a referenced assembly, at the component, tag or group that adds the second path. |
| SECS022 | Type accessed in the wrong role | `Get`, `Set`, `Read` or `Has` with a type that is not a `[Component]`, or `HasTag`, `SetTag`, `ClearTag` or `ArchetypeHasTag` with a type that is not a `[Tag]`, on any handle. |
| SECS023 | Spawn is not committed | A direct or buffered spawn can reach the end of its method without a `Commit`. See [entities.md](entities.md). |
| SECS024 | Query handle is dropped | A statement calls a query, or another method that returns a `JobHandle`, and ignores the handle. See Scheduling below. |
| SECS025 | Direct structural change in a query callback | A `[Query]` or `[VectorizedQuery]` callback calls `Ecs.Spawn` or `Ecs.Destroy`. The buffered forms are allowed. See [entities.md](entities.md). |
| SECS026 | Invalid manager | A manager is not a concrete, non-generic class, is not marked `[IsManager]`, or has no constructor that takes one `ManagerBag`. See [updates.md](updates.md). |
| SECS027 | Invalid update method | An `[UpdatesIn]` method has the wrong shape, or names a type that is not a stage. |
| SECS028 | Undeclared manager dependency | A manager's constructor gets a manager that its `[RequiresManager]` attributes do not name. |
| SECS029 | Entity may not be alive | A handle's components or tags are used, or it is passed on, stored or returned where a living entity is promised, and nothing shows that its entity is alive. The message says why. See [entities.md](entities.md). |

`SECS010` and `SECS012` are not defined. Roslyn's release tracking lists every diagnostic in `StarEcs.Generators/AnalyzerReleases.Unshipped.md`.

A stray `[IfTag]`, `[IfNotTag]` (SECS016) or `[Without]` (SECS014) on a method that is not a query is an error rather than a silent no-op.

SECS022 leaves a generic helper's own type parameter alone, because only its callers know the type; the runtime checks the access. SECS025 looks at what is written in the callback, its lambdas and its local functions, not at the methods it calls.

Analyzers must stay enabled. Running a consumer with analyzers disabled removes every SECS error. An invalid bare `Get<T>()`, or one on an entity that is gone, would then compile and read an unchecked array. This is unsupported.

## Membership proofs

The analyzer proves that a component or tag belongs to an archetype by counting that archetype's own `[WithComponent]` and `[WithTag]` declarations, its expanded `[WithGroup]` declarations, and every `[PartOf]` that names the archetype, in the compiling assembly and in every referenced assembly that uses StarEcs. Group cycles are reported as SECS013 instead of a result. A query component that fails the proof is SECS008, and typed bare access that fails it is SECS005. The proof rules and the mod extension model are in [schema.md](schema.md). The analyzer summarizes each referenced assembly once and reuses it while that reference is unchanged (`MembershipIndex`).

## Filters and tags

`[IfTag(...)]` visits only entities whose tags are all set. `[IfNotTag(...)]` visits only entities whose tags are all clear. Both attributes take any number of tag types, and a tag may appear in one list only (SECS011).

The generated code passes each filter tag's word array to the walk. Required tags are combined with the alive words by AND, and excluded tags by AND NOT. An excluded tag that an archetype lacks reads that archetype's all-zero words, so every archetype runs the same loop shape.

- **Named archetypes.** Each named archetype must provably declare every filter tag (SECS015).
- **Argument-free queries.** An archetype that lacks an `[IfTag]` tag cannot match and is skipped. An archetype that lacks an `[IfNotTag]` tag matches, with every entity untagged.
- **Components and tags nobody has.** A `[Without]` component or a filter tag that no archetype in the schema has is not an error. No entity has it, so `[Without]` and `[IfNotTag]` exclude nothing, and `[IfTag]` matches nothing. A library's queries name the library's own components and tags, and a game need not use them all; the library needs no second form of a query for a game that leaves one out. A name that is not a component or a tag at all fails the build (SECS014, SECS016).
- **Empty filters** are SECS016.

## Vectorized queries

A `[VectorizedQuery]` callback receives one `QueryBatch` per piece of `VectorSize` entities. Its component parameters are `Span<T>` or `ReadOnlySpan<T>`, one element per entity in the piece. The callback writes only the elements whose mask bit is set, because dead slots must keep their default values and filtered-out entities must not change.

`QueryBatch` (`StarEcs/Ecs/QueryBatch.cs`) exposes:

- `FirstSlot`: the slot of the piece's first entity, where every span starts.
- `Length`: always `VectorSize`.
- `Mask`: one bit per entity. Bit `i` of word `i / 64` is set when entity `i` matched. For a piece of fewer than 64 entities the low `Length` bits of one word are used.
- `IsFull`: whether every entity matched, so whole vectors can be written without blending.
- `IsSelected(index)`: the match bit of one entity.
- `LaneMask<T>(index)`: a `Vector256<T>` of all-ones in each lane whose entity matched. `index` must be a multiple of the lane count inside the piece.

`QueryBatch<TWorld>` and `QueryBatch<TWorld, TArchetype>` add `GetEntity(index)`, which returns a world or typed handle. The generation is read from the archetype's generation array when the entity is requested. A plain `QueryBatch` has no handles. A vectorized query gets handles only through a batch parameter.

**Vector sizes.** `VectorSize` must be a power of two from 1 to 256. A piece is one aligned block, so its mask is one `Vector256` of four words. Capacity is a power of two from 256 (`StorageArrays.MinimumCapacity`), so every piece lies inside the arrays. Ranges start and end on piece boundaries, so no piece straddles a range. A piece is always full length, and slots past the used length are simply unmatched.

**Why the mask rule exists.** Writing a full vector to a lane that did not match would change a dead slot or a filtered-out entity. The rule is documented on `QueryBatch` and nothing checks it at runtime.

## Weight hints

`Weight` on `[Query]` and `[VectorizedQuery]` is a `JobWeightHint`. It names the expected single-threaded runtime of the whole query, which the scheduler uses to decide how to split the ranges. The default is `Huge`. The values are:

| Value | Expected runtime |
|---|---|
| `Tiny` | About 0.5 µs; runs on the calling thread |
| `Small` | About 8 µs |
| `Medium` | About 60 µs |
| `Large` | About 600 µs |
| `Huge` | About 5 ms or more |

A quick query should say `Tiny`. Declaring a heavy query lighter than it is causes too few ranges and poor balance. The split and the handoff costs are in [scheduler.md](scheduler.md). The generator writes the chosen value into each schedule call as a member access on `JobWeightHint`.

## Scheduling

- **Single archetype.** `Ecs.ScheduleRange` takes the archetype's index count, `ceil(UsedLength / slotsPerIndex)`, where `slotsPerIndex` is 1 for a per-entity query and `VectorSize` for a vectorized one (`GeneratedQuery.GetIndexCount`).
- **Argument-free.** `ScheduleMatching` resolves the archetypes that have every queried component, none of the `[Without]` components and the filter tags, once per world type and query, then caches the result (`QueryArchetypes<TJob>.Match`). The job covers the concatenated ranges of those archetypes.
- **Named.** `ScheduleNamed` resolves the listed archetypes once and caches them. An archetype outside the schema throws.
- All three validate that the world is active. A query over no live entities returns `default` without scheduling.
- The job's ranges are cut at any slot, so even a few heavy entities spread across threads. A vectorized query is cut only between pieces.

`Ecs.ScheduleRange<TWorld, TJob>(job, count, weight)` is also for a program's own `IRangeJob`, such as one that goes through a list instead of entities. It belongs to the world as a query does, so the world completes it before it is disposed.

The generated query does not synchronize with other work. Callers must not run a structural change on an archetype while its query is in flight. The job completes through the returned `JobHandle`, which callers `Complete` or keep to complete later. A statement that ignores the handle is an error (SECS024), because nothing then waits for the job before the next conflicting work. This holds for every method that returns a `JobHandle`, so for one that wraps a query as well, but not for the scheduler's own methods, whose jobs a `JobGroup` can wait for. Where something else is known to wait, such as the disposal of the world, `_ = MoveQuery<MainWorld>();` drops the handle on purpose. See [entities.md](entities.md) for the synchronization rules and [scheduler.md](scheduler.md) for the job system.

## Rules and invariants

- Analyzers must be enabled. Membership proofs and typed bare access are unchecked at runtime.
- Use `in` for read components and `ref` for write components. A component taken by value is an error.
- A callback records structural changes in a buffer. A direct spawn or destroy in it is an error.
- Vector sizes are powers of two from 1 to 256. Capacities stay multiples of 256, which the last piece relies on.
- A vectorized callback must write only matched lanes, or whole vectors when `IsFull` is true.
- Generated names are part of the profiler and the diagnostics. Renaming a callback or a type changes them.
- Filters name tags only, and each tag appears in one list.

## Code map

- `StarEcs/Ecs/Schema.cs`: `QueryAttribute`, `VectorizedQueryAttribute`, `WithoutAttribute`, `IfTagAttribute`, `IfNotTagAttribute`, `PartOfAttribute`.
- `StarEcs/Ecs/GeneratedQuery.cs`: `GeneratedQuery` (walk, index counts, schedule calls, batch and handle factories), `ISlotVisitor`, `IArchetypeRangeJob`, `ArchetypeRanges`.
- `StarEcs/Ecs/QueryBatch.cs`: `QueryBatch`, `QueryBatch<TWorld>`, `QueryBatch<TWorld, TArchetype>`, `IBatchVisitor`, `LaneMasks`.
- `StarEcs/Ecs/Storage.cs`: `StorageArrays` (minimum capacity, index counts), the archetype arrays the walk reads.
- `StarEcs.Scheduling/JobWeightHint.cs`: `JobWeightHint` and the split constants.
- `StarEcs.Generators/EcsGenerator.cs`: incremental pipeline and emission of states, visitors and query methods.
- `StarEcs.Generators/QueryModel.cs`: `QueryModel`, `QueryParameterModel`, `QueryFileModel`.
- `StarEcs.Generators/QueryReader.cs`: query shape and parameter rules, shared by the generator and the analyzer.
- `StarEcs.Generators/EcsAnalyzer.cs`: diagnostics for queries, tag filters, columnar declarations, component and tag access, dropped handles and direct changes in callbacks.
- `StarEcs.Generators/SchemaRules.cs`, `SpawnCommitRule.cs`, `ManagerRules.cs`: the diagnostics for schema declarations, for spawns without a commit, and for managers.
- `StarEcs.Generators/MembershipIndex.cs`: membership proofs for components and tags, with group expansion, cycle detection and the paths by which each member arrives.
- `StarEcs.Generators/Diagnostics.cs`: the `SECS` descriptors.
- `StarEcs.Generators/AnalyzerReleases.Unshipped.md`: release tracking for the diagnostics.

## Testing

- `StarEcs.Generators.Tests/QueryReaderTest.cs`: declaration rules, parameter rules, membership, groups, cycles and generated surface.
- `StarEcs.Generators.Tests/EcsAnalyzerTest*.cs`: the analyzer's diagnostics, one file per area: tag filters, typed access, roles in access, schema declarations, spawns, query mistakes and managers.
- `StarEcs.Generators.Tests/EcsGeneratorTest*.cs`: emitted code for indices, tags, vectorized queries, weights, columnar views, job names and queries that name their world, and incrementality (`EcsGeneratorTest.Incrementality.cs`).
- `StarEcs.Tests/Ecs/GeneratedQueryTest*.cs`: per-entity and vectorized queries, filters, walks over slots and batches, weights, and scheduling of named and argument-free queries.
- `StarEcs.Tests/Ecs/QueryBatchTest.cs`: the batch's mask, lane and handle behaviour.
- `StarEcs.Tests/Ecs/ColumnarQueryTest.cs`: columnar views in queries.
