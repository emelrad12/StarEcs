# StarEcs architecture

StarEcs is a parallel entity component system for .NET 11 on x64. A consumer declares archetypes, components, tags, groups and worlds with attributes, writes per-entity query methods, and StarEcs runs those methods as jobs on its own work-stealing scheduler. The runtime (`StarEcs`) owns the schema, storage, entity handles, mutation and staged updates. The scheduler (`StarEcs.Scheduling`) is a separate assembly that runs the jobs and is usable on its own. The source generator and analyzer (`StarEcs.Generators`) turn query methods into job code and prove at compile time that every component access is valid. This document covers the framework's shape and its rules. The other documents in this folder own their topics: [schema.md](schema.md), [storage.md](storage.md), [entities.md](entities.md), [queries.md](queries.md), [scheduler.md](scheduler.md), [updates.md](updates.md) and [benchmarks.md](benchmarks.md).

## Goals

- Optimize first for iteration speed over large, mostly stable entity populations. Memory efficiency matters, but growth and retained capacity must stay reasonable.
- Keep the hot path free of reflection, boxing, virtual dispatch and runtime access coordination. Per-entity code reads component arrays directly, so the cost of a query is the cost of its loop plus scheduling.
- Allow any non-nullable component `struct`, including structs that hold managed references. Such components work in hot paths; their GC scanning and reference-locality costs are the caller's to weigh.
- Prove component access at compile time, so that the hot path needs no membership checks. The analyzer must stay enabled for that proof to hold.
- Isolate worlds by type. Each world marker has its own generic static storage, so worlds share no state, need no lookup, and can run side by side in parallel tests.

Explicit non-goals: job dependency graphs and dormant jobs; runtime addition or removal of components; archetype transitions; automatic conflict detection between queries; serialization of entity handles.

## Projects

Paths are relative to the `StarEcs` folder. `StarEcs/StarEcs.sln` contains all twelve projects below.

| Project | Target | Role |
|---|---|---|
| `StarEcs/StarEcs.csproj` | net11.0, unsafe allowed | The runtime: schema, storage, handles, mutation, generated-query support, staged updates. Sources in `StarEcs/Ecs/`, `StarEcs/Discovery/` and `StarEcs/Updates/`. References `StarEcs.Scheduling`. Does not reference the generator. |
| `StarEcs.Scheduling/StarEcs.Scheduling.csproj` | net11.0, unsafe allowed | The lock-free job scheduler and `PlatformBaseline`, the one place the x86-64-v3 check lives. Its `InternalsVisibleTo` lists `StarEcs` and the scheduler, runtime and benchmark test assemblies. |
| `StarEcs.Generators/StarEcs.Generators.csproj` | netstandard2.0 | `EcsGenerator`, an incremental source generator that emits query methods, and `EcsAnalyzer`, which reports the `SECS` diagnostics. Consumers reference it as an analyzer. |
| `StarEcs.Scheduling.Tests` | net11.0, MSTest, Moq | Tests for the scheduler and `PlatformBaseline`. |
| `StarEcs.Tests` | net11.0, MSTest | Runtime tests: schema, storage, handles, mutation, queries, columnar components and updates. Uses the generator as an analyzer, so its fixtures compile with the same proofs as consumers. |
| `StarEcs.Generators.Tests` | net11.0, MSTest, Roslyn | Compiles sources in memory to test the generator's output, the analyzer's diagnostics and output reuse across edits. |
| `StarEcs.TestSupport` | net11.0 | Test helpers: `ILUseScanner` reads compiled IL to find what a method uses, and `ThreadUseRules` lists the APIs that would run work off StarEcs's worker threads. The tests use them to enforce the threading rules. |
| `StarEcs.SchemaFixtures.Library`, `.Game`, `.Mod` | net11.0 | Declaration fixtures for schema tests. `Game` references `Library`, and `Mod` references `Game`, so cross-assembly `[PartOf]` extensions can be tested. |
| `StarEcs.UpdateFixtures` | net11.0 | Stage and manager declarations for the updates tests. |
| `StarEcs.Benchmarks` | net11.0, BenchmarkDotNet, Exe | Benchmark suites. See [benchmarks.md](benchmarks.md). |

The runtime's public surface is what a consumer compiles against. Test and benchmark assemblies reach internals only through `InternalsVisibleTo` entries in the project files.

## Platform baseline

StarEcs requires an x86-64-v3 CPU: AVX, AVX2, BMI1, BMI2, FMA, F16C, LZCNT and MOVBE, plus everything below them (SSE through SSE4.2, POPCNT, CMPXCHG16B). AVX-512 is not part of the baseline.

