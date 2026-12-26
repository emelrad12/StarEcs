# Scheduler

`StarEcs.Scheduling` runs range jobs on a fixed set of worker threads without locks. Every StarEcs job, including generated ECS queries, goes through it, and it works without the ECS runtime. It owns the workers, the pooled job records, the work queues, the affinity plan and the profiler. It knows nothing about worlds or components. Query generation is in [queries.md](queries.md), the update graph in [updates.md](updates.md), and the CPU baseline check in [architecture.md](architecture.md).

## Public API

| Member | Behaviour |
|---|---|
| `Scheduler.Initialize()` / `Initialize(SchedulerThreadingMode)` | Starts the single static scheduler. `MultiThreaded` is the default; `SingleThreaded` runs every range on the calling thread. Refuses a CPU without the x86-64-v3 baseline. |
| `Scheduler.Dispose()` | Stops it. Must run on the initializing thread, with every job group closed. |
| `ParallelFor`, `ParallelForEach` | Block until the loop finishes. |
| `ParallelForAsync`, `ParallelForEachAsync` | Return a `JobHandle` without waiting. |
| `ScheduleRange<TJob>(group, job, start, end, weight)` | The primitive the rest use. `TJob` is a struct implementing `IRangeJob`. |
| `CreateJobGroup()` | A `JobGroup` owning a set of jobs' completion and failures. |
| `JobGroup.Complete()`, `CompleteAndClose()`, `ThrowPendingFailures()` | Wait for the group, close it, or report unreported failures. |
| `JobHandle.Complete()`, `IsCompleted` | Wait for one job and report its failure. |

`Ecs.Initialize(settings)` starts this scheduler in `MultiThreaded` mode, `Ecs.Initialize(settings, mode)` in the mode it is given, and `Ecs.Dispose` stops it after every world is closed. Each ECS world owns one `JobGroup`.

Array loops use indexed ranges. Other `IEnumerable<T>` sources use the framework's dynamic partitioner, with one ticket per thread, so the sequence is never materialized (see [Known exceptions](#no-heavy-synchronization)).

Handles are not consumed. A `JobHandle` is eight bytes holding the job id. Every copy reports completion once the job finishes, and `Complete()` can be called repeatedly. A failure is reported once, by the first `Complete()` on any copy, by `JobGroup.ThrowPendingFailures()`, or by group completion; later observers see success. `ScheduleRange` calls `ThrowPendingFailures()` on its group first, and so does a world's checked operations, so a world reports an earlier failure at its next scheduling call or checked operation.

A callback may start a job and call `Complete()` on it. The waiter runs shared-queue work meanwhile, so this does not deadlock, but a waiting callback can run another job's slow range before it returns.

A callback must not wait for a job that another thread started. The initializing thread puts ranges into worker mailboxes. Only the worker that owns a mailbox takes them out, or the initializing thread while it waits for that very job, and a worker does not look into its mailbox while it waits. A callback can therefore wait forever for a range in its own worker's mailbox.

## Job model

A job is a `JobState`: one rental of a pooled `JobRecord`. The handle id is `(generation << 32) | (index + 1)`, never zero. The record is 40 bytes. It holds the count of ranges still to finish (`RemainingRanges`, starting at one for the publisher), the payload index, the job type id, the mailbox positions the producer tried, the owning group, and a lock-free stack of exceptions (`JobFailure`). What every job of a type shares, its payload functions and profiler name id, is stored once in the `JobTypes` table under that id. The function that runs a range travels in the work item, so running one takes a single indirect call.

Each job record and each payload type has a `SlotPool<T>` of 4,096 slots. Exhausting one throws `InvalidOperationException`.

Scheduling checks that its group is open, rents a payload and a record (refused when either pool is full, with nothing changed), counts the job in its group, publishes its ranges (each adds one to `RemainingRanges`), then drops the publisher's own count. The thread whose range decrement reaches zero finishes the job: it disposes the payload if it is `IDisposable` (lazy-loop enumerators are disposed this way), clears it, advances the generation and returns the record to its pool. A handle sees `IsCompleted` once the generation differs. If the generation would wrap, the record retires.

