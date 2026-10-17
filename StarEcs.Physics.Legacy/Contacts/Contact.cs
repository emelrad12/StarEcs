namespace StarEcs.Physics.Legacy;

/// <summary>Identifies a body for one lifetime of its entity: registration index, slot and generation.</summary>
internal readonly record struct BodyKey(int Registration, int Slot, uint Generation) : IComparable<BodyKey>
{
    public int CompareTo(BodyKey other)
    {
        var registration = Registration.CompareTo(other.Registration);
        if (registration != 0)
        {
            return registration;
        }

        var slot = Slot.CompareTo(other.Slot);
        return slot != 0 ? slot : Generation.CompareTo(other.Generation);
    }
}

/// <summary>Two bodies in canonical order (<see cref="A"/> sorts first).</summary>
internal readonly record struct BodyPair(BodyKey A, BodyKey B) : IComparable<BodyPair>
{
    public int CompareTo(BodyPair other)
    {
        var a = A.CompareTo(other.A);
        return a != 0 ? a : B.CompareTo(other.B);
    }
}

/// <summary>
/// Identifies a contact by the two bodies and the convex parts involved, with the bodies in canonical order. Keys sort by body pair first, so all
/// part contacts of one pair are adjacent.
/// </summary>
internal readonly record struct ContactKey(BodyKey A, int PartA, BodyKey B, int PartB) : IComparable<ContactKey>
{
    internal BodyPair Pair => new(A, B);

    public int CompareTo(ContactKey other)
    {
        var pair = Pair.CompareTo(other.Pair);
        if (pair != 0)
        {
            return pair;
        }

        var partA = PartA.CompareTo(other.PartA);
        return partA != 0 ? partA : PartB.CompareTo(other.PartB);
    }
}

internal struct Contact
{
    internal ContactKey Key;
    internal Manifold Manifold;
    internal bool IsSensor;

    /// <summary>Indices of the two bodies in this step's solver body array.</summary>
    internal int BodyA;
    internal int BodyB;

    /// <summary>Mixed materials of the two colliders.</summary>
    internal float Friction;
    internal float Restitution;

    /// <summary>Narrowphase result for sensor pairs: whether the shapes overlap.</summary>
    internal bool SensorOverlap;

    /// <summary>False when either body teleported since the last step, so cached impulses no longer apply.</summary>
    internal bool AllowWarmStart;

    /// <summary>Set by <see cref="ContactCache.Update"/>: sensor overlap, or a solid point within the touching separation.</summary>
    internal bool Touching;
}