- Code uses these instructions directly, through `System.Runtime.Intrinsics.X86` and the fixed-width `Vector256<T>` and `Vector128<T>` APIs. There is no fallback path: no scalar copy of a vectorized routine and no `IsSupported` branch that chooses a slower method.
- The only `IsSupported` reads are in `PlatformBaselineInputs` (`StarEcs.Scheduling/PlatformBaseline.cs`). .NET has no intrinsic class for MOVBE, F16C or CMPXCHG16B, so `PlatformBaselineInputs` reads those three from CPUID leaf 1, ECX bits 22, 29 and 13.
- Code does not use AVX-512, `Vector512<T>` or the variable-width `Vector<T>`. The width of `Vector<T>` differs between machines, and code relying on it would behave differently on each.
- `PlatformBaseline.EnsureSupported()` throws `PlatformNotSupportedException` naming every missing feature. `Scheduler.Initialize` calls it before starting any worker, and `Ecs.Initialize` reaches it through `Scheduler.Initialize`. A machine that lacks the baseline never starts StarEcs.
- Any precompiled output must target `x86-64-v3` as well, so precompiled code uses the same instructions as the JIT.

## Initialization and discovery

`Ecs.Initialize(EcsSettings)` starts a program. In order:

1. `EcsSettings.ReadAssemblies()` validates the list. It rejects a null list, a null entry and an assembly listed twice.
2. `Scheduler.Initialize(mode)` runs the platform check and starts the worker threads.
3. `ProgramState.Initialize` builds the `RuntimeSchema` from the listed assemblies. If that fails, `Ecs.Initialize` disposes the scheduler and rethrows, so a bad schema leaves no threads running.

`EcsSettings` holds the settings that apply to the whole program. Its only member is `Assemblies`, a required `IReadOnlyList<Assembly>` that lists the game and mod assemblies. An empty list is valid for a program with no archetypes.

```csharp
Ecs.Initialize(new EcsSettings { Assemblies = [typeof(Ship).Assembly] });
```

Rules that follow from the assembly list:

- StarEcs scans only the listed assemblies. Archetypes, worlds, `[PartOf]` extensions, managers and stages are discovered only there.
- An assembly that declares any of those must be listed. A plain library that declares only components, groups and queries need not be listed, because the schema reads the components and groups that listed declarations reach.
- An archetype extended by an assembly that is not listed compiles (the analyzer counts every referenced assembly), but its typed access reads empty storage. Listing every game and mod assembly is the host's responsibility.
- The schema and the assembly list live for one program lifetime. A `Dispose` followed by `Initialize` may pass different settings.

`RuntimeSchema.Build` collects every schema problem and throws one `InvalidOperationException` that begins "The StarEcs schema is invalid:" and lists each problem on its own line, so a mod author sees all errors in one run.

`TypeHelper` (`StarEcs/Discovery/TypeHelper.cs`) performs the scans. Its public members read the listed assemblies from `ProgramState` and throw while StarEcs is not initialized. An assembly whose types cannot be loaded throws `InvalidOperationException` ("Cannot inspect assembly ..."), naming the assembly. `UpdateRuntime.Create` uses it to find stages and managers.

`Ecs.Initialize` is not reentrant: a second call throws "StarEcs is already initialized." `Ecs.Dispose()` throws while any world is active, and it must run on the thread that called `Initialize`, because the scheduler's owner thread is that one. Disposal then completes the program's job group and disposes the scheduler.

## Public API policy

- Public members of `StarEcs` and `StarEcs.Scheduling` are framework surface. StarEcs has consumers outside this repository, so a public member with no caller in this repository is not dead code and is not removed for that reason.
- Members that are public only because generated code calls them are a generator contract. Examples are `ColumnSet`, `GeneratedColumns`, `GeneratedQuery`, `IColumnarComponent<TSelf, TRef>`, `IColumnarReadOnlyRef<TSelf>` and `IArchetypeRangeJob`. They carry `[EditorBrowsable(EditorBrowsableState.Never)]`, and changing one requires changing `StarEcs.Generators` in the same change.
- Emitted code fully qualifies every StarEcs and framework name (`global::StarEcs.`), so a consumer's `using` directives cannot change its meaning.

## Error handling

**Fail fast and loud.** StarEcs stops bad state from forming, and does not repair it once it has formed.

