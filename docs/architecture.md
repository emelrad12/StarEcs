# StarEcs architecture

StarEcs is a parallel entity component system for .NET 11 on x64. A consumer declares archetypes, components, tags, groups and worlds with attributes, writes per-entity query methods, and StarEcs runs those methods as jobs on its own work-stealing scheduler. The runtime (`StarEcs`) owns the schema, storage, entity handles, mutation and staged updates. The scheduler (`StarEcs.Scheduling`) is a separate assembly that runs the jobs and is usable on its own. The source generator and analyzer (`StarEcs.Generators`) turn query methods into job code and prove at compile time that every component access is valid. This document covers the framework's shape and its rules. The other documents in this folder own their topics: [schema.md](schema.md), [storage.md](storage.md), [entities.md](entities.md), [queries.md](queries.md), [scheduler.md](scheduler.md), [updates.md](updates.md), [accelerator.md](accelerator.md), [physics.md](physics.md) and [benchmarks.md](benchmarks.md). [guide.md](guide.md) shows how to use all of it, by example.

## Goals

- Optimize first for iteration speed over large, mostly stable entity populations. Memory efficiency matters, but growth and retained capacity must stay reasonable.
- Keep the hot path free of reflection, boxing, virtual dispatch and runtime access coordination. Per-entity code reads component arrays directly, so the cost of a query is the cost of its loop plus scheduling.
- Allow any non-nullable component `struct`, including structs that hold managed references. Such components work in hot paths; their GC scanning and reference-locality costs are the caller's to weigh.
- Prove component access at compile time, so that the hot path needs no membership checks. The analyzer must stay enabled for that proof to hold.
- Isolate worlds by type. Each world marker has its own generic static storage, so worlds share no state, need no lookup, and can run side by side in parallel tests.

Explicit non-goals: job dependency graphs and dormant jobs; runtime addition or removal of components; archetype transitions; automatic conflict detection between queries; serialization of entity handles.

## Projects

Paths are relative to the `StarEcs` folder. `StarEcs/StarEcs.sln` contains every project below.

| Project | Target | Role |
|---|---|---|
| `StarEcs/StarEcs.csproj` | net11.0, unsafe allowed | The runtime: schema, storage, handles, mutation, generated-query support, staged updates. Sources in `StarEcs/Ecs/`, `StarEcs/Discovery/` and `StarEcs/Updates/`. References `StarEcs.Scheduling` and `StarEcs.Gpu`. Does not reference the generator. |
| `StarEcs.Scheduling/StarEcs.Scheduling.csproj` | net11.0, unsafe allowed | The lock-free job scheduler and `PlatformBaseline`, the one place the x86-64-v3 check lives. Its `InternalsVisibleTo` lists `StarEcs` and the scheduler, runtime and benchmark test assemblies. |
| `StarEcs.Gpu/StarEcs.Gpu.csproj` | net11.0, unsafe allowed, Silk.NET.Vulkan | The graphics card as an accelerator: buffers, compute shaders and ray scenes. References nothing else of StarEcs. See [accelerator.md](accelerator.md). |
| `StarEcs.Generators/StarEcs.Generators.csproj` | netstandard2.0 | `EcsGenerator`, an incremental source generator that emits query methods, `EcsAnalyzer`, which reports the `SECS` diagnostics, and `UpdateMethodSuppressor`, which silences CA1822 on update methods. Consumers reference it as an analyzer. |
| `StarEcs.Physics/StarEcs.Physics.csproj` | net11.0, unsafe allowed | An optional library that moves and collides bodies stored as ordinary entities. References `StarEcs` and `StarEcs.Gpu`, has a shader of its own for big batches of rays, and uses the generator as an analyzer, as any consumer does; nothing in StarEcs depends on it. See [physics.md](physics.md). |
| `StarEcs.Scheduling.Tests` | net11.0, MSTest, Moq | Tests for the scheduler and `PlatformBaseline`. |
| `StarEcs.Gpu.Tests` | net11.0, MSTest | Tests for the accelerator, with shaders of their own. Those that need a graphics card are inconclusive without one. |
| `StarEcs.Tests` | net11.0, MSTest | Runtime tests: schema, storage, handles, mutation, queries, columnar components and updates. Uses the generator as an analyzer, so its fixtures compile with the same proofs as consumers. |
| `StarEcs.Generators.Tests` | net11.0, MSTest, Roslyn | Compiles sources in memory to test the generator's output, the analyzer's diagnostics and output reuse across edits. |
| `StarEcs.Physics.Tests` | net11.0, MSTest | Tests for the physics library: shape and contact math, motion, queries, and whole scenes for repeatability, invariants and allocation. Those of rays on a graphics card are inconclusive without one. |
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
2. An unknown threading mode throws, and so do the accelerator together with the single-threaded mode and a program that is already initialized. The last check comes before the scheduler starts, so the error names StarEcs and not the scheduler.
3. `Scheduler.Initialize(mode)` runs the platform check and starts the worker threads.
4. `ProgramState.Initialize` builds the `RuntimeSchema` from the listed assemblies and then opens the graphics card, if `UseAccelerator` is set. If either fails, `Ecs.Initialize` disposes the scheduler and rethrows, so a bad schema leaves no threads running. A machine without a usable card is no failure.

