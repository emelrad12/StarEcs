using System.Numerics;

namespace StarEcs.Physics;

/// <summary>One touch between two bodies in one tick. Every contact was given a response.</summary>
public struct Contact
{
    /// <summary>The two bodies. In a particle phase, <see cref="A"/> is the particle that moved.</summary>
    public Entity A, B;

    /// <summary>Where they touched, in world metres.</summary>
    public double PointX, PointY, PointZ;

    /// <summary>The unit vector from <see cref="A"/> toward <see cref="B"/> at the contact.</summary>
    public float NormalX, NormalY, NormalZ;

    /// <summary>When in the tick they touched, from 0 at its start to 1 at its end. Bodies that lie against each other touch at 0 in every tick.</summary>
    public float Time;

    /// <summary>How far they overlapped when the tick began, in metres; zero for a hit in motion.</summary>
    public float Depth;

    /// <summary>How fast the contact points closed along the normal before the response, in metres per second. Zero or less when they were not closing.</summary>
    public float ClosingSpeed;

    /// <summary>
    /// The impulse applied along the normal over the whole tick, in newton seconds. For bodies that lie against each other it is what presses them together, such
    /// as a thrust times the tick. Of pieces that push in another direction, as the floor does beside a wall, it counts only the part along the normal. Zero when
    /// nothing pressed them.
    /// </summary>
    public float NormalImpulse;
}

/// <summary>What the step keeps beside a <see cref="Contact"/> until it has been resolved.</summary>
internal struct ContactExtra
{
    /// <summary>The index entries of the two bodies. In a particle phase <see cref="EntryA"/> is unused and <see cref="EntryB"/> is the body or particle hit.</summary>
    public int EntryA, EntryB;

    /// <summary>From each body's centre of mass to the contact point.</summary>
    public Vector3 LeverA, LeverB;

    /// <summary>In a particle phase: the impulse on what was hit, worked out by the particle, and whether that is a particle.</summary>
    public Vector3 ImpulseOnB;

    public bool HitParticle;
}

/// <summary>Contacts with the extras that go with them, appended by one thread at a time. Kept and reused, so it allocates only at a new peak.</summary>
internal sealed class ContactBuffer(int capacity = 16) : IThreadChunk<ContactBuffer>
{
    public Contact[] Items = new Contact[capacity];
    public ContactExtra[] Extras = new ContactExtra[capacity];

    public int Count { get; set; }

    public static ContactBuffer Create(int capacity) => new(capacity);

    public void Add(in Contact contact, in ContactExtra extra)
    {
        if (Count == Items.Length)
        {
            Array.Resize(ref Items, Count * 2);
            Array.Resize(ref Extras, Count * 2);
        }

        Items[Count] = contact;
        Extras[Count] = extra;
        Count++;
    }
}

/// <summary>
/// The contacts of the most recent step call. Each call replaces them. The contacts lie in <see cref="BufferCount"/> buffers; walk them all, in parallel if
/// wanted. Reading allocates nothing. A span from <see cref="GetBuffer"/> is valid until the next step call.
/// </summary>
public sealed class ContactList
{
    private ContactBuffer[] _buffers = new ContactBuffer[4];
    private int _bufferCount;

    /// <summary>The number of contacts in all buffers.</summary>
    public int Count { get; private set; }

    /// <summary>The number of buffers the contacts lie in. None is empty.</summary>
    public int BufferCount => _bufferCount;

    /// <summary>The contacts of buffer <paramref name="index"/>, from 0 to <see cref="BufferCount"/> − 1; valid until the next step call.</summary>
    public ReadOnlySpan<Contact> GetBuffer(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_bufferCount, nameof(index));
        ContactBuffer buffer = _buffers[index];
        return buffer.Items.AsSpan(0, buffer.Count);
    }

    /// <summary>Makes room for <paramref name="buffers"/> buffers, so publishing them allocates nothing.</summary>
    internal void EnsureCapacity(int buffers)
    {
        if (_buffers.Length < buffers) Array.Resize(ref _buffers, buffers);
    }

    internal void Clear()
    {
        Array.Clear(_buffers, 0, _bufferCount);
        _bufferCount = 0;
        Count = 0;
    }

    /// <summary>Adds a buffer that holds contacts; an empty one is left out.</summary>
    internal void Add(ContactBuffer buffer)
    {
        if (buffer.Count == 0) return;
        if (_bufferCount == _buffers.Length) Array.Resize(ref _buffers, _bufferCount * 2);
        _buffers[_bufferCount++] = buffer;
        Count += buffer.Count;
    }
}

/// <summary>
/// A ray for <see cref="PhysicsSpace.RayCast(in Ray, out RayHit)"/>: from an origin in world metres along the unit vector <paramref name="Direction"/> for
/// <paramref name="Length"/> metres, at most <see cref="PhysicsSpace.MaxRayLength"/>. A positive <paramref name="Radius"/> makes it a moving sphere. It hits
/// bodies whose layers meet <paramref name="Mask"/>, except those in its nonzero <paramref name="Group"/>.
/// </summary>
public readonly record struct Ray(double OriginX, double OriginY, double OriginZ, Vector3 Direction, float Length, float Radius, uint Mask, uint Group);

/// <summary>The closest thing a ray hit.</summary>
public struct RayHit
{
    /// <summary>The body hit.</summary>
    public Entity Entity;

    /// <summary>How far along the ray the hit is, in metres from its origin. Zero when the ray starts inside the body.</summary>
    public float Distance;

    /// <summary>Where the ray's sphere touched the body, in world metres.</summary>
    public double PointX, PointY, PointZ;

    /// <summary>The unit surface normal at the hit, facing the ray's origin.</summary>
    public float NormalX, NormalY, NormalZ;
}

/// <summary>
/// A sphere for <see cref="PhysicsSpace.QueryRange"/>: everything within <paramref name="Radius"/> metres of a centre in world metres, or, with a radius of
/// zero, everything containing the centre. It finds bodies whose layers meet <paramref name="Mask"/>, except those in its nonzero <paramref name="Group"/>.
/// </summary>
public readonly record struct RangeQuery(double CentreX, double CentreY, double CentreZ, float Radius, uint Mask, uint Group);

/// <summary>One body a range query found.</summary>
public struct RangeHit
{
    /// <summary>The body found.</summary>
    public Entity Entity;

    /// <summary>From the query's centre to the nearest point of the body's shape, in metres. Zero when the centre is inside it.</summary>
    public float Distance;
}
