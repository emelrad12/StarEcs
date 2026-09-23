# StarEcs scheduler

`StarEcs.Scheduling` can be used without the ECS runtime. Initialize its single static scheduler before submitting work, then shut it down on the initializing thread:

```csharp
Scheduler.Initialize();
try
{
    Scheduler.ParallelFor(0, count, index => Process(index));
    JobHandle job = Scheduler.ParallelForEachAsync(items, item => Process(item));
    await job; // job.Complete() also waits and reports failures
}
finally
{
    Scheduler.Dispose();
}
```

`ParallelFor` and `ParallelForEach` block. Their `Async` counterparts return an awaitable, eight-byte `JobHandle` without waiting. A handle can be consumed once by either `Complete()` or `await`; copies become invalid after consumption. The default handle is already complete. Array iteration uses indexed ranges. Other `IEnumerable<T>` sources use dynamic partitions without materializing the sequence.

The default mode starts workers automatically. `Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded)` runs callbacks inline; `MultiThreaded` is the other configured mode. ECS users call `Ecs.Initialize()` instead, which initializes this same scheduler. `Ecs.Dispose()` shuts it down after every world is closed.

The scheduler publishes contiguous ranges to direct worker mailboxes from its initializing thread and uses a shared concurrent queue for overflow and other producers. Idle workers can steal untouched range tails. All jobs, including generated ECS queries, use `ScheduleRange` with an `IRangeJob` payload and a `JobGroup` for completion, failures, and lifetime. Callbacks must not wait for nested scheduler or ECS jobs.
