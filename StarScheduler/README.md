# StarScheduler proof of concept

`StarScheduler` is a deliberately narrow experiment for main-thread-to-worker job dispatch:

- one producer (the thread that constructs the scheduler);
- one fixed SPSC ring per worker;
- exactly eight work items per ring;
- round-robin dispatch, skipping full workers;
- no allocations, locks, CAS operations, or kernel calls on the steady-state scheduling path;
- one millisecond of polling with the x86 `PAUSE` instruction, followed by repeated 10 ms sleeps while idle.

Each work item is a managed function pointer plus an opaque native-sized state value (16 bytes on x64). A worker queue uses one cache line for producer-owned sequencing, one for consumer-owned sequencing, and two for its eight work items. The 256-byte block is allocated once with 64-byte alignment.

```csharp
using StarEcs;

static void Run(nint state)
{
    // Interpret state and execute the job.
}

unsafe
{
    using var scheduler = new StarScheduler();

    if (!scheduler.TrySchedule(&Run, state: 42))
    {
        // All per-worker rings are currently full. Retry or apply backpressure.
    }

    scheduler.CompleteAllScheduled();
}
```

The callback and anything referenced by `state` must remain valid until execution completes. `CompleteAllScheduled` waits for every callback published before the call by comparing each worker's published and completed sequences. `Dispose` must be called by the creating thread; it stops publication, drains queued jobs, and joins the workers.

## Hardware boundary

The scheduler minimizes and aligns the transfer working set, but software cannot guarantee that job data always remains in L3 or is never written to RAM. Cache residency, cache-to-cache transfers, eviction, NUMA placement, OS scheduling, and sleep duration are controlled by the CPU and operating system. `Thread.Sleep(10)` means a worker is not scheduled for at least the requested interval; the actual wake time can be later. These are performance targets to validate on the deployment hardware, not semantic guarantees.

Run the dependency-free microbenchmark in Release mode:

```powershell
dotnet run --project StarEcs/StarEcs.Benchmarks/StarEcs.Benchmarks.csproj -c Release
```
