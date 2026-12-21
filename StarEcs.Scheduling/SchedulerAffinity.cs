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

internal readonly record struct SchedulerAffinityPlan(L3CacheTarget Cache, ThreadAffinityTarget MainThreadTarget, ThreadAffinityTarget DirectWorkerTarget,
    ThreadAffinityTarget? ConcurrentWorkerTarget = null);

internal static unsafe partial class SchedulerAffinityDetector
{
    private const int RelationCache = 2;
    private const int RelationProcessorCore = 0;
    private const int RelationshipBodyOffset = 8;
    private const int CacheRelationshipMinimumSize = 48;
    private const int ProcessorRelationshipMinimumSize = 40;
    private const int GroupAffinitySize = 16;
    private const int ErrorInsufficientBuffer = 122;
    private const uint Minimum3dVCacheSizeInBytes = 64U * 1_024 * 1_024;

    internal static SchedulerAffinityPlan? DetectPlan()
    {
        if (!OperatingSystem.IsWindows() || !IsAmdProcessor()) return null;

        var caches = ReadL3Caches();
        var preferredCache = SelectPreferred(caches, isAmdProcessor: true);
        if (!preferredCache.HasValue) return null;

        var plan = CreatePlan(preferredCache.Value, ReadProcessorCores())
            ?? throw new InvalidOperationException("A 3D cache CCD was detected, but Windows did not provide a physical-core mask that can be reserved for the main thread.");

        return plan with { ConcurrentWorkerTarget = SelectConcurrentTarget(caches, preferredCache.Value) };
    }

    internal static SchedulerAffinityPlan? CreatePlan(L3CacheTarget cache, ReadOnlySpan<ProcessorCoreTarget> cores)
    {
        foreach (var core in cores)
        {
            if (core.Group != cache.Group) continue;
            var mainThreadMask = core.ProcessorMask & cache.ProcessorMask;
            if (mainThreadMask == 0) continue;
            var workerMask = cache.ProcessorMask & ~mainThreadMask;
            if (workerMask == 0) return null;
            return new(cache, new ThreadAffinityTarget(cache.Group, mainThreadMask), new ThreadAffinityTarget(cache.Group, workerMask));
        }

        return null;
    }

    internal static L3CacheTarget? SelectPreferred(ReadOnlySpan<L3CacheTarget> caches, bool isAmdProcessor)
    {
        if (!isAmdProcessor || caches.Length < 2) return null;

        var smallestCacheSize = uint.MaxValue;
        var largestCache = default(L3CacheTarget);
        foreach (var cache in caches)
        {
            if (cache.ProcessorMask == 0) continue;
            smallestCacheSize = Math.Min(smallestCacheSize, cache.CacheSizeInBytes);
            if (cache.CacheSizeInBytes > largestCache.CacheSizeInBytes) largestCache = cache;
        }

        if (smallestCacheSize == uint.MaxValue || largestCache.CacheSizeInBytes < Minimum3dVCacheSizeInBytes || largestCache.CacheSizeInBytes < (ulong)smallestCacheSize * 2)
            return null;

        return largestCache;
    }

    internal static ThreadAffinityTarget? SelectConcurrentTarget(ReadOnlySpan<L3CacheTarget> caches, L3CacheTarget preferredCache)
    {
        nuint concurrentMask = 0;

        // ponytail: One processor group covers the current host. Use one pool per group if this scheduler is later used on a multi-group machine.
        foreach (var cache in caches)
            if (cache.Group == preferredCache.Group && (cache.ProcessorMask & preferredCache.ProcessorMask) == 0) concurrentMask |= cache.ProcessorMask;

        return concurrentMask == 0 ? null : new ThreadAffinityTarget(preferredCache.Group, concurrentMask);
    }

    internal static ThreadAffinityTarget SelectLogicalProcessor(ThreadAffinityTarget target, int logicalProcessorIndex)
    {
        if ((uint)logicalProcessorIndex >= (uint)target.LogicalProcessorCount) throw new ArgumentOutOfRangeException(nameof(logicalProcessorIndex));
        var remainingMask = (ulong)target.ProcessorMask;
        for (var index = 0; index < logicalProcessorIndex; index++) remainingMask &= remainingMask - 1;
        return new(target.Group, (nuint)(remainingMask & (~remainingMask + 1)));
    }

    private static L3CacheTarget[] ReadL3Caches() => ReadRelationships<L3CacheTarget>(RelationCache, CacheRelationshipMinimumSize, &ReadCacheRelationship);

