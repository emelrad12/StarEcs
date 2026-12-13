using System.Runtime.CompilerServices;

namespace StarEcs;

/// <summary>
/// Where one tag lives in one archetype: the tag's bit array, one bit per slot (entity tags spec P14). <see cref="Words"/> is null when the archetype does
/// not declare the tag, or its world is not active.
/// </summary>
internal readonly struct TagEntry(ulong[]? words)
{
    internal ulong[]? Words { get; } = words;
}

/// <summary>
/// The bit operations on the archetype bit arrays: slot <c>s</c> is bit <c>s % 64</c> of word <c>s / 64</c>. Every handle access is bounds-checked (C8), and
/// set and clear are atomic because 64 entities share a word (C16).
/// </summary>
internal static class TagBits
{
    /// <summary>
    /// The words a bit array needs for <paramref name="capacity"/> slots, rounded up to a multiple of 4 so 256-slot vector loads never run past its end (P13).
    /// </summary>
    internal static int WordCount(int capacity) => (((capacity + 63) >> 6) + 3) & ~3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ref ulong Word(ulong[] words, int slot) => ref words[slot >> 6];

    // A shift of a 64-bit value uses only the count's low six bits, so 1UL << slot is the slot's bit within its word.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Has(ref ulong word, int slot) => (Volatile.Read(ref word) & (1UL << slot)) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Set(ref ulong word, int slot) => Interlocked.Or(ref word, 1UL << slot);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Clear(ref ulong word, int slot) => Interlocked.And(ref word, ~(1UL << slot));

    /// <summary>Sets the slot's bit without synchronization, for structural operations, which callers already run exclusively (P13).</summary>
    internal static void SetUnsynchronized(ulong[] words, int slot) => words[slot >> 6] |= 1UL << slot;

    /// <summary>Clears the slot's bit without synchronization, for structural operations (P13).</summary>
    internal static void ClearUnsynchronized(ulong[] words, int slot) => words[slot >> 6] &= ~(1UL << slot);

    internal static InvalidOperationException Missing<TTag>(int archetypeId) where TTag : struct =>
        new($"The entity's archetype {EntityHandle.DescribeArchetype(archetypeId)} has no {typeof(TTag)} tag.");

    internal static InvalidOperationException Missing<TArchetype, TTag>() where TTag : struct =>
        new($"The entity's archetype {typeof(TArchetype)} has no {typeof(TTag)} tag, or its world is not active.");
}

/// <summary>
/// One tag's bit array in one archetype in one world. It keeps the typed handle's static array and both lookup tables in step with the array, as
/// <see cref="ComponentStorage{TWorld}"/> does for a component (entity tags spec P14).
/// </summary>
internal abstract class TagStorage<TWorld> where TWorld : struct, IWorld
{
    /// <summary>The tag's bits copied into a new array of <paramref name="wordCount"/> words.</summary>
    internal abstract ulong[] Copy(int wordCount);

    /// <summary>Points every reader at <paramref name="words"/>, or marks the archetype as lacking the tag when it is null.</summary>
    internal abstract void Publish(ulong[]? words);

    /// <summary>Clears the slot's bit, for a structural operation.</summary>
    internal abstract void Reset(int slot);
}

internal sealed class TagStorage<TWorld, TArchetype, TTag> : TagStorage<TWorld> where TWorld : struct, IWorld where TArchetype : struct, IArchetype where TTag : struct
{
    private readonly int _worldId;
    private readonly int _archetypeId;

    public TagStorage(int archetypeId, int archetypeCount)
    {
        _worldId = WorldId<TWorld>.Get();
        _archetypeId = archetypeId;
        ulong[] words = Array.Empty<ulong>();
        TagArray<TWorld, TArchetype, TTag>.Words = words;
        TagTable<TWorld, TTag>.Attach(archetypeId, archetypeCount, new(words));
        TagTable<TTag>.Attach(_worldId, archetypeId, ProgramState.Schema.Worlds.Count, archetypeCount, new(words));
    }

    internal override ulong[] Copy(int wordCount) => StorageArrays.Copy(TagArray<TWorld, TArchetype, TTag>.Words ?? Array.Empty<ulong>(), wordCount);

    internal override void Publish(ulong[]? words)
    {
        TagArray<TWorld, TArchetype, TTag>.Words = words;
        TagTable<TWorld, TTag>.Publish(_archetypeId, new(words));
        TagTable<TTag>.Publish(_worldId, _archetypeId, new(words));
    }

    internal override void Reset(int slot) => TagBits.ClearUnsynchronized(TagArray<TWorld, TArchetype, TTag>.Words!, slot);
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
