namespace StarEcs.TestSupport;

/// <summary>Measures what code allocates, whatever else the process does meanwhile.</summary>
public static class Allocations
{
    private const int MostRounds = 100;

    /// <summary>
    /// The fewest bytes that <paramref name="action"/> allocated in one of many rounds, which end with the first that allocated none. What it always allocates is in all of them. What comes
    /// from elsewhere is in few: the scheduler makes its job records in blocks, each when the first job needs it, and a garbage collection can count the unused rest of a thread's buffer.
    /// </summary>
    /// <param name="action">What is measured.</param>
    /// <param name="afterEach">What each round does after it, unmeasured.</param>
    /// <param name="read">Reads the bytes allocated so far, those of this thread unless something else is asked for.</param>
    public static long LeastOf(Action action, Action? afterEach = null, Func<long>? read = null)
    {
        read ??= GC.GetAllocatedBytesForCurrentThread;
        long least = long.MaxValue;
        for (int round = 0; round < MostRounds && least != 0; round++)
        {
            long before = read();
            action();
            least = Math.Min(least, read() - before);
            afterEach?.Invoke();
        }

        return least;
    }
}
