using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using StarEcs.Gpu;
using StarEcs.Scheduling;

namespace StarEcs.Physics;

/// <summary>
/// A place as the card's shader reads it: from the middle of the scene in whole steps of 1/1024 m, which reach 2,097 km, and 1024ths of a step, ten bits for
/// each axis.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct CardPosition
{
    /// <summary>How far out a place can be along each axis, in metres.</summary>
    internal const double Limit = int.MaxValue / 1024.0;

    private readonly int _x, _y, _z;
    private readonly uint _parts;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal CardPosition(Double3 fromMiddle)
    {
        long x = Parts(fromMiddle.X), y = Parts(fromMiddle.Y), z = Parts(fromMiddle.Z);
        (_x, _y, _z) = ((int)(x >> 10), (int)(y >> 10), (int)(z >> 10));
        _parts = (uint)(x & 1023) | (uint)(y & 1023) << 10 | (uint)(z & 1023) << 20;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Parts(double metres) => (long)Math.Round(metres * (1024 * 1024));
}

/// <summary>A ray as the card's shader reads it. The mask is zero for one that is not for the card.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CardRay
{
    public CardPosition From;
    public Vector3 Way;
    public float Length;
    public uint Mask, Group;
}

/// <summary>A body as the card's shader reads it.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CardBody
{
    public CardPosition At;
    public Quaternion Rotation;
    public uint Layers, Group;
    public int FirstPiece;

    /// <summary>How near one of its pieces a ray must come for the processor to have to say whether it touches.</summary>
    public float Touching;
}

/// <summary>A primitive as the card's shader reads it.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CardPiece
{
    public Vector3 Centre;
    public float Radius;
    public Vector3 AxisX;
    public float HalfLength;
    public Vector3 AxisY;
    public int Kind;
    public Vector3 AxisZ, HalfExtents;

    /// <summary>Where the faces of a convex hull are among all faces, and how many it has.</summary>
    public int FirstFace, FaceCount;
}

/// <summary>A face of a convex hull as the card's shader reads it: its outward normal, and how far along it the face lies from the hull's centre.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CardFace(Vector3 Normal, float Offset);

/// <summary>What the card's shader found for a ray: the entry of a body, or one of two values that are none.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CardHit
{
    public const uint Nothing = 0xFFFFFFFF, AskTheProcessor = 0xFFFFFFFE;

    public uint Body;

    /// <summary>
    /// How far along the ray the hit is, as a sum: a float alone would be too coarse far along a long ray. Negative for a ray that starts inside the body: how
    /// deep.
    /// </summary>
    public float Nearest, Further;

    /// <summary>The surface normal, laid onto an octahedron that is unfolded into a square, 16 bits for each axis.</summary>
    public uint Normal;

    public readonly Vector3 UnpackNormal()
    {
        float x = (short)Normal / 32767f, y = (short)(Normal >> 16) / 32767f, z = 1 - MathF.Abs(x) - MathF.Abs(y);
        if (z < 0) (x, y) = ((1 - MathF.Abs(y)) * (x >= 0 ? 1 : -1), (1 - MathF.Abs(x)) * (y >= 0 ? 1 : -1));
        return Vector3.Normalize(new Vector3(x, y, z));
    }
}

/// <summary>
/// Casts the big batches of one space on the graphics card. The bodies are sent with the first batch after a body step, and the shapes when there are new ones.
/// <para>
/// The card works from a middle that is where the batch's middle ray starts. It gets the rays without a radius that stay within <see cref="Cover"/> of that
/// middle; the processor casts the others, and those that the card leaves to it, in the same call.
/// </para>
/// <para>
/// A batch goes in portions. While the card casts one, the processor writes the rays of the next.
/// </para>
/// </summary>
internal sealed unsafe class CardRays(PhysicsSpace space, Accelerator card)
{
    /// <summary>
    /// The fewest rays worth the trip to the card. A card that is awake is faster than 16 cores from below 10,000 rays on. One that falls asleep between two
    /// batches takes about as long as they do for 20,000 to 40,000 rays, and wins above.
    /// </summary>
    internal const int SmallestBatch = 20_000;

    /// <summary>The most rays in a portion. The buffers for rays and hits then stay below 45 MB, and larger ones are no faster.</summary>
    internal const int Portion = 1 << 18;

    /// <summary>How far from the middle the card finds everything, along each axis, in metres.</summary>
    internal const double Cover = 2_000_000;

    /// <summary>How far a later batch's middle ray may start from the middle before the bodies are sent again.</summary>
    private const double Drift = 100_000;

    /// <summary>
    /// How much larger than a primitive its box on the card is, on every side. The card searches the boxes in floats, which at the edge of the cover are good to
    /// an eighth of a metre, and rounds several times.
    /// </summary>
    private const float Margin = 2;

    private readonly ComputeShader _find = card.CreateShader(Spirv("rays"), GpuBinding.Scene, GpuBinding.Buffer, GpuBinding.Buffer, GpuBinding.Buffer, GpuBinding.Buffer,
        GpuBinding.Buffer);
    private readonly Lane[] _lanes = [new Lane(card.CreateWork()), new Lane(card.CreateWork())];

    private readonly List<BoxModel?> _models = [null];
    private GpuBuffer<CardPiece>? _pieces;
    private GpuBuffer<CardFace>? _faces;

    private GpuBuffer<CardBody>? _bodiesUp, _bodies;
    private GpuBuffer<RayInstance>? _instancesUp, _instances;
    private RayScene? _scene;

    private GpuBuffer<CardRay>? _rays;
    private GpuBuffer<CardHit>? _hits;

    private Double3 _middle;

    /// <summary>The body step whose bodies were last written for the card, and whether the card still has to take them.</summary>
    private int _bodyStep;
    private bool _bodiesWaiting;

    /// <summary>1 when a body that the card cannot place reaches into the cover.</summary>
    private int _outsideReachesIn;

    /// <summary>1 when a portion that is being written has a ray for the card.</summary>
    private int _anyForCard;

    internal Accelerator Card { get; } = card;

    /// <summary>
    /// Casts a batch, and returns false without having done anything when the processor has to cast all of it. Only a span of rays up to an invalid one may have
    /// been cast; that one is reported to the space.
    /// </summary>
    internal bool Cast(WorldJobs jobs, Ray* rays, RayHit* hits, int count)
    {
        ref readonly Ray middle = ref rays[count / 2];
        if (space.BodyCount is 0 or > RayScene.MaxCapacity || !RayChecks.IsValid(middle)) return false;

        var start = new Double3(middle.OriginX, middle.OriginY, middle.OriginZ);
        if (_bodyStep != space.BodyStep || !IsWithin(start - _middle, Drift)) WriteBodies(jobs, start);
        if (_outsideReachesIn != 0) return false;

        ReserveRays(Math.Min(count, Portion));
        Lane lane = _lanes[0], other = _lanes[1];
        for (int first = 0; first < count && !space.HasInvalidRay; first += Portion)
        {
            Finish(jobs, lane, rays, hits);
            Send(jobs, lane, rays, hits, first, Math.Min(count - first, Portion));
            (lane, other) = (other, lane);
        }

        Finish(jobs, lane, rays, hits);
        Finish(jobs, other, rays, hits);
        return true;
    }

    /// <summary>Writes a portion of the rays and has the card cast them, unless one is invalid. A portion with no ray for the card is cast here and now.</summary>
    private void Send(WorldJobs jobs, Lane lane, Ray* rays, RayHit* hits, int first, int count)
    {
        _anyForCard = 0;
        jobs.Run(new WriteRaysJob(this, space, rays + first, first, Pointer(lane.Rays!)), count, JobWeightHint.Huge);
        if (space.HasInvalidRay) return;
        if (_anyForCard == 0)
        {
            jobs.Run(new RayBatchJob(space, rays + first, hits + first), count, RayBatchJob.WeightOf(count));
            return;
        }

        GpuWork work = lane.Work;
        if (_bodiesWaiting)
        {
            work.Copy(_bodiesUp!, _bodies!, space.BodyCount);
            work.Copy(_instancesUp!, _instances!, space.BodyCount);
            work.Build(_scene!, _instances!, space.BodyCount);
            _bodiesWaiting = false;
        }

        work.Copy(lane.Rays!, _rays!, count);
        work.Run(_find, (count + 63) / 64, count, _scene!, _rays!, _bodies!, _pieces!, _faces!, _hits!);
        work.Copy(_hits!, lane.Hits!, count);
        work.Start();
        (lane.First, lane.Count) = (first, count);
    }

    /// <summary>Waits for the portion that the card is casting for a lane, if there is one, and writes its hits.</summary>
    private void Finish(WorldJobs jobs, Lane lane, Ray* rays, RayHit* hits)
    {
        if (lane.Count == 0) return;
        lane.Work.Wait();
        jobs.Run(new ReadHitsJob(this, space, rays + lane.First, hits + lane.First, Pointer(lane.Hits!)), lane.Count, JobWeightHint.Huge);
        lane.Count = 0;
    }

    /// <summary>Whether the card can cast a ray right.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsForCard(in Ray ray, out Double3 start)
    {
        start = new Double3(ray.OriginX, ray.OriginY, ray.OriginZ) - _middle;
        return ray.Radius == 0 && IsWithin(start, Cover) && IsWithin(start + Double3.Of(ray.Direction) * ray.Length, Cover);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsWithin(Double3 place, double limit) => Math.Abs(place.X) <= limit && Math.Abs(place.Y) <= limit && Math.Abs(place.Z) <= limit;

    private void WriteBodies(WorldJobs jobs, Double3 middle)
    {
        SendShapes();
        ReserveBodies(space.BodyCount);
        _middle = new Double3(Math.Round(middle.X), Math.Round(middle.Y), Math.Round(middle.Z));
        _outsideReachesIn = 0;
        jobs.Run(new WriteBodiesJob(this, space, Pointer(_bodiesUp!), Pointer(_instancesUp!)), space.BodyCount, JobWeightHint.Large);
        _bodyStep = space.BodyStep;
        _bodiesWaiting = true;
    }

    /// <summary>Builds the models of shapes that were registered since the last time.</summary>
    private void SendShapes()
    {
        ShapeTable table = space.Table;
        if (_models.Count == table.ShapeCount) return;

        for (int shape = _models.Count; shape < table.ShapeCount; shape++)
            _models.Add(Card.CreateBoxModel(Array.ConvertAll(table.PrimitivesOf(table.Shapes[shape]).ToArray(), BoxAround)));
        SendPieces(table.Primitives);
    }

    /// <summary>Sends the primitives of all shapes, and the faces of those that are convex hulls.</summary>
    private void SendPieces(PrimitiveData[] primitives)
    {
        var faces = new List<CardFace>();
        CardPiece[] pieces = Array.ConvertAll(primitives, piece =>
        {
            int firstFace = faces.Count;
            for (int face = 0; piece.Kind == PrimitiveKind.Hull && face < piece.Hull!.FaceCount; face++) faces.Add(new CardFace(piece.Hull.Face(face).Normal, piece.Hull.Face(face).Offset));
            return new CardPiece
            {
                Centre = piece.Centre,
                Radius = piece.Radius,
                AxisX = piece.AxisX,
                HalfLength = piece.HalfLength,
                AxisY = piece.AxisY,
                Kind = (int)piece.Kind,
                AxisZ = piece.AxisZ,
                HalfExtents = piece.HalfExtents,
                FirstFace = firstFace,
                FaceCount = faces.Count - firstFace,
            };
        });
        // A buffer cannot be empty, and without a convex hull nothing reads this one.
        if (faces.Count == 0) faces.Add(default);
        SendAll(ref _pieces, pieces);
        SendAll(ref _faces, CollectionsMarshal.AsSpan(faces));
    }

    private void SendAll<T>([NotNull] ref GpuBuffer<T>? buffer, ReadOnlySpan<T> values) where T : unmanaged
    {
        using GpuBuffer<T> up = Card.CreateBuffer<T>(values.Length, GpuMemory.Upload);
        values.CopyTo(up.Span);
        Replace(ref buffer, values.Length, GpuMemory.Card);
        GpuWork work = _lanes[0].Work;
        work.Copy(up, buffer, values.Length);
        work.Start();
        work.Wait();
    }

    private static BoxBounds BoxAround(PrimitiveData piece)
    {
        Vector3 half = piece.Kind is PrimitiveKind.Box or PrimitiveKind.Hull
            ? Vector3.Abs(piece.AxisX) * piece.HalfExtents.X + Vector3.Abs(piece.AxisY) * piece.HalfExtents.Y + Vector3.Abs(piece.AxisZ) * piece.HalfExtents.Z
            : Vector3.Abs(piece.AxisY) * piece.HalfLength + new Vector3(piece.Radius);
        half += new Vector3(Margin);
        return new BoxBounds(piece.Centre - half, piece.Centre + half);
    }

    private void ReserveBodies(int count)
    {
        if (_scene is not null && _scene.Capacity >= count) return;
        int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)count);
        capacity = Math.Clamp(capacity, 1024, RayScene.MaxCapacity);
        Replace(ref _bodiesUp, capacity, GpuMemory.Upload);
        Replace(ref _bodies, capacity, GpuMemory.Card);
        Replace(ref _instancesUp, capacity, GpuMemory.Upload);
        Replace(ref _instances, capacity, GpuMemory.Card);
        _scene?.Dispose();
        _scene = Card.CreateRayScene(capacity);
    }

    private void ReserveRays(int count)
    {
        if (_rays is not null && _rays.Count >= count) return;
        int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)count);
        Replace(ref _rays, capacity, GpuMemory.Card);
        Replace(ref _hits, capacity, GpuMemory.Card);
        foreach (Lane lane in _lanes)
        {
            Replace(ref lane.Rays, capacity, GpuMemory.Upload);
            Replace(ref lane.Hits, capacity, GpuMemory.Download);
        }
    }

    private void Replace<T>([NotNull] ref GpuBuffer<T>? buffer, int count, GpuMemory memory) where T : unmanaged
    {
        buffer?.Dispose();
        buffer = Card.CreateBuffer<T>(count, memory);
    }

    /// <summary>Where a buffer's values are. They stay there until it is disposed.</summary>
    private static T* Pointer<T>(GpuBuffer<T> buffer) where T : unmanaged => (T*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(buffer.Span));

    private static byte[] Spirv(string name)
    {
        using Stream stream = typeof(CardRays).Assembly.GetManifestResourceStream(name + ".spv") ?? throw new InvalidOperationException($"The shader {name} is not in the assembly.");
        byte[] spirv = new byte[stream.Length];
        stream.ReadExactly(spirv);
        return spirv;
    }

    /// <summary>One portion on its way to the card and back. The card does one after another, so its own buffers need not be there twice.</summary>
    private sealed class Lane(GpuWork work)
    {
        public readonly GpuWork Work = work;
        public GpuBuffer<CardRay>? Rays;
        public GpuBuffer<CardHit>? Hits;

        /// <summary>Which rays of the batch the card has now, if any.</summary>
        public int First, Count;
    }

    private readonly struct WriteBodiesJob(CardRays owner, PhysicsSpace space, CardBody* bodies, RayInstance* instances) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (int entry = start; entry < end; entry++)
            {
                ref readonly BodyEntry body = ref space.Bodies[entry];
                ref readonly ShapeData shape = ref space.Table.Shapes[body.Shape];
                Double3 at = new Double3(body.StartX, body.StartY, body.StartZ) + body.Path - owner._middle;
                if (!IsWithin(at, CardPosition.Limit))
                {
                    // Too far out to be placed. Nothing that the card is given gets there, unless the body is so large that it reaches in.
                    if (IsWithin(at, Cover + Reach.Of(shape.BoundRadius, 0))) Volatile.Write(ref owner._outsideReachesIn, 1);
                    instances[entry] = default;
                    continue;
                }

                bodies[entry] = new CardBody
                {
                    At = new CardPosition(at),
                    Rotation = body.EndRotation,
                    Layers = body.Filter.Layers,
                    Group = body.Filter.Group,
                    FirstPiece = shape.First,
                    // A little more than the swept test's own tolerance at this size, so that whatever that would count as touching is asked for.
                    Touching = 1.1f * MathF.Max(0.01f, 8e-7f * shape.BoundRadius),
                };
                instances[entry] = new RayInstance(owner._models[body.Shape]!, at.ToVector3(), body.EndRotation);
            }
        }
    }

    private readonly struct WriteRaysJob(CardRays owner, PhysicsSpace space, Ray* rays, int first, CardRay* to) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            bool any = false;
            for (int index = start; index < end; index++)
            {
                ref readonly Ray ray = ref rays[index];
                if (!RayChecks.IsValid(ray))
                {
                    space.ReportInvalidRay(first + index);
                    return;
                }

                bool forCard = owner.IsForCard(ray, out Double3 from);
                any |= forCard;
                to[index] = forCard ? new CardRay { From = new CardPosition(from), Way = ray.Direction, Length = ray.Length, Mask = ray.Mask, Group = ray.Group } : default;
            }

            // Written once and not by every range: it lies beside what all cores read for each ray, and each write takes that away from them.
            if (any && Volatile.Read(ref owner._anyForCard) == 0) Volatile.Write(ref owner._anyForCard, 1);
        }
    }

    private readonly struct ReadHitsJob(CardRays owner, PhysicsSpace space, Ray* rays, RayHit* hits, CardHit* from) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (int index = start; index < end; index++)
            {
                ref readonly Ray ray = ref rays[index];
                CardHit found = from[index];
                if (!owner.IsForCard(ray, out _) || found.Body == CardHit.AskTheProcessor)
                {
                    space.Cast(ray, out hits[index]);
                    continue;
                }

                if (found.Body == CardHit.Nothing)
                {
                    hits[index] = default;
                    continue;
                }

                // The card does not know which bodies are gone since the step. What lies behind one is for the processor to find.
                ref readonly BodyEntry body = ref space.Bodies[found.Body];
                if (body.IsGone)
                {
                    space.Cast(ray, out hits[index]);
                    continue;
                }

                double along = (double)found.Nearest + found.Further;
                Vector3 normal = found.UnpackNormal();
                // From inside, the point is halfway to the nearest face.
                Double3 way = along > 0 ? Double3.Of(ray.Direction) * along : Double3.Of(normal) * (-0.5 * along);
                hits[index] = new RayHit
                {
                    Entity = body.Entity,
                    Distance = (float)Math.Max(along, 0),
                    PointX = ray.OriginX + way.X,
                    PointY = ray.OriginY + way.Y,
                    PointZ = ray.OriginZ + way.Z,
                    NormalX = normal.X,
                    NormalY = normal.Y,
                    NormalZ = normal.Z,
                };
            }
        }
    }
}
