namespace StarEcs.Scheduling;

/// <summary>
/// Lets one worker sleep when it has no work, and producers wake it. A worker calls <see cref="BeginWait"/>, looks for work once more, and then sleeps in
/// <see cref="Wait"/>, or calls <see cref="EndWait"/> when it found some. A producer publishes its work first and then calls <see cref="SignalIfWaiting"/>.
/// <para>
/// Each side writes, then reads what the other writes, with a full fence between the two. Without both fences a processor may do the read before others see the
/// write, and then neither side sees the other: the worker finds no work and the producer sees no wait, so the worker sleeps with work published. With them, the
/// worker finds the work or the producer wakes it.
/// </para>
/// </summary>
internal sealed class WorkerWakeSignal : IDisposable
{
    private readonly ManualResetEventSlim _wake = new(false, spinCount: 0);
    private int _isWaiting;

    /// <summary>Announces that the worker is about to sleep.</summary>
    internal void BeginWait()
    {
        Interlocked.Exchange(ref _isWaiting, 1);
        _wake.Reset();
    }

    /// <summary>Sleeps until a producer wakes the worker, for at most <paramref name="milliseconds"/>, and ends the wait. Returns whether a producer did.</summary>
    internal bool Wait(int milliseconds)
    {
        var woken = _wake.Wait(milliseconds);
        EndWait();
        return woken;
    }

    /// <summary>Ends a wait whose worker found something to do instead of sleeping.</summary>
    internal void EndWait() => Volatile.Write(ref _isWaiting, 0);

    /// <summary>Wakes the worker if it sleeps or is about to; the caller has published work for it.</summary>
    internal void SignalIfWaiting()
    {
        Interlocked.MemoryBarrier();
        if (Volatile.Read(ref _isWaiting) != 0) Signal();
    }

    /// <summary>Wakes the worker, now or as soon as it sleeps.</summary>
    internal void Signal() => _wake.Set();

    public void Dispose() => _wake.Dispose();
}
