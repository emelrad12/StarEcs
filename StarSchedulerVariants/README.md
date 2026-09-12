# StarScheduler variants

Only two scheduler candidates remain:

- `ConcurrentQueue`: one shared `ConcurrentQueue<QueuedJob>` consumed directly by workers and waiting threads;
- `DirectThread`: one cache-aligned eight-slot SPSC ring per worker with direct round-robin publication and targeted worker wake-up.

The comparison benchmark uses all logical processors as workers and covers serial/fire-ten completion modes, empty/uneven workloads, and the job counts configured in `StarEcs.Benchmarks/Program.cs`. CPU boost state is external to the benchmark; results collected with boost disabled are expected to be lower but typically more consistent.
