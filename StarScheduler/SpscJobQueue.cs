using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerInternals;

/// <summary>
/// A fixed-size, single-producer/single-consumer queue. The producer and consumer
/// cursors live on separate cache lines and cache the cursor owned by the other side.
/// </summary>
internal sealed unsafe class SpscJobQueue : IDisposable
{
    internal const int Capacity = 8;
    internal const int CacheLineSizeInBytes = 64;
    internal const int StorageSizeInBytes = CacheLineSizeInBytes * 4;

    private const int IndexMask = Capacity - 1;
    private const int ItemsOffsetInBytes = CacheLineSizeInBytes * 2;

    private QueueStorage* _storage;

    internal SpscJobQueue()
    {
        _storage = (QueueStorage*)NativeMemory.AlignedAlloc(StorageSizeInBytes, CacheLineSizeInBytes);
        if (_storage == null)
        {
            throw new OutOfMemoryException($"Could not allocate {StorageSizeInBytes} bytes for a worker queue.");
        }

        NativeMemory.Clear(_storage, StorageSizeInBytes);
    }

    internal ulong StorageAddress => (ulong)_storage;

    /// <summary>The number of items published by the producer.</summary>
    internal long PublishedSequence
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _storage->ProducerTail;
    }

    /// <summary>The number of items whose callbacks have returned.</summary>
    internal long CompletedSequence
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Volatile.Read(ref _storage->CompletedHead);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryEnqueue(StarWorkItem item)
    {
        var storage = _storage;
        var producerTail = storage->ProducerTail;
        var cachedConsumerHead = storage->CachedConsumerHead;

        if (producerTail - cachedConsumerHead >= Capacity)
        {
            cachedConsumerHead = Volatile.Read(ref storage->ConsumerHead);
            storage->CachedConsumerHead = cachedConsumerHead;

            if (producerTail - cachedConsumerHead >= Capacity)
            {
                return false;
            }
        }

        GetItems(storage)[producerTail & IndexMask] = item;
        Volatile.Write(ref storage->ProducerTail, producerTail + 1);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryDequeue(out StarWorkItem item)
    {
        var storage = _storage;
        var consumerHead = storage->ConsumerHead;
        var cachedProducerTail = storage->CachedProducerTail;

        if (consumerHead == cachedProducerTail)
        {
            cachedProducerTail = Volatile.Read(ref storage->ProducerTail);
            storage->CachedProducerTail = cachedProducerTail;

            if (consumerHead == cachedProducerTail)
            {
                item = default;
                return false;
            }
        }

        item = GetItems(storage)[consumerHead & IndexMask];
        Volatile.Write(ref storage->ConsumerHead, consumerHead + 1);
        return true;
    }

    /// <summary>
    /// Publishes completion after the consumer has finished executing its current item.
    /// Only the queue's single consumer may call this method.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void MarkCompleted()
    {
        var storage = _storage;
        Volatile.Write(ref storage->CompletedHead, storage->CompletedHead + 1);
    }

    public void Dispose()
    {
        ReleaseStorage();
        GC.SuppressFinalize(this);
    }

    ~SpscJobQueue()
    {
        ReleaseStorage();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static StarWorkItem* GetItems(QueueStorage* storage)
    {
        return (StarWorkItem*)((byte*)storage + ItemsOffsetInBytes);
    }

    private void ReleaseStorage()
    {
        var storage = _storage;
        _storage = null;

        if (storage != null)
        {
            NativeMemory.AlignedFree(storage);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = StorageSizeInBytes)]
    private struct QueueStorage
    {
        // Written by the producer, read by the consumer.
        [FieldOffset(0)]
        public long ProducerTail;

        // Accessed only by the producer.
        [FieldOffset(sizeof(long))]
        public long CachedConsumerHead;

        // Written by the consumer, read by the producer.
        [FieldOffset(CacheLineSizeInBytes)]
        public long ConsumerHead;

        // Accessed only by the consumer.
        [FieldOffset(CacheLineSizeInBytes + sizeof(long))]
        public long CachedProducerTail;

        // Written by the consumer after execution, read by the producer when waiting.
        [FieldOffset(CacheLineSizeInBytes + (2 * sizeof(long)))]
        public long CompletedHead;

        // Two cache lines beginning at offset 128 contain eight 16-byte items.
    }
}
