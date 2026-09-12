using System.Collections.Concurrent;

namespace StarEcs.StarSchedulerInternals;

/// <summary>
/// Allocates only after a callback has already thrown. The normal scheduling and
/// completion paths never add an entry.
/// </summary>
internal sealed class ExceptionRegistry
{
    private readonly ConcurrentDictionary<nint, ExceptionBucket> _exceptions = new();

    internal void Record(nint completionAddress, Exception exception)
    {
        var bucket = _exceptions.GetOrAdd(completionAddress, static _ => new());
        bucket.Add(exception);
    }

    internal void ThrowIfAny(nint completionAddress)
    {
        if (!_exceptions.TryRemove(completionAddress, out var bucket))
        {
            return;
        }

        throw new AggregateException(bucket.CopyExceptions());
    }

    private sealed class ExceptionBucket
    {
        private readonly Lock _lock = new();
        private readonly List<Exception> _exceptions = [];

        internal void Add(Exception exception)
        {
            lock (_lock)
            {
                _exceptions.Add(exception);
            }
        }

        internal Exception[] CopyExceptions()
        {
            lock (_lock)
            {
                return _exceptions.ToArray();
            }
        }
    }
}
