using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace StarEcs.Generators;

/// <summary>What a handle may name. A promise and a check allow fewer of these, and where two paths meet, what either allows is possible.</summary>
[Flags]
internal enum Liveness
{
    /// <summary>There is no handle, as in an empty list or a null.</summary>
    Nothing = 0,

    Alive = 1,

    None = 2,

    /// <summary>An entity that was destroyed, or that nothing shows to be alive.</summary>
    Dead = 4,

    AliveOrNone = Alive | None,

    Unknown = Alive | None | Dead,
}

/// <summary>Why a handle may name an entity that is gone, for the message.</summary>
internal enum LivenessCause
{
    Unproven,
    Member,
    Collection,
    Destroyed,
    Parameter,
    Returned,
    NotFound,

    /// <summary>A lambda or an object captured it, and may use it at any later time.</summary>
    Captured,
}

/// <summary>What is known of a handle, or of every handle that something holds, at one point of a method.</summary>
internal readonly record struct LivenessFact(Liveness Liveness, LivenessCause Cause = LivenessCause.Unproven, ISymbol? Source = null)
{
    internal static LivenessFact Unknown(LivenessCause cause, ISymbol? source = null) => new(Liveness.Unknown, cause, source);

    internal bool Allows(Liveness liveness) => (Liveness & liveness) != 0;

    /// <summary>Either of the two. The reason stays that of the one that may be dead.</summary>
    internal LivenessFact Or(LivenessFact other) => (Allows(Liveness.Dead) ? this : other) with { Liveness = Liveness | other.Liveness };

    /// <summary>What is left once entities may have been destroyed.</summary>
    internal LivenessFact AfterDestroy() => Allows(Liveness.Alive) && !Allows(Liveness.Dead) ? new(Liveness | Liveness.Dead, LivenessCause.Destroyed) : this;
}

/// <summary>
/// Something in a method that can hold a handle: a local, a parameter, a static field, this or a temporary of the control flow graph, and the fields and
/// properties below it, such as <c>.Target</c>.
/// </summary>
internal readonly struct LivenessPlace(object root, string members = "") : IEquatable<LivenessPlace>
{
    /// <summary>The root of everything that is reached through <c>this</c>.</summary>
    internal static readonly object This = new();

    internal object Root { get; } = root;

    internal string Members { get; } = members;

    internal LivenessPlace Below(string member) => new(Root, Members + "." + member);

    internal bool IsBelow(LivenessPlace other) => HasRootOf(other) && Members.Length > other.Members.Length && Members[other.Members.Length] == '.' &&
        Members.StartsWith(other.Members, StringComparison.Ordinal);

    public bool Equals(LivenessPlace other) => HasRootOf(other) && Members == other.Members;

    public override bool Equals(object? obj) => obj is LivenessPlace other && Equals(other);

    public override int GetHashCode() => (Root is ISymbol symbol ? SymbolEqualityComparer.Default.GetHashCode(symbol) : Root.GetHashCode()) * 31 + Members.GetHashCode();

    private bool HasRootOf(LivenessPlace other) => Root is ISymbol symbol ? SymbolEqualityComparer.Default.Equals(symbol, other.Root as ISymbol) : Root.Equals(other.Root);
}

/// <summary>
/// What is known at one point of a method, per place. A place without a fact is as good as what declares it. A fact of a place that holds several handles
/// covers all of them, so a write below it widens it.
/// </summary>
internal sealed class LivenessState
{
    private Dictionary<LivenessPlace, LivenessFact> _facts;

    internal LivenessState() => _facts = [];

    private LivenessState(Dictionary<LivenessPlace, LivenessFact> facts) => _facts = facts;

    internal LivenessState Copy() => new(new(_facts));

    internal void Replace(LivenessState other) => _facts = new(other._facts);

    internal LivenessFact? Find(LivenessPlace place) => _facts.TryGetValue(place, out var fact) ? fact : null;

    /// <summary>Learns something about what the place holds already.</summary>
    internal void Learn(LivenessPlace place, LivenessFact fact) => _facts[place] = fact;

    /// <summary>Puts a value into the place, with what is known below the place that the value came from.</summary>
    internal void Write(LivenessPlace place, LivenessFact fact, LivenessPlace? source)
    {
        var copied = source is { } from ? _facts.Where(known => known.Key.IsBelow(from)).Select(known => (Members: known.Key.Members.Substring(from.Members.Length), known.Value)).ToArray() : [];
        foreach (var below in _facts.Keys.Where(known => known.IsBelow(place)).ToArray()) _facts.Remove(below);
        foreach (var above in _facts.Keys.Where(place.IsBelow).ToArray()) _facts[above] = _facts[above].Or(fact);
        _facts[place] = fact;
        foreach (var (members, value) in copied) _facts[new(place.Root, place.Members + members)] = value;
    }

    internal void Destroy()
    {
        foreach (var place in _facts.Keys.ToArray()) _facts[place] = _facts[place].AfterDestroy();
    }

    /// <summary>What holds where two paths meet. A fact that only one of them has does not survive.</summary>
    internal static LivenessState Join(LivenessState left, LivenessState right) =>
        new(left._facts.Where(known => right._facts.ContainsKey(known.Key)).ToDictionary(static known => known.Key, known => known.Value.Or(right._facts[known.Key])));

    /// <summary>Whether both know the same. Why a handle may be dead does not count, so that a loop settles.</summary>
    internal bool KnowsTheSame(LivenessState other) => _facts.Count == other._facts.Count &&
        _facts.All(known => other._facts.TryGetValue(known.Key, out var fact) && fact.Liveness == known.Value.Liveness);
}
