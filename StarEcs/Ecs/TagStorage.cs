using System.Runtime.CompilerServices;

namespace StarEcs;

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
    /// <summary>Replaces the tag's bits with a copy of <paramref name="wordCount"/> words and publishes it to every reader.</summary>
    internal abstract void Grow(int wordCount);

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
        ArchetypeTable<TWorld, TTag, ulong[]>.Attach(archetypeId, archetypeCount, words);
        ArchetypeTable<TTag, ulong[]>.Attach(_worldId, archetypeId, ProgramState.Schema.Worlds.Count, archetypeCount, words);
    }

    internal override void Grow(int wordCount) => Publish(StorageArrays.Copy(TagArray<TWorld, TArchetype, TTag>.Words!, wordCount));

    internal override void Publish(ulong[]? words)
    {
        TagArray<TWorld, TArchetype, TTag>.Words = words;
        ArchetypeTable<TWorld, TTag, ulong[]>.Publish(_archetypeId, words);
        ArchetypeTable<TTag, ulong[]>.Publish(_worldId, _archetypeId, words);
    }

    internal override void Reset(int slot) => TagBits.ClearUnsynchronized(TagArray<TWorld, TArchetype, TTag>.Words!, slot);
}
