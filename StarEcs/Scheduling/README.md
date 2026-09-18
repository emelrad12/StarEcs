# Scheduler

There is one scheduler and one worker implementation. `SchedulerFeatures`
selects its queue behavior:

- `SingleThreaded`: `TrySchedule` executes the submitted range immediately on
  the calling thread and creates no workers. It cannot be combined with queue
  modes.
- `Direct`: workers use fixed-capacity private mailboxes. `TrySchedule` returns
  `false` when the next mailbox slot is occupied, preserving direct backpressure.
- `Concurrent`: all workers consume one shared `ConcurrentQueue`; scheduling is
  multi-producer and always accepts valid jobs.
- `Direct | Concurrent`: scheduling tries the direct mailboxes first, then puts
  overflow in the shared queue. Direct workers also drain that queue when their
  mailbox is empty.

`RunRange` is the synchronous ECS path. It creates at most one initial
contiguous range per worker instead of one queue entry per chunk. A range
callback may be invoked repeatedly for smaller contiguous slices and must treat
each slice independently. Each call supplies its own `stealPollInterval`, which
defaults to 32 indices. In concurrent or combined mode, an idle thread requests
work and an executing range donates half of its untouched tail through the
shared queue. Direct-only mode keeps its original private-mailbox behavior and
therefore does not donate ranges.

At least one feature is required. On supported asymmetric AMD 3D V-Cache CPUs,
one physical core in the 3D-cache CCD is reserved for the creating thread. One
worker is created per remaining logical processor: 3D-cache workers get direct
mailboxes and workers in the other CCD are concurrent-only. Direct-only keeps
the old 3D-cache restriction; concurrent-only remains unrestricted.
