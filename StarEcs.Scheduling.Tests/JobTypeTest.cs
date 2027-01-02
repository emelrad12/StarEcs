using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Scheduling.Tests;

public class JobTypeTest
{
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

    private readonly struct DisposableJob : IRangeJob, IDisposable
    {
        public void ExecuteRange(int start, int end) { }

        public void Dispose() { }
    }

    [TestClass]
    public sealed class CompletePayload
    {
        [TestMethod]
        public void CompletePayload_DisposableJobStruct_DoesNotBoxStruct() => SchedulerScenario.Run(SchedulerThreadingMode.SingleThreaded, group =>
        {
            Assert.AreEqual(0, Allocations.LeastOf(() => Scheduler.ScheduleRange(group, new DisposableJob(), 0, 1, JobWeightHint.Tiny).Complete()));
        });
    }
}
