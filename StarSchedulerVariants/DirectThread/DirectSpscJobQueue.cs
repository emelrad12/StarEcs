using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

internal sealed unsafe class DirectSpscJobQueue : IDisposable
{
    internal const int Capacity = 8;
    internal const int CacheLineSizeInBytes = 64;
    internal const int StorageSizeInBytes = CacheLineSizeInBytes * 4;

    private const int IndexMask = Capacity - 1;
    private const int ItemsOffsetInBytes = CacheLineSizeInBytes * 2;

    private QueueStorage* _storage;

    internal DirectSpscJobQueue()
    {
        _storage = (QueueStorage*)NativeMemory.AlignedAlloc(StorageSizeInBytes, CacheLineSizeInBytes);
        if (_storage == null)
        {
            throw new OutOfMemoryException($"Could not allocate {StorageSizeInBytes} bytes for a direct worker queue.");
        }

        NativeMemory.Clear(_storage, StorageSizeInBytes);
    }

    internal long PublishedSequence
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _storage->ProducerTail;
    }

    internal long CompletedSequence
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Volatile.Read(ref _storage->CompletedHead);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryEnqueue(DirectWorkItem item)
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
    internal bool TryDequeue(out DirectWorkItem item)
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

    ~DirectSpscJobQueue()
    {
        ReleaseStorage();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static DirectWorkItem* GetItems(QueueStorage* storage)
    {
        return (DirectWorkItem*)((byte*)storage + ItemsOffsetInBytes);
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
        [FieldOffset(0)]
        public long ProducerTail;

        [FieldOffset(sizeof(long))]
        public long CachedConsumerHead;

        [FieldOffset(CacheLineSizeInBytes)]
        public long ConsumerHead;

        [FieldOffset(CacheLineSizeInBytes + sizeof(long))]
        public long CachedProducerTail;

        [FieldOffset(CacheLineSizeInBytes + (2 * sizeof(long)))]
        public long CompletedHead;
    }
}
