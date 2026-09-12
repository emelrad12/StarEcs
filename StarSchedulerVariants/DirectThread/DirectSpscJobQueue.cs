using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.StarSchedulerVariants.DirectThread;

internal sealed unsafe class DirectSpscJobQueue : IDisposable
{
    internal const int DefaultCapacity = 8;
    internal const int CacheLineSizeInBytes = 64;

    private const int ItemsOffsetInBytes = CacheLineSizeInBytes * 2;

    private readonly int _indexMask;
    private readonly nuint _storageSizeInBytes;
    private QueueStorage* _storage;

    internal DirectSpscJobQueue(int capacity = DefaultCapacity)
    {
        if (capacity <= 0 || !BitOperations.IsPow2((uint)capacity))
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Queue capacity must be a positive power of two.");
        }

        Capacity = capacity;
        _indexMask = capacity - 1;

        var requiredBytes = checked((nuint)ItemsOffsetInBytes + ((nuint)capacity * (nuint)sizeof(DirectWorkItem)));
        _storageSizeInBytes = AlignUpToCacheLine(requiredBytes);
        _storage = (QueueStorage*)NativeMemory.AlignedAlloc(_storageSizeInBytes, CacheLineSizeInBytes);
        if (_storage == null)
        {
            throw new OutOfMemoryException($"Could not allocate {_storageSizeInBytes} bytes for a direct worker queue.");
        }

        NativeMemory.Clear(_storage, _storageSizeInBytes);
    }

    internal int Capacity { get; }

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

        GetItems(storage)[producerTail & _indexMask] = item;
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

        item = GetItems(storage)[consumerHead & _indexMask];
        Volatile.Write(ref storage->ConsumerHead, consumerHead + 1);
        return true;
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static nuint AlignUpToCacheLine(nuint byteCount)
    {
        return checked((byteCount + CacheLineSizeInBytes - 1) & ~(nuint)(CacheLineSizeInBytes - 1));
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

    [StructLayout(LayoutKind.Explicit, Size = ItemsOffsetInBytes)]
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

    }
}