A range that throws records the exception and still finishes, so the job's other ranges run; the rest of that range stops. When the last range finishes with failures, the record enters `Failed` and stays rented until one observer claims the failure with a compare-exchange. The group's count is released at that point, so `JobGroup.Complete()` does not wait for the claim. The observer that claims the failure combines the recorded exceptions, so a finishing worker never builds an `AggregateException`.

## Job groups

A `JobGroup` is one state word: active job count in the low 31 bits, a closed bit in the sign bit. Registering on a closed group throws `ObjectDisposedException`. `CompleteAndClose()` sets the closed bit, waits for the count to reach zero, reports unreported failures and releases the group from the scheduler's lifecycle count. `Scheduler.Dispose()` refuses to run while any custom group is open.

There is no declared job dependency graph. A job that needs another calls `Complete()` on its handle. Stage ordering for updates is a separate compiled graph in [updates.md](updates.md).

## Splitting a job

`JobSplit` in `StarEcs.Scheduling/JobWeightHint.cs` turns a weight into a range count and a steal-poll interval. `SchedulerEngine.PublishRange` cuts the indices into contiguous ranges of nearly equal length. The calling thread publishes ranges `1..n-1` first so workers start while it prepares range 0, then runs range 0 itself before the call returns. A job that comes out as one range runs entirely on the caller and needs no polling.

Ranges go to direct mailboxes only when the publisher is the initializing thread: the first `min(n - 1, DirectWorkerCount)` ranges. Every other range goes to the shared queue.

## Workers

- `MultiThreaded` starts one worker for each logical processor (`Environment.ProcessorCount`), each a background thread named `Scheduler Worker N`. With an affinity plan the plan sets the number instead: its direct workers plus its concurrent-only workers. `SingleThreaded` starts none, so every range runs inline.
- `AvailableThreads` is the worker count, plus the calling thread unless it is a worker. Splitting uses it.
- Each worker records its engine in a `[ThreadStatic]` field and attaches a profiler lane.

The loop in `SchedulerWorker.RunScheduler`: take work (own mailbox, then the shared queue) and run it. With none, raise the steal request and check the stop flag. Spin with `Pause` for about one millisecond, then sleep on a `ManualResetEventSlim` for at most 10 ms. Producers signal only sleeping workers. With an affinity plan, shared-queue wakes go only to the concurrent-only workers.

`WorkerWakeSignal` keeps a publication from being lost between the two. The worker announces its wait and then looks for work once more; the producer publishes and then looks for the wait. Each side has a full fence between its write and its read, because x86 lets a processor read before its own earlier write is seen by others, and then both could miss each other. So the worker finds the work or the producer wakes it, and the 10 ms limit is not what delivers a wake.

## Mailboxes and the shared queue

**Direct mailboxes.** Each direct worker owns 8 slots (`DirectMailboxes.Capacity`), each 40 bytes, aligned to a cache line. `DirectMailboxes` deals publications round-robin over `8 × workers` positions: position `p` is worker `p % workers`, slot `p / workers`. A full slot refuses and the range goes to the shared queue. A slot holds the job id as its context (zero when empty); a worker takes a range with a compare-exchange that clears the context. Only the initializing thread writes mailboxes. While it waits, it can claim its own job's unstarted mailbox ranges (`RunUnstartedDirectRanges`), so they do not wait behind a busy worker.

**Shared queue.** `BoundedQueue<SchedulerWorkItem>` is a bounded MPMC ring of 4,096 items with per-cell sequence numbers and one compare-exchange per claim. It never grows. A producer that finds it full runs the item itself, so a full queue slows the producer instead of failing.

**Detached items.** `QueueDetached` queues a function pointer and context with no job record. It runs on a worker, or on the caller when the queue is full or the scheduler is single-threaded. The function must not throw and allocates nothing.

## Work stealing and steal churn