    private static ProcessorCoreTarget[] ReadProcessorCores() =>
        ReadRelationships<ProcessorCoreTarget>(RelationProcessorCore, ProcessorRelationshipMinimumSize, &ReadProcessorRelationship);

    /// <summary>
    /// Every entry of <paramref name="relationship"/> that Windows reports, each read by <paramref name="read"/> from its body. An entry shorter than
    /// <paramref name="minimumSize"/>, or any failure to read the list, yields none.
    /// </summary>
    private static T[] ReadRelationships<T>(int relationship, int minimumSize, delegate*<byte*, List<T>, void> read)
    {
        uint bufferLength = 0;
        if (NativeMethods.GetLogicalProcessorInformationEx(relationship, null, ref bufferLength) || Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || bufferLength == 0)
            return [];

        var buffer = (byte*)NativeMemory.Alloc(bufferLength);
        try
        {
            if (!NativeMethods.GetLogicalProcessorInformationEx(relationship, buffer, ref bufferLength)) return [];

            var entries = new List<T>();
            nuint offset = 0;
            while (offset + RelationshipBodyOffset + (uint)minimumSize <= bufferLength)
            {
                var entry = buffer + offset;
                var entrySize = Unsafe.ReadUnaligned<uint>(entry + sizeof(int));
                if (entrySize < RelationshipBodyOffset + minimumSize || offset + entrySize > bufferLength) return [];
                if (Unsafe.ReadUnaligned<int>(entry) == relationship) read(entry + RelationshipBodyOffset, entries);
                offset += entrySize;
            }

            return entries.ToArray();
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
        if (cache[0] != l3CacheLevel || Unsafe.ReadUnaligned<int>(cache + 8) != unifiedCacheType) return;

        var cacheSize = Unsafe.ReadUnaligned<uint>(cache + 4);
        var groupCount = Math.Max((ushort)1, Unsafe.ReadUnaligned<ushort>(cache + 30));
        ReadGroupAffinities(cache + 32, groupCount, caches, (group, mask) => new(cacheSize, group, mask));
    }

    private static void ReadProcessorRelationship(byte* processor, List<ProcessorCoreTarget> cores) =>
        ReadGroupAffinities(processor + 24, Unsafe.ReadUnaligned<ushort>(processor + 22), cores, static (group, mask) => new(group, mask));

    private static void ReadGroupAffinities<T>(byte* firstAffinity, int groupCount, List<T> entries, Func<ushort, nuint, T> create)
    {
        for (var groupIndex = 0; groupIndex < groupCount; groupIndex++)
        {
            var groupAffinity = firstAffinity + (groupIndex * GroupAffinitySize);
            var processorMask = Unsafe.ReadUnaligned<nuint>(groupAffinity);
            if (processorMask != 0) entries.Add(create(Unsafe.ReadUnaligned<ushort>(groupAffinity + sizeof(nuint)), processorMask));
        }
    }

    private static bool IsAmdProcessor()
    {
        var (_, ebx, ecx, edx) = X86Base.CpuId(0, 0);
        return ebx == 0x68747541 && edx == 0x69746E65 && ecx == 0x444D4163;
    }

    private static partial class NativeMethods
    {
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool GetLogicalProcessorInformationEx(int relationshipType, void* buffer, ref uint returnedLength);
    }
}

internal static partial class SchedulerAffinity
{
    internal static WindowsGroupAffinity ApplyToCurrentThread(ThreadAffinityTarget target) =>
        SetCurrentThread(new WindowsGroupAffinity(target.ProcessorMask, target.Group), "Could not apply the requested scheduler thread affinity.");

    internal static void RestoreCurrentThread(WindowsGroupAffinity affinity) =>
        SetCurrentThread(affinity, "Could not restore the scheduler-creating thread's original affinity.");

    private static WindowsGroupAffinity SetCurrentThread(WindowsGroupAffinity affinity, string errorMessage) =>
        NativeMethods.SetThreadGroupAffinity(NativeMethods.GetCurrentThread(), in affinity, out var previous)
            ? previous
            : throw new Win32Exception(Marshal.GetLastWin32Error(), errorMessage);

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

    private static partial class NativeMethods
    {
        [LibraryImport("kernel32.dll")]
        internal static partial nint GetCurrentThread();

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool SetThreadGroupAffinity(
            nint thread,
            in WindowsGroupAffinity groupAffinity,
            out WindowsGroupAffinity previousGroupAffinity);
    }
}
