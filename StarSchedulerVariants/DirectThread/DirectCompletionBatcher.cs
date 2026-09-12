using System.Runtime.CompilerServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

internal unsafe struct DirectCompletionBatcher
{
    private int* _remainingJobs;
    private int _pendingCompletions;

    internal readonly int PendingCompletions => _pendingCompletions;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Prepare(int* remainingJobs)
    {
        if (_remainingJobs == remainingJobs)
        {
            return;
        }

        Flush();
        _remainingJobs = remainingJobs;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void RecordCompletion()
    {
        _pendingCompletions++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Flush()
    {
        var pendingCompletions = _pendingCompletions;
        if (pendingCompletions == 0)
        {
            return;
        }

        var remainingJobs = _remainingJobs;
        _pendingCompletions = 0;
        _remainingJobs = null;
        Interlocked.Add(ref *remainingJobs, -pendingCompletions);
    }
}
