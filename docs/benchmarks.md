# Benchmarks

`StarEcs.Benchmarks` is a BenchmarkDotNet suite for the ECS core, the scheduler and the physics library. Most benchmarks measure a workload twice, single-threaded and parallel, and the suite prints its own table with the single-threaded mean and the parallel speedup. Those with nothing to gain from a second mode, such as the entity handle and mutation benchmarks, measure one. Benchmarks exist to decide performance questions about StarEcs; they are not a test suite.

## Running

From `StarEcs.Benchmarks`, always in Release:

| Command | What it does |
| --- | --- |
| `dotnet run -c Release -- --filter <pattern>` | Measures the matching benchmarks with each class's own job. Without arguments every benchmark runs. |
| `dotnet run -c Release -- --filter <pattern> --fast` | Applies `BenchmarkJobs.FastMutator` to every job: measured in this process, one warmup, two 100 ms iterations. Results are rough and come back in seconds. |
| `dotnet run -c Release -- --validate-workloads` | Runs `BenchmarkValidator.ValidateAll`: checks that the single-threaded and parallel variants of each workload do the same work, and that the table formats. Measures nothing. |

The pattern is matched against `Namespace.Class.Method`, so `*QueryWalk*` picks one class and `*HandwrittenJobBenchmarks.SimpleJob_1` one method.

**One run at a time.** Two benchmarks on one machine slow each other down and spoil both results, often without looking wrong. Every measuring run therefore holds `BenchmarkLock`, a file kept open at `%USERPROFILE%\.starecs\benchmark.lock`, until it ends. A second run fails at once and names the holder: its process, start time, folder and command line. It does not wait, because a clash should be seen and a silent queue would hide it. Windows closes the file when the holder ends in any way, so a leftover file never blocks a run. `--validate-workloads` measures nothing and takes no lock.

The lock only knows about runs that take it. A harness built outside this repository compiles in `BenchmarkLock.cs`, which has no dependencies, and holds `BenchmarkLock.Acquire(BenchmarkLock.DefaultPath)` while it measures. Builds, tests and other programs do not take it, and neither do runs under another Windows user.

## How the jobs are set up

- **Every class names its job** with `[Config(typeof(...))]`, and `Program` adds no global job. BenchmarkDotNet keeps a global job's settings even for a class that declares its own, so a global job would silently override the per-class choice. `--fast` is a mutator, not a job, for the same reason.
- **The jobs** live in `BenchmarkJobs.cs`:
  - `SteadyStateConfig`: throughput strategy in one process, two warmups, then 100 ms iterations until the relative error is within 2%, at least 6 and at most 30 of them. Every class but one uses it.
  - `ColumnarBenchConfig`, beside `ColumnarBenchmarks`: the steady state in three processes, with throughput and theoretical-bandwidth columns. Its results depend on where the process happens to allocate its arrays; one process can land on a slow layout and another on a fast one, and the mean covers both.
- **Fixed code generation.** Every job calls `WithFixedCodeGeneration()`, which sets `DOTNET_TieredPGO=0`, `DOTNET_TieredCompilation=0` and `DOTNET_ReadyToRun=0`, so a result does not depend on how far tiering or dynamic PGO got during the run. These are environment variables on the job because BenchmarkDotNet measures in a child process built from its own generated project, which does not inherit this project's runtimeconfig. The project file sets `TieredPGO` and `TieredCompilation` too, for the in-process modes (`--fast`, `--validate-workloads`). Consumers of StarEcs keep the runtime defaults; numbers from a tiered run (for example a third-party comparison harness) are not comparable with numbers from this suite.
- **Results must be complete.** `Program` throws if BenchmarkDotNet reports critical validation errors or a case without statistics, and `BenchmarkTableEventProcessor.ValidateComplete` throws if a single-threaded or parallel half is missing from the table.

## The numbers in the README

The README shows a few results for readers who have never used StarEcs. They are means of the steady-state job on the optimization machine named below, with CPU boost off, so at its base clock of 2.5 GHz.

| In the README | Benchmark |
| --- | --- |
| Change a number on each of a million entities | `QueryWalkBenchmarks.Dense1M` |
| Move 100,000 simple ships | `PhysicsBenchmarks.MotionOnly` |
| Find all ships around 100,000 places | `PhysicsBenchmarks.RangeQueriesAbout10` |
| Follow a million lines of sight | `PhysicsBenchmarks.RayBatch` |
| .NET `Parallel.For` | `ParallelLoopComparisonBenchmarks.ParallelFor`, a delegate call for each element |
| .NET `Parallel.ForEach`, in blocks | `ParallelLoopComparisonBenchmarks.ParallelForEachRanges`, one plain loop in each range |
| StarEcs, beside .NET | `ParallelLoopComparisonBenchmarks.EcsQuery` |