Steal requests are one engine-wide `int`, `_stealRequested`. Every idle worker sets it on each pass of its idle loop, as does every thread waiting in `CompletionWaiter`. A busy range runs in blocks of the poll interval and reads the flag after each block (`ExecuteStealable`). When the flag is set and at least two poll intervals remain, `DonateTail` clears it with `Interlocked.Exchange`, moves the upper half of the remaining indices to the shared queue and wakes a worker. If the queue is full, the donor keeps the tail. With fewer than two poll intervals remaining, the flag stays set for a busier range.

That two-interval floor is the only check on donation size. **Known limit:** requests are not throttled to once per idle episode, the flag shares a cache line with hot engine fields, and no check compares a donation's cost with the work it moves. A query over one million slots that matches nothing took about 2.6 µs single-threaded and about 26 µs multi-threaded on a 30-worker machine; turning donation off removed the cost. The fix is in [Not built yet](#not-built-yet).

## Completion and waiting

`JobHandle.Complete()`, `JobGroup.Complete()` and update ticks use `CompletionWaiter`. Each step: if the calling thread has an engine (any thread while the scheduler runs), run one shared-queue item if available; otherwise raise the steal request. Then spin with `Pause` for about one millisecond and `Thread.Yield()` thereafter. The waiter never sleeps and never locks, so a waiting caller keeps its core busy until the job finishes. `JobState.Complete` also claims a failure when the record reports `Failed`, and pauses while another observer is reporting.

## No heavy synchronization

The rule covers the scheduler, the ECS runtime, the update runtime and the generator's emitted code.

- **Banned:** `lock` statements, `System.Threading.Lock`, `Monitor`, `Mutex`, `Semaphore`, `SemaphoreSlim`, `ReaderWriterLock(Slim)` and `SpinLock`, and framework types that lock on a hot path.
- **Allowed:** `Interlocked` and `Volatile` operations, compare-exchange loops and structures built from them. `ManualResetEventSlim` only for an idle worker to sleep.

Reasons: a contended lock costs more than a cheap range, and a blocked lock holder stalls every thread that needs the lock, including threads that would otherwise run queued work.

`HeavySynchronizationTest` (`StarEcs.Scheduling.Tests`) scans the IL of every method and field in `StarEcs.Scheduling` for the banned types; a `lock` compiles to `Monitor` or `Lock` calls, so it is caught too.

**Known exceptions.** The lazy `ParallelForEach` path uses `Partitioner.Create(source).GetDynamicPartitions()`, whose `MoveNext` the framework serializes with a lock. The scan cannot see it. Outside the scheduler, `StarEcs/Ecs/Ecs.cs`, `PendingSpawns.cs`, `WorldRuntime.cs` and `Storage.cs` still lock their lifecycle code, and `UpdateContext` stores values in a `ConcurrentDictionary`. These are open work.

## Weight hints

A `JobWeightHint` is the expected single-threaded runtime of the whole job: for a query, its callback over every matched entity; for a loop, the whole loop. The scheduler reads only the number.

| Weight | Nanoseconds | Notes |
|---|---:|---|
| `Tiny` | 500 | About 0.5 µs; runs on the calling thread. |
| `Small` | 8,000 | About 8 µs. |
| `Medium` | 60,000 | About 60 µs. |
| `Large` | 600,000 | About 600 µs. |
| `Huge` | 5,000,000 | About 5 ms or more. The default. |

`JobSplit.Runtime` is the only place a weight is read. Two constants drive the split: `HandoffNanoseconds = 300`, the cost of giving a range to another thread, and `PollNanoseconds = 1,000`, the work a range does between steal checks. For runtime `T` and `threads` available threads:

- **Ranges:** `clamp(round(sqrt(T / 300)), 1, min(threads, length))`, which minimizes `T / ranges + 300 × ranges`. On a machine with 45 or more threads, `Small` gives 5 ranges, `Medium` 14, `Large` 45, and `Huge` one per thread.
- **Poll interval:** `max(1, round(1000 × length / T))` indices per block.
- **Donation:** only when at least two poll intervals remain.

Weights do not scale with entity counts, and nothing is measured at runtime. Query weights are set with `[Query(Weight = …)]` and `[VectorizedQuery(Weight = …)]`, described in [queries.md](queries.md).

## Worker-only threading

