using System.Runtime.CompilerServices;

namespace StarEcs.StarSchedulerInternals;

internal sealed class RoundRobinDispatcher
{
    private readonly SpscJobQueue[] _queues;
    private int _nextQueueIndex;

    internal RoundRobinDispatcher(SpscJobQueue[] queues)
    {
        ArgumentNullException.ThrowIfNull(queues);
        if (queues.Length == 0)
        {
            throw new ArgumentException("At least one queue is required.", nameof(queues));
        }

        _queues = queues;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryEnqueue(StarWorkItem item)
    {
        var queues = _queues;
        var queueCount = queues.Length;
        var startIndex = _nextQueueIndex;

        for (var offset = 0; offset < queueCount; offset++)
        {
            var queueIndex = startIndex + offset;
            if (queueIndex >= queueCount)
            {
                queueIndex -= queueCount;
            }

            if (!queues[queueIndex].TryEnqueue(item))
            {
                continue;
            }

            queueIndex++;
            _nextQueueIndex = queueIndex == queueCount ? 0 : queueIndex;
            return true;
        }

        return false;
    }
}
