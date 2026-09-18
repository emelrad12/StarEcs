using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Scheduling;

internal readonly record struct L3CacheTarget(uint CacheSizeInBytes, ushort Group, nuint ProcessorMask)
{
    internal int LogicalProcessorCount => BitOperations.PopCount((ulong)ProcessorMask);
}

internal readonly record struct ProcessorCoreTarget(ushort Group, nuint ProcessorMask);

internal readonly record struct ThreadAffinityTarget(ushort Group, nuint ProcessorMask)
{
    internal int LogicalProcessorCount => BitOperations.PopCount((ulong)ProcessorMask);
}

internal readonly record struct SchedulerAffinityPlan(
    L3CacheTarget Cache,
    ThreadAffinityTarget MainThreadTarget,
    ThreadAffinityTarget DirectWorkerTarget,
    ThreadAffinityTarget? ConcurrentWorkerTarget = null);

internal static unsafe class SchedulerAffinityDetector
{
    private const int RelationCache = 2;
    private const int RelationProcessorCore = 0;
    private const int CacheRelationshipOffset = 8;
    private const int CacheRelationshipMinimumSize = 48;
    private const int ProcessorRelationshipOffset = 8;
    private const int ProcessorRelationshipMinimumSize = 40;
    private const int GroupAffinitySize = 16;
    private const int ErrorInsufficientBuffer = 122;
    private const uint Minimum3dVCacheSizeInBytes = 64U * 1_024 * 1_024;

    internal static SchedulerAffinityPlan? DetectPlan()
    {
        if (!OperatingSystem.IsWindows() || !IsAmdProcessor())
        {
            return null;
        }

        var caches = ReadL3Caches();
        var preferredCache = SelectPreferred(caches, isAmdProcessor: true);
        if (!preferredCache.HasValue)
        {
            return null;
        }

        var plan = CreatePlan(preferredCache.Value, ReadProcessorCores())
            ?? throw new InvalidOperationException("A 3D cache CCD was detected, but Windows did not provide a physical-core mask that can be reserved for the main thread.");

        return plan with { ConcurrentWorkerTarget = SelectConcurrentTarget(caches, preferredCache.Value) };
    }

    internal static SchedulerAffinityPlan? CreatePlan(
        L3CacheTarget cache,
        ReadOnlySpan<ProcessorCoreTarget> cores)
    {
        foreach (var core in cores)
        {
            if (core.Group != cache.Group)
            {
                continue;
            }

            var mainThreadMask = core.ProcessorMask & cache.ProcessorMask;
            if (mainThreadMask == 0)
            {
                continue;
            }

            var workerMask = cache.ProcessorMask & ~mainThreadMask;
            if (workerMask == 0)
            {
                return null;
            }

            return new(
                cache,
                new ThreadAffinityTarget(cache.Group, mainThreadMask),
                new ThreadAffinityTarget(cache.Group, workerMask));
        }

        return null;
    }

    internal static L3CacheTarget? SelectPreferred(
        ReadOnlySpan<L3CacheTarget> caches,
        bool isAmdProcessor)
    {
        if (!isAmdProcessor || caches.Length < 2)
        {
            return null;
        }

        var smallestCacheSize = uint.MaxValue;
        var largestCache = default(L3CacheTarget);

        foreach (var cache in caches)
        {
            if (cache.ProcessorMask == 0)
            {
                continue;
            }

            smallestCacheSize = Math.Min(smallestCacheSize, cache.CacheSizeInBytes);
            if (cache.CacheSizeInBytes > largestCache.CacheSizeInBytes)
            {
                largestCache = cache;
            }
        }

        if (smallestCacheSize == uint.MaxValue ||
            largestCache.CacheSizeInBytes < Minimum3dVCacheSizeInBytes ||
            largestCache.CacheSizeInBytes < (ulong)smallestCacheSize * 2)
        {
            return null;
        }

        return largestCache;
    }

