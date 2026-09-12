using StarEcs.StarSchedulerInternals;

namespace StarEcs.Tests.StarScheduler;

[TestClass]
public sealed unsafe class QueuedJobTests
{
    private static void NoOp(int start, int end, nint context)
    {
    }

    [TestMethod]
    public void QueuedJobIsExactlyThirtyTwoBytes()
    {
        Assert.AreEqual(32, sizeof(QueuedJob));
    }

    [TestMethod]
    public void QueuedJobStoresRangeCallbackContextAndCompletionPointer()
    {
        var remainingJobs = 1;
        var job = new QueuedJob(10, 20, &NoOp, 42, &remainingJobs);

        Assert.AreEqual(10, job.Start);
        Assert.AreEqual(20, job.End);
        Assert.AreEqual((nint)42, job.Context);
        Assert.AreEqual((nint)(&remainingJobs), (nint)job.RemainingJobs);
    }
}