StarEcs runs work only on scheduler threads. None of `StarEcs`, `StarEcs.Gpu` and `StarEcs.Scheduling` uses the thread pool, `Parallel`, `Task.Run`, `Task.Factory`, `Task.Delay`, `Timer`, `TimeProvider.CreateTimer`, or constructs a `Thread`, except `SchedulerWorker`'s own workers. `StarEcs.Tests/ThreadUseTest.cs` enforces this by scanning IL.

A pool thread competes with pinned workers for cores, and it is never a mailbox consumer, so its work bypasses placement and stealing. A thread waiting for a job runs queued work and never sleeps, because a sleeping waiter would strand the queue behind it.

The one wait that does sleep is `GpuWork.Wait`, for the graphics card. For the scheduler, the thread is then simply busy, as with one long range: other workers go on with the shared queue, and the thread that initialized the scheduler takes back what lies in the mailbox of a busy worker. It cannot deadlock, because the card finishes without any worker. `StarEcs.Gpu` stands below the scheduler and could not run its work anyway.

## Thread affinity

Affinity applies only on Windows, on AMD processors with a 3D V-Cache layout. Other machines get no affinity: all workers are direct and every worker is a wake target.

`SchedulerAffinityDetector` (`StarEcs.Scheduling/SchedulerAffinity.cs`) reads L3 cache and core relationships through `GetLogicalProcessorInformationEx`:

1. The preferred cache is the largest L3 cache, when it is at least 64 MiB and at least twice the smallest.
2. The main thread is pinned to the first physical core that overlaps it.
3. Direct workers are pinned, one logical processor each, to the rest of that cache; `DirectWorkerCount` is capped at its size.
4. Concurrent-only workers take the logical processors of the other caches in the same group.

If no core overlaps the preferred cache, detection throws. The caller's affinity is restored on disposal. A worker that cannot apply its affinity makes `Initialize` throw.

## Profiler

`SchedulerProfiler` records what the workers and the main thread do. Each worker has a lane, in worker order, and the main thread, the one that initialized the scheduler, has the last lane. It needs one because it runs work too: the first range of every job it schedules, queued work while it waits, and an update method when it runs a tick. A span on any other thread is a no-op. Markers come from any thread. Recording is off, live, or capturing; live and capture never overlap.

- **Live.** `StartLive()` gives each lane a ring of 131,072 events. `ReadLive(cursor)` returns events, markers and names newer than a `ProfileCursor`, plus a count of events overwritten before the read. Markers go to a 16,384-entry ring that overwrites its oldest. `StopLive()` ends it.
- **Capture.** `CaptureTicks(rules, ticks, eventsPerWorker)` returns a `ProfileCaptureHandle`. It starts at the next tick of the update profile named `rules` and completes at the end of its last tick. Each lane holds `eventsPerWorker` events. Running out of event or marker space fails the capture, and `GetCapture()` then throws with the failure inside. A job event that overflows throws inside that job's range, and a wait that overflows throws from the call that waited.

A `ProfileEvent` is 24 bytes: start and end timestamps, a name id, a `ProfileEventKind` (`Range`, `Wait`, `Span`, `UpdateMethod`, `NetworkHandler`, `Spinning`, `Sleeping`) and a nesting depth. A worker's idle periods are recorded as `Spinning` and `Sleeping` when the idle state changes. The main thread has no idle loop, so its lane shows nothing between its jobs and waits. `ProfileMarker`s are `TickStart`, `TickEnd`, `StageStart` and `StageEnd`.

Names come from `RegisterName` (a table of 65,536). Register once and keep the result. Job names come from `[JobName("…")]`, or the adapted job's name, or the type name without arity, so the loops appear as `IndexLoop`, `ArrayLoop` and `EnumerableLoop`. Readers copy rings without locks and count what the writer overwrote. With the profiler off, each recording point costs one static read.

```csharp
SchedulerProfiler.StartLive();
ProfileWindow window = SchedulerProfiler.ReadLive(ProfileCursor.Start);
SchedulerProfiler.StopLive();
```

## Rules and invariants

