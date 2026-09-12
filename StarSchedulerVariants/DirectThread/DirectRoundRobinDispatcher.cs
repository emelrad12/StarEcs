using System.Runtime.CompilerServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

internal sealed class DirectRoundRobinDispatcher
{
    private readonly DirectSpscJobQueue[] _queues;
    private int _nextQueueIndex;

    internal DirectRoundRobinDispatcher(DirectSpscJobQueue[] queues)
    {
        _queues = queues;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryEnqueue(DirectWorkItem item, out int acceptedQueueIndex)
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

            acceptedQueueIndex = queueIndex;
            queueIndex++;
            _nextQueueIndex = queueIndex == queueCount ? 0 : queueIndex;
            return true;
        }

        acceptedQueueIndex = -1;
        return false;
    }
}