`EcsSettings` holds the settings that apply to the whole program. `Assemblies` is a required `IReadOnlyList<Assembly>` that lists the game and mod assemblies; an empty list is valid for a program with no archetypes. `UseAccelerator` opens the graphics card as `Ecs.Accelerator` and is off by default, see [accelerator.md](accelerator.md).

```csharp
Ecs.Initialize(new EcsSettings { Assemblies = [typeof(Ship).Assembly] });
```

`StarEcs.LivenessChecks` is the one setting outside `EcsSettings`. It is a runtime option of the process, because the JIT can compile the check away only when the answer is fixed before the first access is compiled. See [entities.md](entities.md).

Rules that follow from the assembly list:

- StarEcs scans only the listed assemblies. Archetypes, worlds, `[PartOf]` extensions, managers and stages are discovered only there.
- An assembly that declares any of those must be listed. A plain library that declares only components, groups and queries need not be listed, because the schema reads the components and groups that listed declarations reach.
- An archetype extended by an assembly that is not listed compiles (the analyzer counts every referenced assembly), but its typed access reads empty storage. Listing every game and mod assembly is the host's responsibility.
- The schema and the assembly list live for one program lifetime. A `Dispose` followed by `Initialize` may pass different settings.

`RuntimeSchema.Build` collects every schema problem and throws one `InvalidOperationException` that begins "The StarEcs schema is invalid:" and lists each problem on its own line, so a mod author sees all errors in one run.

`TypeHelper` (`StarEcs/Discovery/TypeHelper.cs`) performs the scans. Its public members read the listed assemblies from `ProgramState` and throw while StarEcs is not initialized. An assembly whose types cannot be loaded throws `InvalidOperationException` ("Cannot inspect assembly ..."), naming the assembly. `UpdateRuntime.Create` uses it to find stages and managers.

`Ecs.Initialize` is not reentrant: a second call throws "StarEcs is already initialized." `Ecs.Dispose()` throws while any world is active, and it must run on the thread that called `Initialize`, because the scheduler's owner thread is that one. Disposal then completes the program's job group, closes the graphics card and disposes the scheduler.

## Public API policy

- Public members of `StarEcs`, `StarEcs.Gpu` and `StarEcs.Scheduling` are framework surface. StarEcs has consumers outside this repository, so a public member with no caller in this repository is not dead code and is not removed for that reason.
- Members that are public only because generated code calls them are a generator contract. Examples are `ColumnSet`, `GeneratedColumns`, `GeneratedQuery`, `IColumnarComponent<TSelf>`, `IColumnarView<TSelf>` and `IArchetypeRangeJob`. They carry `[EditorBrowsable(EditorBrowsableState.Never)]`, and changing one requires changing `StarEcs.Generators` in the same change.
- Emitted code fully qualifies every StarEcs and framework name (`global::StarEcs.`), so a consumer's `using` directives cannot change its meaning.

## Error handling

**One supported path.** StarEcs supports one path through its API. Misuse it detects throws at once, and anything off that path is expected to end the program. StarEcs does not track, repair or recover from errors.