    internal static ThreadAffinityTarget? SelectConcurrentTarget(
        ReadOnlySpan<L3CacheTarget> caches,
        L3CacheTarget preferredCache)
    {
        nuint concurrentMask = 0;

        // ponytail: One processor group covers the current host. Use one pool per
        // group if this scheduler is later used on a multi-group machine.
        foreach (var cache in caches)
        {
            if (cache.Group == preferredCache.Group &&
                (cache.ProcessorMask & preferredCache.ProcessorMask) == 0)
            {
                concurrentMask |= cache.ProcessorMask;
            }
        }

        return concurrentMask == 0
            ? null
            : new ThreadAffinityTarget(preferredCache.Group, concurrentMask);
    }

    internal static ThreadAffinityTarget SelectLogicalProcessor(
        ThreadAffinityTarget target,
        int logicalProcessorIndex)
    {
        if ((uint)logicalProcessorIndex >= (uint)target.LogicalProcessorCount)
        {
            throw new ArgumentOutOfRangeException(nameof(logicalProcessorIndex));
        }

        var remainingMask = (ulong)target.ProcessorMask;
        for (var index = 0; index < logicalProcessorIndex; index++)
        {
            remainingMask &= remainingMask - 1;
        }

        var processorMask = remainingMask & (~remainingMask + 1);
        return new(target.Group, (nuint)processorMask);
    }

    private static L3CacheTarget[] ReadL3Caches()
    {
        uint bufferLength = 0;
        if (NativeMethods.GetLogicalProcessorInformationEx(RelationCache, null, ref bufferLength) ||
            Marshal.GetLastWin32Error() != ErrorInsufficientBuffer ||
            bufferLength == 0)
        {
            return [];
        }

        var buffer = (byte*)NativeMemory.Alloc(bufferLength);
        if (buffer == null)
        {
            throw new OutOfMemoryException("Could not allocate the processor-topology buffer.");
        }

        try
        {
            if (!NativeMethods.GetLogicalProcessorInformationEx(RelationCache, buffer, ref bufferLength))
            {
                return [];
            }

            var caches = new List<L3CacheTarget>();
            nuint offset = 0;

            while (offset + CacheRelationshipOffset + CacheRelationshipMinimumSize <= bufferLength)
            {
                var entry = buffer + offset;
                var relationship = Unsafe.ReadUnaligned<int>(entry);
                var entrySize = Unsafe.ReadUnaligned<uint>(entry + sizeof(int));

                if (entrySize < CacheRelationshipOffset + CacheRelationshipMinimumSize || offset + entrySize > bufferLength)
                {
                    return [];
                }

                if (relationship == RelationCache)
                {
                    ReadCacheRelationship(entry + CacheRelationshipOffset, caches);
                }

                offset += entrySize;
            }

            return caches.ToArray();
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
    }

    private static ProcessorCoreTarget[] ReadProcessorCores()
    {
        uint bufferLength = 0;
        if (NativeMethods.GetLogicalProcessorInformationEx(RelationProcessorCore, null, ref bufferLength) ||
            Marshal.GetLastWin32Error() != ErrorInsufficientBuffer ||
            bufferLength == 0)
        {
            return [];
        }

        var buffer = (byte*)NativeMemory.Alloc(bufferLength);
        if (buffer == null)
        {
            throw new OutOfMemoryException("Could not allocate the processor-core topology buffer.");
        }

        try
        {
            if (!NativeMethods.GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref bufferLength))
            {
                return [];
            }

            var cores = new List<ProcessorCoreTarget>();
            nuint offset = 0;

            while (offset + ProcessorRelationshipOffset + ProcessorRelationshipMinimumSize <= bufferLength)
            {
                var entry = buffer + offset;
                var relationship = Unsafe.ReadUnaligned<int>(entry);
                var entrySize = Unsafe.ReadUnaligned<uint>(entry + sizeof(int));

                if (entrySize < ProcessorRelationshipOffset + ProcessorRelationshipMinimumSize || offset + entrySize > bufferLength)
                {
                    return [];
                }

                if (relationship == RelationProcessorCore)
                {
                    ReadProcessorRelationship(entry + ProcessorRelationshipOffset, cores);
                }

                offset += entrySize;
            }

            return cores.ToArray();
        }
        finally
        {
            NativeMemory.Free(buffer);
        }
    }