The comparison rows are the `Light` and `Heavy` work at a `Count` of 1,000,000. To repeat one of them, pass its name as the filter:

```powershell
dotnet run -c Release -- --filter '*PhysicsBenchmarks.RayBatch'
```

`ParticlesFewHits`, `ParticlesAndInterceptors` and `DenseClusters` are not among them. Every invocation of theirs is one more tick of the same scene, in which the particles fly away from the bodies and the clusters fall in on themselves and scatter. The parallel case is faster, so it runs more ticks and measures a later, different scene than the single-threaded one. Their speedup column therefore compares unlike work; compare one mode of them with the same mode of another build only.

`RayBatchOnCardBenchmarks` needs a graphics card that traces rays and throws without one. A card slows its clock when it has little to do, so a batch in a game, once
in a tick, can take longer than here, where one follows another.

The bodies of `MotionOnly` drift as well, but slowly: over a parallel run its time rises by about a tenth and then stays there, so its speedup comes out slightly low.

## Rules and invariants

- Size a run to the question. Pick the few benchmarks that answer it and start with a sanity check of about 30 seconds in total (one class or method, `--fast`, one threading mode where that answers it). Run a longer or full suite only when there is good reason to believe the short run is too noisy, or when asked for a deep run, and say how long it will take first. Do not run anything when existing measurements already answer the question.
- Judge performance work on the designated optimization machine, a Ryzen 9 9955HX3D (Zen 5, 16 cores, AVX-512 capable). Its results are stable between processes; hybrid CPUs with efficiency cores swing between processes and are not a reliable reference. The JIT may emit AVX-512 encodings there for `Vector256` code; source code still targets x86-64-v3 only (see [architecture](architecture.md)).
- Never compare numbers taken with CPU boost on against numbers taken with it off, or across machines. Report the machine and clock state with any result.
- Write rates of 1,000 M/s or more in billions per second (4.9 B/s, not 4,900 M/s).
- Comparisons against other ECS libraries (Arch, Frent, Friflo, EasyEcs and the like) are built outside this repository, with absolute references to the StarEcs projects. Never add another ECS package to StarEcs.
- Do not pin a tiered .NET process to one core from launch: the runtime then sees one processor and tiered compilation never finishes. Pin after warm-up, or run with tiering off.
- A new workload that compares the two modes gets a single-threaded and a parallel variant that do identical work, and a check in `BenchmarkValidator` that proves it.

## Code map

- `StarEcs.Benchmarks/Program.cs`: entry point; `--validate-workloads`, `--fast`, the custom table and completeness checks.
- `StarEcs.Benchmarks/BenchmarkLock.cs`: the machine-wide lock; tested by `StarEcs.Tests/Benchmarks/BenchmarkLockTest.cs`.
- `StarEcs.Benchmarks/BenchmarkJobs.cs`: `SteadyStateConfig`, `FastMutator`, `WithFixedCodeGeneration`.
- `StarEcs.Benchmarks/BenchmarkHelper.cs`: `BenchmarkSchedulerMode` (single-threaded or parallel) and scheduler setup per mode.
- `StarEcs.Benchmarks/BenchmarkTable.cs`, `BenchmarkTableEventProcessor.cs`: the output table (mean single thread, parallel speedup).
- `StarEcs.Benchmarks/BenchmarkValidator.cs`: workload equivalence checks.
- Suites: `EcsCoreBenchmarks.cs`, `EcsUsageBenchmarks.cs`, `EntityHandleBenchmarks.cs`, `QueryWalkBenchmarks.cs`, `ColumnarBenchmarks.cs`, `SystemChainBenchmarks.cs`, `SchedulerBenchmarks.cs`, `JobStartBenchmarks.cs`, `ParallelLoopComparisonBenchmarks.cs`, `SchedulerProfilerBenchmarks.cs`, `PhysicsBenchmarks.cs`, `RayBatchOnCardBenchmarks.cs`. The physics scenes take their size from the environment variable `STARECS_PHYSICS_BENCHMARK_SCALE`, a factor on every body count that is 1 when unset.
