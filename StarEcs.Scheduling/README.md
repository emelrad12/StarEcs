# StarEcs scheduler

`StarEcs.Scheduling` can be used without the ECS runtime. Initialize its single static scheduler before submitting work, then shut it down on the initializing thread:

```csharp
Scheduler.Initialize();
try
{
    Scheduler.ParallelFor(0, count, index => Process(index));
    JobHandle job = Scheduler.ParallelForEachAsync(items, item => Process(item), JobWeightHint.Large);
    job.Complete(); // waits, helping with queued work, and reports failures
}
finally
{
    Scheduler.Dispose();
}
```

`ParallelFor` and `ParallelForEach` block. Their `Async` counterparts return an eight-byte `JobHandle` without waiting; it cannot be awaited. `Complete()` waits for the job and reports its failures as an `AggregateException`. Handles are not consumed: every copy reports completion once the job has finished, and `Complete()` can be called any number of times. A failure is reported once, by the first of `Complete()` on any copy, `JobGroup.ThrowPendingFailures()` and group completion; later observers see success. The default handle is already complete. Array iteration uses indexed ranges. Other `IEnumerable<T>` sources use dynamic partitions without materializing the sequence.

Each job declares how long all of its work takes on one thread with a `JobWeightHint`: `Tiny` about 0.5 us, `Small` 8 us, `Medium` 60 us, `Large` 600 us and `Huge` 5 ms, which is the default. The weight sets how many contiguous ranges the job starts with, at most one per thread, and how often a busy worker checks for steal requests. The calling thread runs the first range itself before `ScheduleRange` or the `Async` loop returns, so a job left with one range has finished by then. Nothing is measured at runtime.

The default mode starts workers automatically. `Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded)` runs callbacks inline; `MultiThreaded` is the other configured mode. ECS users call `Ecs.Initialize(settings)` instead, which initializes this same scheduler. `Ecs.Dispose()` shuts it down after every world is closed.

The scheduler publishes contiguous ranges to direct worker mailboxes from its initializing thread and uses a bounded concurrent queue of 4,096 work items for overflow and other producers; a producer that finds it full runs the range itself. Idle workers can steal untouched range tails. All jobs, including generated ECS queries, use `ScheduleRange` with an `IRangeJob` payload and a `JobGroup` for completion, failures, and lifetime. At most 4,096 jobs of one type, and 4,096 jobs in all, can be in flight; running out throws. A callback may wait for a job it started itself, but never for one another thread started: a range of that job can sit in the mailbox of the very worker that waits, which then waits forever.

The scheduler takes no lock: completion, pools, the work queue, job groups and its lifecycle use atomic operations only. Only idle workers sleep, on a `ManualResetEventSlim`; a thread waiting in `Complete()` spins and then yields, but never sleeps.
