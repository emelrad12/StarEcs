# StarScheduler variants

Only two scheduler candidates remain:

- `ConcurrentQueue`: one shared `ConcurrentQueue<QueuedJob>` consumed directly by workers and waiting threads; each execution thread batches consecutive completions for the same counter and publishes them with one `Interlocked.Add` when it runs out of work or changes counters;
- `DirectThread`: one cache-aligned eight-slot SPSC ring per worker with direct round-robin publication and targeted worker wake-up. On Windows AMD systems with asymmetric L3 domains, it reserves one complete physical core in the uniquely larger 3D V-Cache CCD for the creating/main thread, restricts workers to the rest of that CCD, and caps worker count to the remaining logical processors; otherwise it leaves affinity unrestricted.

The comparison benchmark requests all logical processors as workers; Direct may reduce its effective worker count according to the affinity policy above. It covers serial/fire-ten completion modes, empty/uneven workloads, and the job counts configured in `StarEcs.Benchmarks/Program.cs`. CPU boost state is external to the benchmark; results collected with boost disabled are expected to be lower but typically more consistent.
