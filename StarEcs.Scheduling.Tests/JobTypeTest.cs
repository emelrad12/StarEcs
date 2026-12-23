using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public class JobTypeTest
{
    [TestClass]
    public sealed unsafe class Id
    {
        [TestMethod]
        public void Id_DisposableAndPlainPayload_OnlyTheDisposableHasACompletion()
        {
            Assert.IsTrue(JobTypes.Get(JobType<DisposableJob>.Id).CompletePayload != null);
            Assert.IsTrue(JobTypes.Get(JobType<AdaptedJob>.Id).CompletePayload == null);
        }

        [TestMethod]
        public void Id_AdapterAndAdaptedJob_ShareTheNameButNotTheId()
        {
            var adapted = JobType<AdaptedJob>.Id;
            var adapter = JobType<AdapterJob<AdaptedJob>>.Id;

            Assert.AreNotEqual(adapted, adapter);
            Assert.AreEqual(JobTypes.Get(adapted).NameId, JobTypes.Get(adapter).NameId);
        }
    }

    [TestClass]
    public sealed unsafe class Register
    {
        [TestMethod]
        public void Register_FromManyThreads_KeepsEveryEntry()
        {
            const int threadCount = 8;
            const int typesPerThread = 100;
            var ids = new int[threadCount * typesPerThread];
            SchedulerScenario.OnThreads(threadCount, thread =>
            {
                for (var type = 0; type < typesPerThread; type++)
                {
                    var name = (thread * typesPerThread) + type;
                    ids[name] = JobTypes.Register(new(null, null, name));
                }
            });

            Assert.HasCount(ids.Length, ids.Distinct());
            for (var name = 0; name < ids.Length; name++) Assert.AreEqual(name, JobTypes.Get(ids[name]).NameId);
        }
    }

    private readonly struct AdaptedJob : IRangeJob
    {
        public void ExecuteRange(int start, int end) { }
    }

    private readonly struct DisposableJob : IRangeJob, IDisposable
    {
        public void ExecuteRange(int start, int end) { }

        public void Dispose() { }
    }

    [JobNameFromTypeArgument(0)]
    private readonly struct AdapterJob<TJob> : IRangeJob where TJob : struct
    {
        public void ExecuteRange(int start, int end) { }
    }

    [TestClass]
    public sealed class CompletePayload
    {
        [TestMethod]
        public void CompletePayload_DisposableJobStruct_DoesNotBoxStruct() => SchedulerScenario.Run(SchedulerThreadingMode.SingleThreaded, group =>
        {
            Scheduler.ScheduleRange(group, new DisposableJob(), 0, 1, JobWeightHint.Tiny).Complete();

            var before = GC.GetAllocatedBytesForCurrentThread();
            Scheduler.ScheduleRange(group, new DisposableJob(), 0, 1, JobWeightHint.Tiny).Complete();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.AreEqual(0, allocated);
        });
    }
}
