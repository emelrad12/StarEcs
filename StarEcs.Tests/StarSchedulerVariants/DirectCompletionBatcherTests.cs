using StarEcs.StarSchedulerVariants.DirectThread;

namespace StarEcs.Tests.StarSchedulerVariants;

[TestClass]
public sealed unsafe class DirectCompletionBatcherTests
{
    [TestMethod]
    public void ConsecutiveCompletionsUseOneDeferredCounterUpdate()
    {
        var remainingJobs = 100;
        var batcher = new DirectCompletionBatcher();

        for (var job = 0; job < 100; job++)
        {
            batcher.Prepare(&remainingJobs);
            batcher.RecordCompletion();
        }

        Assert.AreEqual(100, remainingJobs);
        Assert.AreEqual(100, batcher.PendingCompletions);

        batcher.Flush();

        Assert.AreEqual(0, remainingJobs);
        Assert.AreEqual(0, batcher.PendingCompletions);
    }

    [TestMethod]
    public void ChangingCompletionPointerFlushesThePreviousBatch()
    {
        var firstRemainingJobs = 2;
        var secondRemainingJobs = 1;
        var batcher = new DirectCompletionBatcher();

        batcher.Prepare(&firstRemainingJobs);
        batcher.RecordCompletion();
        batcher.Prepare(&firstRemainingJobs);
        batcher.RecordCompletion();

        batcher.Prepare(&secondRemainingJobs);

        Assert.AreEqual(0, firstRemainingJobs);
        Assert.AreEqual(1, secondRemainingJobs);

        batcher.RecordCompletion();
        batcher.Flush();

        Assert.AreEqual(0, secondRemainingJobs);
    }
}