- Checks that run before anything changes stay, and they throw at once: argument checks, schema checks at `Initialize`, analyzer proofs, liveness on a direct destroy, and checks that an operation is allowed in the current state. They keep good state from going bad, so nothing needs undoing after them.
- After a fatal error, StarEcs does not try to correct the runtime state. It runs no rollback, retry, put-back or clean-up whose purpose is to leave the state consistent or usable. It marks the world faulted and throws. A fatal error is a bug in the program, and the program is expected to stop using that world.
- The reason is that every recovery path adds code for a configuration that is already wrong, and that code is rarely exercised and is itself a source of errors. One loud failure at the first wrong step is easier to diagnose than a recovered state that fails later and elsewhere.
- Where a fallible step can come before the change it guards, it does, so a failure leaves nothing to undo. Scheduling checks that a job's group is open before it rents a job record, so a closed group and a full pool both refuse the job before anything changes, and a world builds its storage before the program counts it.
- Expected outcomes are not fatal. A spawn that fails validation is aborted before the entity is alive, and `Commit` throws, because nothing has gone bad.
- Releasing resources is not state repair. The scheduler still stops its worker threads when it is disposed after a failure, and a faulted world can still be disposed.

**Faulted worlds.** The first fatal error in a world faults it:

- a job of the world that finishes failed;
- an exception from a destructor or an `OnSpawned` hook;
- any failure while a replay applies its commands, including a buffered destroy of an entity that is not alive and a buffered spawn that fails validation;
- an exception while an archetype's storage grows;
- a failure during the world's disposal (see below).

Every operation that checks that its world is active also checks that it is not faulted. On a faulted world it throws `InvalidOperationException` naming the world, with the first fatal error as its inner exception, so every later use is loud and points at the cause. The check is the existing activity check, so it adds nothing to the hot path; bare component access checks neither. Aborting an open spawn reservation and disposing a buffered spawn do nothing on a faulted world, so a `using` block never hides the fatal error while it unwinds.

**Disposal.** A faulted world can be disposed. Its disposal waits for the world's outstanding jobs and drops their failures, runs no destructors and no hooks, drops buffered commands and staged values, ignores open reservations, releases the storage, and does not throw. A disposal that meets a fatal error itself, an open spawn reservation, a failed job or a destructor exception, faults the world, runs no further destructors, releases it in the same way and throws that error. Either way the world marker can be created again, from clean per-world state. A disposal that left the world unreleased would make it undisposable, because a `WorldLifetime` is disposed once.

- Configuration and schema errors surface at `Initialize`, all together, never at first use. Schema rules are checked by the runtime; the analyzer checks query declarations and membership proofs.
- Analyzer errors fail the build. A component access that cannot be proven is a compile error, and there is no runtime fallback for it. The `SECS` diagnostic IDs are listed in `StarEcs.Generators/Diagnostics.cs`, and each names the offending symbol and the rule it violated.
- A query callback that throws stops its range; the other published ranges finish. `JobHandle.Complete()` reports the captured failures together as an `AggregateException` to its first observer, as [scheduler.md](scheduler.md) describes. The failed job also faults its world, so every later operation on the world throws. Worker threads record failures instead of throwing them past the worker loop.
- Null loop inputs and invalid ranges fail before any job is published, so nothing partial runs.
- Spawn validation: a direct commit whose validators report failures aborts the reservation and throws `SpawnValidationException` listing every failure. See [entities.md](entities.md).
- Handle misuse: a direct destroy of a dead or none handle throws `InvalidEntityException` and changes nothing. A narrowing `As` for another world or archetype throws `InvalidOperationException` naming both types, and `TryAs` returns false. See [entities.md](entities.md).
- Bare access (`Get` on a typed handle, and `Get` through a generated `Of`) performs no runtime validation. That is the cost the compile-time proof buys. See [storage.md](storage.md).
- Update managers: a manager constructor or `Dispose` that throws propagates at once; the managers already built or not yet disposed are left as they are. A failed tick faults the `UpdateRuntime`. See [updates.md](updates.md).

## Threading model

The scheduler's workers run all parallel work. Calling threads run queued work while they wait, and the framework creates no thread pool work. The rules that follow from this, including how nested waits behave, are in [scheduler.md](scheduler.md). Synchronization of component access is the caller's responsibility; StarEcs detects no conflicts. See [entities.md](entities.md) for the caller's obligations.

## Code map

- `StarEcs/Ecs/Ecs.cs`: `Ecs`, `ProgramState`, `WorldLifetime<TWorld>`.
- `StarEcs/Ecs/RuntimeSchema.cs`: schema validation and id assignment.
- `StarEcs/Discovery/TypeHelper.cs`: assembly scans.
- `StarEcs.Scheduling/PlatformBaseline.cs`: the platform check and its inputs seam.
- `StarEcs.Generators/EcsGenerator.cs`, `EcsAnalyzer.cs`, `Diagnostics.cs`: generator, analyzer and `SECS` descriptors.

## Testing

- `StarEcs.Tests` covers schema, discovery and the threading rules (`ThreadUseTest.cs`, using `ILUseScanner`).
- `StarEcs.Scheduling.Tests/PlatformBaselineTest.cs` covers the feature list and refusal message.
- `StarEcs.Generators.Tests` covers generator output and analyzer diagnostics.
