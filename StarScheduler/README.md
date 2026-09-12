# StarScheduler simple-batch scheduler

This implementation is intentionally separate from the reference scheduler in `StarEcs/Scheduler`. It retains the reference scheduler's shared incoming queue, worker-local Chase-Lev queues, work stealing, waiter participation, and `ManualResetEventSlim` worker wake-up pattern, but removes job handles and arbitrary execution graphs.

## Job and completion model

Every queued job is a fixed 32-byte unmanaged value:

- `int Start`;
- `int End`;
- managed function pointer;
- opaque eight-byte context;
- pointer to the caller-owned completion counter.

The producer initializes the counter to the exact number of jobs. Every worker, producer fallback, or waiting thread decrements it exactly once after executing a job. The counter must be stack-allocated, unmanaged, or pinned, and must remain valid until `Complete` returns.

```csharp
using StarEcs;

static unsafe void ExecuteRange(int start, int end, nint context)
{
    var values = (int*)context;
    for (var index = start; index < end; index++)
    {
        values[index]++;
    }
}

unsafe
{
    using var scheduler = new StarScheduler();
    var values = stackalloc int[500];
    var remainingJobs = 500;

    for (var index = 0; index < 500; index++)
    {
        scheduler.Schedule(index, index + 1, &ExecuteRange, (nint)values, &remainingJobs);
    }

    scheduler.Complete(&remainingJobs);
}
```

`Schedule` first tries the fixed incoming queue. If it is saturated, the producer executes the job synchronously, so queue capacity never limits the number of jobs in a batch. `Complete` executes incoming and stolen jobs while waiting. Callback exceptions are collected on the exceptional path; after all jobs finish, `Complete` throws a single `AggregateException`.

The caller must initialize the counter accurately. Scheduling fewer jobs than the initial value prevents completion; scheduling more can make the counter negative and invalidate the completion lifetime.

## Reference comparison

The benchmark adapters are intentionally isolated under `StarEcs.Benchmarks/Implementations`. The comparison includes the reference scheduler, the replacement scheduler, an experimental `ConcurrentQueue`-only scheduler with no local queues or stealing, and the direct-thread scheduler with one eight-slot SPSC ring and a targeted `ManualResetEventSlim` wake signal per worker. Run it in Release mode:

```powershell
dotnet run --project StarEcs/StarEcs.Benchmarks/StarEcs.Benchmarks.csproj -c Release
```

Each reported result is the fastest elapsed time from the trial count configured in `Program.cs`, for that implementation, workload, job count, and worker-count axis. Allocation sampling is deliberately excluded from the timed path.
The benchmark separately measures half and all available logical processors as workers, and temporarily sets its coordinator and every scheduler worker to `ThreadPriority.Highest`.
It also compares two completion modes without changing total work. Serial mode waits after each benchmark run. Fire mode groups the configured trials into windows of 10 runs, produces 10 independent batches without waiting between them, then waits for all 10 completion tokens. Both modes execute exactly `TrialCount * JobCount` jobs overall; fire-window results are normalized across the jobs in each 10-run window.