- Create and dispose the scheduler on one thread; mailboxes are written only by that thread.
- Close every `JobGroup` before disposing the scheduler.
- No lock, `Monitor`, lock-taking framework collection or OS wait on a job path.
- A thread that waits for a job keeps helping and never sleeps; a sleeping waiter can strand queued work and deadlock a nested wait. Only waiting for the graphics card sleeps.
- A detached item must not throw; an escaping exception ends the process.
- Changing the constants in `JobSplit` changes every job's split. Measure first.
- Payloads are cleared on recycle, so captured references are released when a job finishes.
- Pools are fixed at 4,096 slots per type; growing them is a design change.

## Code map

- `StarEcs.Scheduling/Scheduler.cs`: `Scheduler`: lifecycle, `ScheduleRange`, `CreateJobGroup`, `QueueDetached`.
- `StarEcs.Scheduling/ParallelLoops.cs`: `Scheduler` loop methods and the `IndexLoop`, `ArrayLoop`, `EnumerableLoop` jobs.
- `StarEcs.Scheduling/SchedulerEngine.cs`: `SchedulerEngine`: worker creation, `PublishRange`, `ExecuteStealable`, `DonateTail`.
- `StarEcs.Scheduling/SchedulerWorker.cs`: `SchedulerWorker`: the worker loop. `WorkerWakeSignal.cs`: `WorkerWakeSignal`: a worker's sleep and its wake. `SchedulerPrimitives.cs`: `SchedulerWorkItem`, `WorkerIdleBackoff`.
- `StarEcs.Scheduling/DirectMailbox.cs`: `DirectMailboxes`, `DirectMailboxSlice`, `DirectJobSlot`.
- `StarEcs.Scheduling/BoundedQueue.cs`: `BoundedQueue<T>`. `SlotPool.cs`: `SlotPool<T>`.
- `StarEcs.Scheduling/JobState.cs`: `JobState`, `JobRecord`, `JobFailure`. `JobTypes.cs`: `JobTypeInfo`, `JobTypes`, `JobType<TJob>`. `JobHandle.cs`: `JobHandle`. `JobGroup.cs`: `JobGroup`.
- `StarEcs.Scheduling/CompletionWaiter.cs`: `CompletionWaiter`.
- `StarEcs.Scheduling/JobWeightHint.cs`: `JobWeightHint`, `JobSplit`. `JobNames.cs`: `JobNameAttribute`, `JobNames`.
- `StarEcs.Scheduling/SchedulerAffinity.cs`: `SchedulerAffinityDetector`, `SchedulerAffinity`.
- `StarEcs.Scheduling/SchedulerProfiler.cs`: `SchedulerProfiler`, `ProfileSpan`. `ProfilerRings.cs`: the event ring, marker buffer and capture buffer. `ProfilerTypes.cs`: `ProfileEvent`, `ProfileMarker`, `ProfileCursor`, `ProfileWindow`, `ProfileCapture`, `ProfileCaptureHandle`.
- `StarEcs.Scheduling/PlatformBaseline.cs`: `PlatformBaseline`, `PlatformBaselineInputs`. `Contracts.cs`: `IRangeJob`, `SchedulerThreadingMode`.

## Testing

- `StarEcs.Scheduling.Tests`: scheduler lifecycle, contracts, engine and stealing behaviour, handles, groups, splitting, loops, queues, pools, names, affinity, profiler, platform baseline, and `HeavySynchronizationTest`.
- `StarEcs.Tests/ThreadUseTest.cs`: the thread-API scan for `StarEcs` and `StarEcs.Scheduling`.
- Performance runs are in the benchmark project; see [benchmarks.md](benchmarks.md).

## Not built yet

- **Steal churn limits.** Throttled requests (once per idle episode), a padded request flag, an adaptive poll block toward about 1 µs of work, and a minimum donation of about 4 µs of estimated work are designed but not built.
- **Lock removal outside the scheduler.** The lazy-enumerable partitioner lock, the ECS lifecycle locks and the `UpdateContext` dictionary are open; the approach for each is undecided.
- **Measured weights.** `JobSplit.Runtime` is the single point a measured runtime would replace. Nothing measures one.
