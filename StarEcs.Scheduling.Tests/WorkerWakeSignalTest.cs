using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

[TestClass]
public sealed class WorkerWakeSignalTest : IDisposable
{
    private readonly WorkerWakeSignal _signal = new();

    public void Dispose() => _signal.Dispose();

    [TestMethod]
    public void Wait_SignalledAfterBeginWait_IsWoken()
    {
        _signal.BeginWait();
        _signal.SignalIfWaiting();

        Assert.IsTrue(_signal.Wait(0));
    }

    [TestMethod]
    public void Wait_NobodySignals_EndsAtItsTimeout()
    {
        _signal.BeginWait();

        Assert.IsFalse(_signal.Wait(1));
    }

    [TestMethod]
    public void SignalIfWaiting_WorkerNotWaiting_LeavesTheNextWaitAlone()
    {
        _signal.SignalIfWaiting();
        _signal.BeginWait();
        _signal.EndWait();
        _signal.SignalIfWaiting();

        Assert.IsFalse(_signal.Wait(0));
    }

    /// <summary>
    /// A producer that publishes to a mailbox while its worker goes to sleep. Whichever is first, the worker finds the range in its last look or the producer wakes
    /// it. A processor may let a thread read before its own earlier write is seen by others, which would let both miss each other in about one race in a hundred.
    /// </summary>
    [TestMethod]
    public unsafe void SignalIfWaiting_PublishingWhileTheWorkerGoesToSleep_NeverLeavesItAsleepWithWork()
    {
        const int races = 1_000_000;
        using var mailboxes = new DirectMailboxes(1);
        var mailbox = mailboxes.GetWorkerSlice(0);
        int started = 0, published = 0, finished = 0, lost = 0;
        var worker = new Thread(() =>
        {
            var random = new Random(1);
            for (var race = 1; race <= races; race++)
            {
                WaitFor(ref started, race);
                Delay(random.Next(60));
                _signal.BeginWait();
                var found = mailbox.TryDequeue(out _);
                WaitFor(ref published, race);
                if (found) _signal.EndWait();
                else
                {
                    if (!_signal.Wait(0)) lost++;
                    mailbox.TryDequeue(out _);
                }

                Volatile.Write(ref finished, race);
            }
        }) { IsBackground = true };
        worker.Start();

        var delay = new Random(2);
        for (var race = 1; race <= races; race++)
        {
            Volatile.Write(ref started, race);
            Delay(delay.Next(260));
            // Nothing may stand between these two, or the write is long done when the signal reads.
            var accepted = mailboxes.TryEnqueue(new SchedulerWorkItem(0, 1, null, 1), out _);
            _signal.SignalIfWaiting();
            Assert.IsTrue(accepted);
            Volatile.Write(ref published, race);
            WaitFor(ref finished, race);
        }

        worker.Join();
        Assert.AreEqual(0, lost, $"The worker slept with a range in its mailbox in {lost} of {races} races.");
    }

    /// <summary>Waits about a nanosecond per step, so the two threads meet at every point of each other's few instructions.</summary>
    private static void Delay(int steps)
    {
        for (; steps > 0; steps--) Thread.SpinWait(0);
    }

    /// <summary>Spins until the other thread reaches <paramref name="race"/>, giving up the processor now and then in case that thread has none.</summary>
    private static void WaitFor(ref int progress, int race)
    {
        for (var spins = 1; Volatile.Read(ref progress) != race; spins++)
            if (spins % 4_096 == 0) Thread.Yield();
    }
}
