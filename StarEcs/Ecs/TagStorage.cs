using System.Runtime.CompilerServices;

namespace StarEcs;

/// <summary>
/// Where one tag lives in one archetype: the archetype's current tag words, the words per slot, and the tag's id. <see cref="Words"/> is null when the
/// archetype does not declare the tag, or its world is not active.
/// </summary>
internal readonly struct TagEntry(ulong[]? words, int index, int stride)
{
    internal ulong[]? Words { get; } = words;

    internal int Index { get; } = index;

    internal int Stride { get; } = stride;
}

/// <summary>The bit operations on a tag word. Every index into the words is bounds-checked (entity tags spec C8); set and clear are atomic (C5).</summary>
internal static class TagBits
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref ulong Word(ulong[] words, int stride, int index, int slot) => ref words[slot * stride + (index >> 6)];

    // A shift of a 64-bit value uses only the count's low six bits, so 1UL << index is the tag's bit within its word.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Has(ref ulong word, int index) => (Volatile.Read(ref word) & (1UL << index)) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Set(ref ulong word, int index) => Interlocked.Or(ref word, 1UL << index);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Clear(ref ulong word, int index) => Interlocked.And(ref word, ~(1UL << index));

    internal static InvalidOperationException Missing<TTag>(int archetypeId) where TTag : struct =>
        new($"The entity's archetype {EntityHandle.DescribeArchetype(archetypeId)} has no {typeof(TTag)} tag.");
}

/// <summary>
/// Keeps one tag's entries in the lookup tables in step with its archetype's tag words in one world, as <see cref="ComponentStorage{TWorld}"/> does for a
/// component's arrays (entity tags spec P5).
/// </summary>
internal abstract class TagStorage<TWorld> where TWorld : struct, IWorld
{
    /// <summary>Points the tag's entries at the archetype's current words, or marks the archetype as lacking the tag when <paramref name="words"/> is null.</summary>
    internal abstract void Publish(ulong[]? words);
}

internal sealed class TagStorage<TWorld, TTag> : TagStorage<TWorld> where TWorld : struct, IWorld where TTag : struct
{
    private readonly int _worldId;
    private readonly int _archetypeId;
    private readonly int _index;
    private readonly int _stride;

    public TagStorage(int archetypeId, int archetypeCount, int index, int stride)
    {
        _worldId = WorldId<TWorld>.Get();
        _archetypeId = archetypeId;
        _index = index;
        _stride = stride;
        TagEntry entry = new(Array.Empty<ulong>(), index, stride);
        TagTable<TWorld, TTag>.Attach(archetypeId, archetypeCount, entry);
        TagTable<TTag>.Attach(_worldId, archetypeId, ProgramState.Schema.Worlds.Count, archetypeCount, entry);
    }

    internal override void Publish(ulong[]? words)
    {
        TagEntry entry = words is null ? default : new(words, _index, _stride);
        TagTable<TWorld, TTag>.Publish(_archetypeId, entry);
        TagTable<TTag>.Publish(_worldId, _archetypeId, entry);
    }
}

/// <summary>One tag's entries in one world, indexed by runtime archetype id, for <see cref="Entity{TWorld}"/>, as <see cref="ComponentTable{TWorld, TComponent}"/> is for components.</summary>
internal static class TagTable<TWorld, TTag> where TWorld : struct, IWorld where TTag : struct
{
    private static TagEntry[] _entries = [];

    internal static TagEntry Find(int archetypeId)
    {
        var entries = _entries;
        return (uint)archetypeId < (uint)entries.Length ? entries[archetypeId] : default;
    }

    /// <summary>Marks the archetype as declaring the tag when its world's storage is created. A schema with a different archetype count gets a new table.</summary>
    internal static void Attach(int archetypeId, int archetypeCount, TagEntry entry)
    {
        if (_entries.Length != archetypeCount)
        {
            _entries = new TagEntry[archetypeCount];
        }

        _entries[archetypeId] = entry;
    }

    internal static void Publish(int archetypeId, TagEntry entry) => _entries[archetypeId] = entry;
}

/// <summary>
/// One tag's entries in every world, indexed by world id times the archetype count plus archetype id, for the plain <see cref="Entity"/>, as
/// <see cref="ComponentTable{TComponent}"/> is for components.
/// </summary>
internal static class TagTable<TTag> where TTag : struct
{
    private static readonly Lock Sync = new();
    private static Table _table = new([], 0);

    internal static TagEntry Find(int worldId, int archetypeId)
    {
        Table table = Volatile.Read(ref _table);
        int index = worldId * table.ArchetypeCount + archetypeId;
        return (uint)index < (uint)table.Entries.Length ? table.Entries[index] : default;
    }

    /// <summary>Marks the archetype as declaring the tag when a world's storage is created. A schema with different counts gets a new table, which only happens while no world is active.</summary>
    internal static void Attach(int worldId, int archetypeId, int worldCount, int archetypeCount, TagEntry entry)
    {
        lock (Sync)
        {
            Table table = _table;
            if (table.ArchetypeCount != archetypeCount || table.Entries.Length != worldCount * archetypeCount)
            {
                table = new Table(new TagEntry[worldCount * archetypeCount], archetypeCount);
                Volatile.Write(ref _table, table);
            }

            table.Entries[worldId * archetypeCount + archetypeId] = entry;
        }
    }

    internal static void Publish(int worldId, int archetypeId, TagEntry entry)
    {
        Table table = Volatile.Read(ref _table);
        table.Entries[worldId * table.ArchetypeCount + archetypeId] = entry;
    }

    private sealed record Table(TagEntry[] Entries, int ArchetypeCount);
}
