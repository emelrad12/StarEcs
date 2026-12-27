# StarEcs agent guide

This file is the one set of instructions for every coding agent working in this repository (Claude, Gemini or any other). `CLAUDE.md` and `GEMINI.md` only point here. StarEcs is also checked out as a git submodule of a game; when you work on it from there, the game's own `AGENTS.md` applies too.

## What this is

StarEcs is a parallel entity component system for .NET 11 on x64, built to iterate over large, mostly stable entity populations as fast as possible. A query is a method that handles one entity (or one vector of entities); a source generator turns it into a job that runs on every core through StarEcs's own lock-free, work-stealing scheduler. The schema is declared with attributes, checked at startup and proven at compile time by a bundled analyzer, so the hot path reads arrays with no runtime checks, reflection, boxing, virtual dispatch or per-entity allocation. Any assembly, including a mod, can extend existing archetypes.

StarEcs is a framework. A game consumes it, but the framework must never depend on that game.

[README.md](README.md) introduces StarEcs to people who have never heard of it, so details stay out of it. Usage examples are in the [guide](docs/guide.md); the scheduler's standalone API is in [StarEcs.Scheduling/README.md](StarEcs.Scheduling/README.md).

## Repository map

| Project | Role |
| --- | --- |
| `StarEcs/` | Runtime: schema, discovery, storage, entity handles, tags, mutation, destructors and staged updates. |
| `StarEcs.Generators/` | Query source generator and the analyzer that proves component access (targets netstandard2.0). |
| `StarEcs.Scheduling/` | Standalone lock-free job scheduler and its profiler. |
| `StarEcs.Gpu/` | The graphics card as an optional accelerator: compute shaders and hardware ray tracing through Vulkan. |
| `StarEcs.Physics/` | Optional collision and motion library built on StarEcs. |
| `StarEcs.Tests/`, `StarEcs.Generators.Tests/`, `StarEcs.Scheduling.Tests/`, `StarEcs.Gpu.Tests/`, `StarEcs.Physics.Tests/` | MSTest suites. |
| `StarEcs.TestSupport/` | Shared test helpers. |
| `StarEcs.SchemaFixtures.*/`, `StarEcs.UpdateFixtures/` | Fixture assemblies that model a library, a game and a mod for schema and update tests. |
| `StarEcs.Benchmarks/` | BenchmarkDotNet suites; run in Release. |

## Design documentation

`docs/` is the design of record, one document per feature. Read the one that owns the area before you change it.

| Document | Covers |
| --- | --- |
| [guide](docs/guide.md) | Using StarEcs from a program, by example: setup, schema, queries, mutation, handles, mods and staged updates. |
| [architecture](docs/architecture.md) | Goals, projects, platform baseline, initialization and discovery, settings, error handling, public API policy. |
| [schema](docs/schema.md) | Components, archetypes, the closed schema, groups, mod extensions, world markers and worlds. |
| [storage](docs/storage.md) | Archetype storage, storage topology, columnar components, bare component access. |
| [entities](docs/entities.md) | Entity handles, tags, component destructors, direct and buffered mutation, synchronization rules. |
| [queries](docs/queries.md) | Generated queries, the generator and analyzer diagnostics, vectorized and batched queries, weight hints. |
| [scheduler](docs/scheduler.md) | Jobs, workers, stealing, completion, weight hints, worker-only threading, the profiler. |
| [accelerator](docs/accelerator.md) | The graphics card: switching it on, its building blocks, shaders, speed. |
| [updates](docs/updates.md) | Staged updates, `UpdateRuntime` and ticks, scheduled invocation state. |
| [physics](docs/physics.md) | The optional physics library: body kinds, shapes, the three calls of a tick, contacts, ray casts and range queries, its limits. |
| [benchmarks](docs/benchmarks.md) | The benchmark project, its jobs and how to run it. |

## Working agreement