- Checks that run before anything changes throw at once and leave nothing behind: argument checks, schema checks at `Initialize`, analyzer proofs, liveness on a direct destroy, and checks that an operation is allowed in the current state, such as the guard that stops a destructor or spawn hook from changing its own world. Throwing is how a program that strays from the supported path ends, so these checks stay wherever they are cheap.
- After any other exception, such as one from a validator, hook, destructor or query callback, a failed validation, or a replay that meets an invalid command, the state of the world, its buffers and its storage is unspecified. StarEcs runs no rollback, retry, put-back, abort or clean-up on an error path, and it does not mark the world. Using a world, or disposing it, after an exception is unsupported. A host that wants to stop gracefully reports the exception and ends the process. It does not dispose the world in a `using` or `finally` block that runs while the exception unwinds, because that disposal may throw and replace the original error.
- The reason is that every recovery path adds code for a configuration that is already wrong, and that code is rarely exercised and is itself a source of errors. One loud failure at the first wrong step is easier to diagnose than a recovered state that fails later and elsewhere.
- Where a fallible step can come before the change it guards, it does, so a refusal leaves nothing behind. Scheduling checks that a job's group is open before it rents a job record, so a closed group and a full pool both refuse the job before anything changes, and a world builds its storage before the program counts it.
- Releasing resources is not state repair. A failed `Initialize` stops the scheduler it started, and the scheduler still stops its worker threads when it is disposed after a failure.

- A mistake that one compilation can show is an analyzer error: query declarations, membership, schema declarations, managers, spawns without a commit and dropped query handles. Configuration errors, and schema errors that only the whole program shows, surface at `Initialize`, all together, never at first use. The runtime repeats the schema and manager rules, so an assembly built without the analyzer meets them too.
- Analyzer errors fail the build. A component access that cannot be proven is a compile error, and there is no runtime fallback for it. The `SECS` diagnostic IDs are listed in `StarEcs.Generators/Diagnostics.cs`, and each names the offending symbol and the rule it violated.
- A query callback that throws stops its range; the other published ranges finish. `JobHandle.Complete()` reports the captured failures together as an `AggregateException` to its first observer, and a failure no handle has reported surfaces at the world's next checked operation, as [scheduler.md](scheduler.md) describes. Worker threads record failures instead of throwing them past the worker loop.
- Null loop inputs and invalid ranges fail before any job is published, so nothing partial runs.
- Spawn validation: a commit whose validators report failures throws `SpawnValidationException` listing every failure, and the entity never becomes alive. See [entities.md](entities.md).
- Handle misuse: a direct destroy of a dead or none handle throws `InvalidEntityException` and changes nothing. A narrowing `As` for another world or archetype throws `InvalidOperationException` naming both types, and `TryAs` returns false. See [entities.md](entities.md).
- Bare access (`Get` on a typed handle, and `Get` through a generated `Of`) performs no runtime validation. That is the cost the compile-time proof buys. See [storage.md](storage.md).
- Update managers: a manager constructor or `Dispose` that throws propagates at once; the managers already built or not yet disposed are left as they are. A failed tick throws every failure, and the `UpdateRuntime` does not record it. See [updates.md](updates.md).

## Threading model

The scheduler's workers run all parallel work. Calling threads run queued work while they wait, and the framework creates no thread pool work. The rules that follow from this, including how nested waits behave, are in [scheduler.md](scheduler.md). Synchronization of component access is the caller's responsibility; StarEcs detects no conflicts. See [entities.md](entities.md) for the caller's obligations.

## Code map

- `StarEcs/Ecs/Ecs.cs`: `Ecs`, `ProgramState`, `WorldLifetime<TWorld>`.
- `StarEcs/Ecs/RuntimeSchema.cs`: schema validation and id assignment.
- `StarEcs/Discovery/TypeHelper.cs`: assembly scans.
- `StarEcs.Scheduling/PlatformBaseline.cs`: the platform check and its inputs seam.
- `StarEcs.Generators/EcsGenerator.cs`, `EcsAnalyzer.cs`, `Diagnostics.cs`: generator, analyzer and `SECS` descriptors.
- `Shaders.targets`: compiles the shaders of the projects that import it.
- `Directory.Build.props`, `.editorconfig`: the recommended .NET and MSTest analyzer rules for every project, less the ones that do not fit the code.

## Testing

- `StarEcs.Tests` covers schema, discovery and the threading rules (`ThreadUseTest.cs`, using `ILUseScanner`).
- `StarEcs.Scheduling.Tests/PlatformBaselineTest.cs` covers the feature list and refusal message.
- `StarEcs.Generators.Tests` covers generator output and analyzer diagnostics.
