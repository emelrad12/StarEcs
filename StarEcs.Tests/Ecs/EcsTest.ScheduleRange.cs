using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Scheduling;
using StarEcs.TestSupport;

namespace StarEcs.Tests.Ecs;

public sealed partial class EcsTest
{
    /// <summary>Jobs of a program's own among those of a world.</summary>
    [TestClass]
    public sealed class ScheduleRange
    {
        private const int Count = 10_000;

        [TestMethod]
        public void ScheduleRange_ActiveWorld_RunsEveryIndexOnce()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<IndexWorld>();
            var runs = new int[Count];

            global::StarEcs.Ecs.ScheduleRange<IndexWorld, CountingJob>(new CountingJob(runs), Count, JobWeightHint.Huge).Complete();

            Assert.IsTrue(runs.All(times => times == 1));
        }

        [TestMethod]
        public void ScheduleRange_WorldDisposedWhileItRuns_IsDoneBefore()
        {
            var world = global::StarEcs.Ecs.CreateWorld<DisposedWorld>();
            var runs = new int[Count];

            var job = new HeldUntilClosedJob(runs, Environment.CurrentManagedThreadId, WorldState<DisposedWorld>.Jobs);
            _ = global::StarEcs.Ecs.ScheduleRange<DisposedWorld, HeldUntilClosedJob>(job, Count, JobWeightHint.Huge);
            world.Dispose();
            int[] done = [.. runs];

            Assert.IsTrue(done.All(times => times == 1));
        }

        [TestMethod]
        public void ScheduleRange_WorldThatIsNotActive_ThrowsInvalidOperation() =>
            Assert.ThrowsExactly<InvalidOperationException>(() => global::StarEcs.Ecs.ScheduleRange<MissingWorld, CountingJob>(new CountingJob([]), 1, JobWeightHint.Tiny));

        [TestMethod]
        public void ScheduleRange_NoIndex_ThrowsArgumentOutOfRange()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<EmptyRangeWorld>();

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => global::StarEcs.Ecs.ScheduleRange<EmptyRangeWorld, CountingJob>(new CountingJob([]), 0, JobWeightHint.Tiny));
        }

        private readonly struct CountingJob(int[] runs) : IRangeJob
        {
            public void ExecuteRange(int start, int end)
            {
                for (int index = start; index < end; index++) Interlocked.Increment(ref runs[index]);
            }
        }

        /// <summary>Runs on until a while after its group was closed, on every thread but the one that scheduled it, which runs a range before it goes on.</summary>
        private readonly struct HeldUntilClosedJob(int[] runs, int scheduler, JobGroup jobs) : IRangeJob
        {
            public void ExecuteRange(int start, int end)
            {
                if (Environment.CurrentManagedThreadId != scheduler)
                {
                    jobs.WaitUntilClosed();
                    // Time for a disposal that does not wait to return. If a busy computer needs more, such a mistake goes unnoticed, but nothing fails without one.
                    Thread.Sleep(50);
                }

                new CountingJob(runs).ExecuteRange(start, end);
            }
        }

        private readonly struct IndexWorld : IWorld;

        private readonly struct DisposedWorld : IWorld;

        private readonly struct MissingWorld : IWorld;

        private readonly struct EmptyRangeWorld : IWorld;
    }
}