- Prioritize clean, maintainable code over completion at any cost; do not introduce workarounds merely because they work. Never work around bad design: if you cannot produce a clean solution, stop and ask the user what to do.
- Keep changes narrowly scoped. Preserve existing APIs, unrelated code, and deliberate project structure unless changes are explicitly approved. Never add features or make changes without being asked; suggest them instead.
- Always work in a worktree, and commit and push your changes as you see fit. Open a draft pull request while you are working, and mark it as ready when you think it is.
- Before any other action that mutates state beyond the task's own edits, changes external systems, merges, or deletes data, get explicit permission for that specific action. Approval of one item covers only that item: if you list options 1, 2 and 3 and the user says "do 1", do only 1. Do not bundle unapproved actions with an approved one; when unsure whether an action is covered, ask.
- When a task needs subagents, match the model to the work. Run exploration and bulk reading, such as searching the code or digesting logs, dumps and long files, on the cheapest model tier (for Claude, Haiku), never on an expensive model such as Opus. Never leave decisions or code writing to the cheapest tier: do that work yourself or give it to a subagent on a more capable model.
- A message to another agent arrives only when that agent stops working. In the same way, a reply you expect reaches you only when you stop working.
- Keep C# lines within 200 characters, and keep readable signatures and argument lists on one line when they fit.
- Fix what the .NET and MSTest analyzers report instead of silencing it. Where a rule is wrong for one place, suppress it there and give the reason; `.editorconfig` turns off only what does not fit the project.
- Report build warnings, test gaps, architectural conflicts, and other material concerns instead of silently working around them.

## Platform baseline

- Every machine that runs StarEcs, its tools or tests has an x86-64-v3 CPU: AVX2, BMI1, BMI2, FMA, F16C, LZCNT and MOVBE, plus everything below them. StarEcs refuses to start without it.
- Use those instructions directly (`System.Runtime.Intrinsics.X86`, `Vector256<T>`, `Vector128<T>`). Never write an `IsSupported` check or a scalar fallback; `PlatformBaselineInputs` is the only place that reads `IsSupported`.
- Do not use AVX-512, `Vector512<T>` or the variable-width `Vector<T>`, even where the machine has AVX-512.

## Implementation workflow

- Inspect existing code, contracts, docs and architecture; clarify the user's intent and resolve conflicting requirements before planning or adding code.
- Never invent requirements or silently choose between materially different behaviors. Stop and ask about ambiguity in requirements, ownership boundaries, lifecycle behavior, or architectural intent.
- Work test-first: define testable scaffolding and tests before production behavior, and proceed only after the scaffolding and test intent have been reviewed and are sound.
- Make small, focused changes and verify each stage before continuing.
- Keep the docs true. A change to designed behavior updates the document in `docs/` that owns it as part of the same change. Docs describe the system as it is, in present tense, with the reasons for non-obvious choices folded into the text. They hold no dated specs, decision logs, decision IDs, status lines or history.
- Comments stand on their own. Code comments, test messages and generated code never cite a document: no spec or document name, file path, section title, decision ID or criterion number. State the rule or the reason itself, so the comment stays true when a document moves or changes. At most, name a concept the docs explain, such as work donation or the generator contract. Diagnostic IDs such as `SECS005` are part of the product and may be named.
- Implementation plans, interview notes, decision records and acceptance criteria are session artifacts: keep them outside the repository.
- Specs and plans that skills write under `docs/superpowers/` are drafts. Git ignores that folder, so they are never committed, and nothing in the repository refers to them. Once the user approves a spec, migrate everything it decides into the main docs in `docs/` that own those areas, rewritten to the docs rules above: present tense, no dates, decision IDs or history. The main docs are the design of record, never the draft.

## Large feature development

For substantial features, follow requirements-first development:

1. Interview the user exhaustively about consequential decisions across architecture, behavior, APIs, data models, edge cases, error handling, compatibility, and testing. Do not arbitrarily limit questions.
2. For each unresolved decision, present options, tradeoffs, and a recommendation. Keep an explicit record of decisions, assumptions, and unresolved questions as a session artifact.
3. Write the specification as the proposed edits to the affected docs (or a new doc), with acceptance criteria alongside it in the session artifact. Do not implement until the user explicitly approves the specification and authorizes implementation.
4. During implementation, stop and ask about any decision not covered by the approved specification.