    private static void ReadCacheRelationship(byte* cache, List<L3CacheTarget> caches)
    {
        const byte l3CacheLevel = 3;
        const int unifiedCacheType = 0;

        var level = cache[0];
        var cacheSize = Unsafe.ReadUnaligned<uint>(cache + 4);
        var cacheType = Unsafe.ReadUnaligned<int>(cache + 8);

        if (level != l3CacheLevel || cacheType != unifiedCacheType)
        {
            return;
        }

        var groupCount = Unsafe.ReadUnaligned<ushort>(cache + 30);
        if (groupCount == 0)
        {
            groupCount = 1;
        }

        for (var groupIndex = 0; groupIndex < groupCount; groupIndex++)
        {
            var groupAffinity = cache + 32 + (groupIndex * GroupAffinitySize);
            var processorMask = Unsafe.ReadUnaligned<nuint>(groupAffinity);
            var group = Unsafe.ReadUnaligned<ushort>(groupAffinity + sizeof(nuint));

            if (processorMask != 0)
            {
                caches.Add(new(cacheSize, group, processorMask));
            }
        }
    }

    private static void ReadProcessorRelationship(byte* processor, List<ProcessorCoreTarget> cores)
    {
        var groupCount = Unsafe.ReadUnaligned<ushort>(processor + 22);
        for (var groupIndex = 0; groupIndex < groupCount; groupIndex++)
        {
            var groupAffinity = processor + 24 + (groupIndex * GroupAffinitySize);
            var processorMask = Unsafe.ReadUnaligned<nuint>(groupAffinity);
            var group = Unsafe.ReadUnaligned<ushort>(groupAffinity + sizeof(nuint));

            if (processorMask != 0)
            {
                cores.Add(new(group, processorMask));
            }
        }
    }

    private static bool IsAmdProcessor()
    {
        if (!X86Base.IsSupported)
        {
            return false;
        }

        var (_, ebx, ecx, edx) = X86Base.CpuId(0, 0);
        return ebx == 0x68747541 && edx == 0x69746E65 && ecx == 0x444D4163;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetLogicalProcessorInformationEx(
            int relationshipType,
            void* buffer,
            ref uint returnedLength);
    }
}

internal static class SchedulerAffinity
{
    internal static WindowsGroupAffinity GetCurrentThreadAffinity()
    {
        if (!NativeMethods.GetThreadGroupAffinity(NativeMethods.GetCurrentThread(), out var affinity))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read the current thread's processor affinity.");
        }

        return affinity;
    }

    internal static WindowsGroupAffinity ApplyToCurrentThread(ThreadAffinityTarget target)
    {
        var requestedAffinity = new WindowsGroupAffinity(target.ProcessorMask, target.Group);
        if (!NativeMethods.SetThreadGroupAffinity(NativeMethods.GetCurrentThread(), in requestedAffinity, out var previousAffinity))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not apply the requested scheduler thread affinity.");
        }

        return previousAffinity;
    }

    internal static void RestoreCurrentThread(WindowsGroupAffinity affinity)
    {
        if (!NativeMethods.SetThreadGroupAffinity(NativeMethods.GetCurrentThread(), in affinity, out _))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not restore the scheduler-creating thread's original affinity.");
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    internal readonly struct WindowsGroupAffinity
    {
        internal WindowsGroupAffinity(nuint mask, ushort group)
        {
            Mask = mask;
            Group = group;
            _reserved0 = 0;
            _reserved1 = 0;
            _reserved2 = 0;
        }

        [FieldOffset(0)]
        internal readonly nuint Mask;

        [FieldOffset(8)]
        internal readonly ushort Group;

        [FieldOffset(10)]
        private readonly ushort _reserved0;

        [FieldOffset(12)]
        private readonly ushort _reserved1;

        [FieldOffset(14)]
        private readonly ushort _reserved2;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll")]
        internal static extern nint GetCurrentThread();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetThreadGroupAffinity(
            nint thread,
            out WindowsGroupAffinity groupAffinity);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetThreadGroupAffinity(
            nint thread,
            in WindowsGroupAffinity groupAffinity,
            out WindowsGroupAffinity previousGroupAffinity);
    }
}
