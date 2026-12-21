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

    /// <summary>When in the tick they touched, from 0 at its start to 1 at its end.</summary>
    public float Time;

    /// <summary>How far they overlapped when the tick began, in metres; zero for a hit in motion.</summary>
    public float Depth;

    /// <summary>How fast the contact points closed along the normal before the response, in metres per second. Zero or less when they were not closing.</summary>
    public float ClosingSpeed;

    /// <summary>The impulse applied along the normal, in newton seconds. Zero when the contact points were not closing.</summary>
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

/// <summary>Contacts appended by one thread, with the extras that go with them. Kept and reused, so it allocates only at a new peak.</summary>
internal sealed class ContactBuffer
{
    public Contact[] Items = new Contact[16];
    public ContactExtra[] Extras = new ContactExtra[16];
    public int Count;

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

    public int BufferCount => _bufferCount;

    public ReadOnlySpan<Contact> GetBuffer(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_bufferCount, nameof(index));
        ContactBuffer buffer = _buffers[index];
        return buffer.Items.AsSpan(0, buffer.Count);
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
/// A ray for <see cref="PhysicsSpace.RayCast"/>: from an origin in world metres along the unit vector <paramref name="Direction"/> for
/// <paramref name="Length"/> metres, at most <see cref="PhysicsSpace.MaxRayLength"/>. A positive <paramref name="Radius"/> makes it a moving sphere. It hits bodies whose layers meet
/// <paramref name="Mask"/>, except those in its nonzero <paramref name="Group"/>.
/// </summary>
public readonly record struct Ray(double OriginX, double OriginY, double OriginZ, Vector3 Direction, float Length, float Radius, uint Mask, uint Group);

/// <summary>The closest thing a ray hit.</summary>
public struct RayHit
{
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
/// zero, everything containing the centre. It finds bodies whose
/// layers meet <paramref name="Mask"/>, except those in its nonzero <paramref name="Group"/>.
/// </summary>
public readonly record struct RangeQuery(double CentreX, double CentreY, double CentreZ, float Radius, uint Mask, uint Group);

/// <summary>One body a range query found.</summary>
public struct RangeHit
{
    public Entity Entity;

    /// <summary>From the query's centre to the nearest point of the body's shape, in metres. Zero when the centre is inside it.</summary>
    public float Distance;
}

/// <summary>A small process-wide number for each thread that asks, so per-thread data can live in an array.</summary>
internal static class ThreadSlot
{
    [ThreadStatic]
    private static int t_slot;

    private static int s_next;

    /// <summary>The calling thread's slot, from 0.</summary>
    internal static int Current
    {
        get
        {
            int slot = t_slot;
            return slot != 0 ? slot - 1 : Assign();
        }
    }

    private static int Assign()
    {
        int slot = Interlocked.Increment(ref s_next);
        t_slot = slot;
        return slot - 1;
    }
}

/// <summary>
/// One <typeparamref name="T"/> per thread that asks for one, so parallel work appends without locking. A thread's object is created the first time it asks
/// and kept from then on.
/// </summary>
internal sealed class PerThread<T> where T : class, new()
{
    private readonly Lock _gate = new();
    private T?[] _bySlot = new T?[64];
    private T[] _created = new T[16];
    private int _createdCount;

    /// <summary>The calling thread's object.</summary>
    internal T Get()
    {
        int slot = ThreadSlot.Current;
        T?[] bySlot = Volatile.Read(ref _bySlot);
        return (uint)slot < (uint)bySlot.Length && bySlot[slot] is { } item ? item : Create(slot);
    }

    /// <summary>Every object created so far, in creation order. Read it only while no parallel work is using this instance.</summary>
    internal ReadOnlySpan<T> Created => _created.AsSpan(0, Volatile.Read(ref _createdCount));

    private T Create(int slot)
    {
        lock (_gate)
        {
            T?[] bySlot = _bySlot;
            if (slot >= bySlot.Length)
            {
                Array.Resize(ref bySlot, Math.Max(slot + 1, bySlot.Length * 2));
            }
            else if (bySlot[slot] is { } existing)
            {
                return existing;
            }

            var item = new T();
            bySlot[slot] = item;
            if (_createdCount == _created.Length) Array.Resize(ref _created, _createdCount * 2);
            _created[_createdCount] = item;
            Volatile.Write(ref _bySlot, bySlot);
            Volatile.Write(ref _createdCount, _createdCount + 1);
            return item;
        }
    }
}