## Testing conventions

- **Dependency seams:**
  - A production class that needs substitutable collaborators takes an `I<ClassName>Inputs` interface, declared in the same file as the class. The interface exposes only what the class needs.
  - Production supplies a `<ClassName>Inputs(...)` adapter, using a primary constructor, that forwards to the real collaborators.
  - Tests mock the interface with Moq (`new Mock<I<ClassName>Inputs>()`, `Setup`/`SetupGet`/`Returns`). Do not add hooks that only tests use.
- **Test classes:**
  - Named `[TestClass] public class <ProductionClass>Test`, in a folder and namespace that mirror the production area.
  - Initialize state in `private readonly` fields from the test class constructor. Never use `[TestInitialize]` or `[TestCleanup]`.
  - Reset static state in the constructor, and mark classes that touch static state `[DoNotParallelize]`. Keep process-wide setup in one `[AssemblyInitialize]` class.
- **Test names:** `Method_Scenario_ExpectedResult`.
- **Shared code:**
  - Use shared test-data builders, test subclasses of abstract production types, scenario helper methods, and `[DataRow]` for parameterized cases.
  - Group tests per method with nested `[TestClass]` classes, inside an outer class that has no `[TestClass]` when it holds no test itself, and split large suites across files with `file`-scoped helper types.
- **Assertions:** use only MSTest 4 `Assert` (including `Assert.ThrowsExactly`, `Assert.AreSequenceEqual` and `Assert.Contains`), not the older `CollectionAssert` and `StringAssert`; no fluent assertion library.
- **Real time:** a test must give the same result however long the computer holds it up. A false alarm costs more than a run that hangs.
  - Wait without a limit for what you expect: `await`, `Join()`, `SpinWait.SpinUntil(condition)`. No timeout, deadline or pause may make a test fail. A deadlock then shows as a run that does not end.
  - Where another thread has to get its turn at the right moment, hold the threads with a gate, or repeat until it happened.
  - Measure allocations with `Allocations.LeastOf` from `StarEcs.TestSupport`. Speed belongs in a benchmark, never in a test.
- **Suspected bugs:** if a test exposes what looks like a production mistake, stop and ask rather than writing the test to pass the incorrect behaviour.

## Project rules

### Public API

- Public members of `StarEcs` and `StarEcs.Scheduling` are framework surface, even when no consumer calls them yet. Never call a public member dead or test-only because nothing uses it; raise removing or changing it, its argument checks or its documented behavior as an API decision.
- Only internal members can be judged dead by usage. Members that are public only for generated code (such as `GeneratedQuery`, the visitor and range-job interfaces) are a contract with the generator, not consumer API.
- In reviews and cleanups, keep public-API findings apart from internal ones.

### Performance work

- Judge performance changes by benchmarks and JIT disassembly taken on the reference machine, a Ryzen 9 9955HX3D. It measures stably between processes; hybrid CPUs with efficiency cores do not. Its AVX-512 does not change the baseline rule above.
- Start benchmarking with a sanity check of about 30 seconds in total: pick the few benchmarks that answer the question and use a short job. Go for a longer run only when you have a good reason to believe the short one is too noisy. Run nothing when existing measurements already answer the question.
- Only one benchmark runs on a machine at a time. `StarEcs.Benchmarks` takes the lock itself; a harness outside this repository takes it too, by compiling in `StarEcs.Benchmarks/BenchmarkLock.cs`. When it is refused, wait for the run it names; never work around the lock.
- Write rates of 1,000 M/s or more in billions per second (4.9 B/s, not 4,900 M/s).
- Comparisons with other ECS libraries are built outside this repository (for example in a session scratchpad) with references to these projects. Never add another ECS package here.
- Benchmark setup and the reasons behind it are in [benchmarks](docs/benchmarks.md).
