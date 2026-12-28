using System.Numerics;
using StarEcs.Scheduling;

namespace StarEcs.Physics;

/// <summary>
/// Two bodies, by their index entries, that the pair search found near each other when the tick begins, or that hit each other in the course of it. A is rigid;
/// an immovable body is B. <paramref name="Patches"/> counts the primitive pairs that are near or hit.
/// </summary>
internal readonly record struct NearPair(int A, int B, int Patches, bool IsNear, bool Hits);

/// <summary>The near pairs one thread found.</summary>
internal sealed class NearBuffer(int capacity) : IThreadChunk<NearBuffer>
{
    public readonly NearPair[] Items = new NearPair[capacity];

    public int Count { get; set; }

    public static NearBuffer Create(int capacity) => new(capacity);

    public void Add(in NearPair pair) => Items[Count++] = pair;
}

/// <summary>A pair of a pile, and where its patches are. Pairs are ordered by pile and then by entry, whichever thread found them.</summary>
internal struct PilePair : IComparable<PilePair>
{
    /// <summary>The lowest entry of the pile.</summary>
    public int Root;

    public int A, B;

    /// <summary>The first patch, how many there is room for, and how many there are.</summary>
    public int FirstPatch, PatchRoom, PatchCount;

    /// <summary>Whether the bodies are in each other. Then their patches do not part them, but only keep them from going deeper.</summary>
    public bool IsInside;

    /// <summary>
    /// The direction in which B gets out of A, how far it is still to go, and how far of that it goes in this tick. All are zero for bodies that are not in each
    /// other, and for ones whose way out is still to be found.
    /// </summary>
    public Vector3 WayOut;
    public float Left, Distance;

    /// <summary>How hard B has been pushed along its way out so far.</summary>
    public float Push;

    /// <summary>
    /// How deep the bodies lay in each other before they got deeper, because they press on each other. They go back to that and not farther, or a body that
    /// carries a stack would be lifted off what it lies on.
    /// </summary>
    public float Pressed;

    /// <summary>What the pair keeps for the next tick.</summary>
    public PairMemory Memory;

    /// <summary>Whether B gets clear of A in this tick, and does not just come nearer to that.</summary>
    public readonly bool GetsOut => Distance > 0 && Distance >= Left;

    /// <summary>Whether the bodies are still in each other when the tick ends.</summary>
    public readonly bool StaysInside => IsInside && !GetsOut;

    /// <summary>Whether the bodies pressed on each other or overlapped.</summary>
    public bool HasContact;

    public readonly int CompareTo(PilePair other)
    {
        int byRoot = Root.CompareTo(other.Root);
        if (byRoot != 0) return byRoot;
        int byA = A.CompareTo(other.A);
        return byA != 0 ? byA : B.CompareTo(other.B);
    }
}

/// <summary>What a pair keeps for the next tick, besides its patches, which begin at <see cref="First"/>.</summary>
internal struct PairMemory
{
    public int First, Count;

    /// <summary>
    /// The direction in which B gets out of A, or zero, in the frame of <see cref="Frame"/>, and how far B's origin is from A's along it once B is out. So a way
    /// that takes many ticks is found only once, and turns with the bodies.
    /// </summary>
    public Vector3 WayOut;
    public float End;

    /// <summary>The heavier of the two bodies, which the other one can hardly turn.</summary>
    public Entity Frame;

    /// <summary>
    /// For how many seconds the bodies have been deep in each other without getting less so, and the least their deepest overlap has been in that time.
    /// </summary>
    public float StuckFor, LeastOverlap;
}

/// <summary>
/// Rigid bodies joined by near pairs, with their pairs, and room for their bodies and patches. The first body stands for everything immovable.
/// <paramref name="LightestInverseMass"/> is the inverse mass of the lightest one.
/// </summary>
internal readonly record struct Pile(int FirstPair, int PairCount, int FirstBody, int BodyRoom, int FirstPatch, int PatchRoom, float LightestInverseMass);

/// <summary>
/// Finds the piles of a tick and solves each one. A pile is a set of rigid bodies that are near one another when the tick begins, directly or through others,
/// and of which some touch in the course of it. Its contacts are solved together, because a push on one body has to go through it to the next: only then does
/// what lies in a hull move with the hull. Bodies that hit with nothing near them are no pile, and neither are near ones that do not touch.
/// </summary>
internal sealed class PileSolver(PhysicsSpace space)
{
    /// <summary>What finding the piles knows of a body entry. Only entries that some near pair names are valid.</summary>
    private struct Member
    {
        public int Parent;

        /// <summary>In the member that stands for its pile: the number of rigid bodies, and whether some pair is near and some pair hits.</summary>
        public int Count;
        public bool IsNear, Hits;
    }

    /// <summary>The bodies of a pair, in the order the pair had when it was remembered.</summary>
    private readonly record struct PairKey(Entity A, Entity B);

    private Member[] _members = [];
    private Pile[] _piles = [];
    private PilePair[] _pairs = [];
    private int _pileCount, _pairCount, _bodyCount, _patchCount;

    /// <summary>What each pair solved in the previous tick kept. Its patches lie in <see cref="_previous"/>.</summary>
    private readonly Dictionary<PairKey, PairMemory> _remembered = [];
    private PatchMemory[] _previous = [];

    /// <summary>The body of each index entry in its pile. Every rigid entry is in one pile at most, so piles solved at the same time do not share one.</summary>
    internal int[] BodyOf = [];
    internal PileBody[] Bodies = [];
    internal Patch[] Patches = [];
    internal PatchMemory[] Memory = [];

    /// <summary>The contact of each pair that has one.</summary>
    internal Contact[] Contacts = [];

    internal PhysicsSpace Space => space;

    /// <summary>Finds and solves the piles among <paramref name="near"/>, and adds their contacts to <paramref name="resolved"/>.</summary>
    internal void Solve<TWorld>(ReadOnlySpan<NearBuffer> near, ContactBuffer resolved) where TWorld : struct, IWorld
    {
        FindPiles(near);
        if (_pileCount > 0) Ecs.ScheduleRange<TWorld, PileJob>(new PileJob(this), _pileCount, JobWeightHint.Huge).Complete();

        _remembered.Clear();
        BodyEntry[] entries = space.Bodies;
        for (int index = 0; index < _pairCount; index++)
        {
            ref readonly PilePair pair = ref _pairs[index];
            if (pair.PatchCount > 0) _remembered.Add(new PairKey(entries[pair.A].Entity, entries[pair.B].Entity), pair.Memory);
            if (pair.HasContact) resolved.Add(Contacts[index], default);
        }

        (_previous, Memory) = (Memory, _previous);
    }

    /// <summary>
    /// Whether the pair was solved in a pile. The paths of its bodies then already take each other into account where <paramref name="patches"/> says, whose A is
    /// the lower of two rigid entries. <paramref name="first"/> is a rigid entry. If <paramref name="staysInside"/>, they are still in each other at the end.
    /// </summary>
    internal bool IsSolved(int first, int second, out ReadOnlySpan<Patch> patches, out bool staysInside)
    {
        patches = default;
        staysInside = false;
        ref readonly BodyEntry a = ref space.Bodies[first];
        ref readonly BodyEntry b = ref space.Bodies[second];
        if (a.Pile < 0 || (b.IsRigid && b.Pile != a.Pile)) return false;

        ReadOnlySpan<PilePair> pairs = PairsOf(a.Pile);
        int found = pairs.BinarySearch(new PilePair { Root = pairs[0].Root, A = b.IsRigid ? Math.Min(first, second) : first, B = b.IsRigid ? Math.Max(first, second) : second });
        if (found < 0) return false;
        staysInside = pairs[found].StaysInside;
        patches = Patches.AsSpan(pairs[found].FirstPatch, pairs[found].PatchCount);
        return true;
    }

    /// <summary>The pairs of a pile.</summary>
    internal ReadOnlySpan<PilePair> PairsOf(int pile) => _pairs.AsSpan(_piles[pile].FirstPair, _piles[pile].PairCount);

    /// <summary>The inverse mass of the lightest body of a pile.</summary>
    internal float LightestIn(int pile) => _piles[pile].LightestInverseMass;

    /// <summary>What the pair kept from the previous tick, if it was solved then, and whether its bodies were the other way round.</summary>
    internal PairMemory Recall([MaybeDead] Entity a, [MaybeDead] Entity b, out bool flipped)
    {
        flipped = false;
        if (_remembered.TryGetValue(new PairKey(a, b), out PairMemory memory)) return memory;
        flipped = _remembered.TryGetValue(new PairKey(b, a), out memory);
        return memory;
    }

    /// <summary>The patches that a pair had in the previous tick.</summary>
    internal ReadOnlySpan<PatchMemory> PatchesOf(in PairMemory memory) => _previous.AsSpan(memory.First, memory.Count);

    private readonly struct PileJob(PileSolver solver) : IRangeJob
    {
        public void ExecuteRange(int start, int end)
        {
            for (int index = start; index < end; index++) new PileStep(solver, solver._piles[index], solver._pairs).Run();
        }
    }

    private void FindPiles(ReadOnlySpan<NearBuffer> near)
    {
        _pileCount = _pairCount = _bodyCount = _patchCount = 0;
        if (_members.Length < space.Bodies.Length)
        {
            _members = new Member[space.Bodies.Length];
            BodyOf = new int[space.Bodies.Length];
        }

        int found = 0;
        bool anyHits = false;
        foreach (NearBuffer buffer in near)
        {
            foreach (ref readonly NearPair pair in buffer.Items.AsSpan(0, buffer.Count))
            {
                _members[pair.A] = new Member { Parent = pair.A, Count = 1 };
                _members[pair.B] = new Member { Parent = pair.B, Count = 1 };
                anyHits |= pair.Hits;
            }

            found += buffer.Count;
        }

        if (!anyHits) return;
        foreach (NearBuffer buffer in near)
        {
            foreach (ref readonly NearPair pair in buffer.Items.AsSpan(0, buffer.Count))
                if (space.Bodies[pair.B].IsRigid)
                    Join(pair.A, pair.B);
        }

        foreach (NearBuffer buffer in near)
        {
            foreach (ref readonly NearPair pair in buffer.Items.AsSpan(0, buffer.Count))
            {
                ref Member root = ref _members[Root(pair.A)];
                root.IsNear |= pair.IsNear;
                root.Hits |= pair.Hits;
            }
        }

        if (_pairs.Length < found) (_pairs, Contacts) = (new PilePair[Math.Max(found, _pairs.Length * 2)], new Contact[Math.Max(found, _pairs.Length * 2)]);
        foreach (NearBuffer buffer in near)
        {
            foreach (ref readonly NearPair pair in buffer.Items.AsSpan(0, buffer.Count))
            {
                int root = Root(pair.A);
                if (_members[root].IsNear && _members[root].Hits) _pairs[_pairCount++] = new PilePair { Root = root, A = pair.A, B = pair.B, PatchRoom = pair.Patches };
            }
        }

        _pairs.AsSpan(0, _pairCount).Sort();
        LayOutPiles();
    }

    /// <summary>Gives every pile its share of the arrays, so that solving one neither allocates nor touches what belongs to another.</summary>
    private void LayOutPiles()
    {
        BodyEntry[] entries = space.Bodies;
        for (int first = 0; first < _pairCount;)
        {
            int root = _pairs[first].Root, end = first, firstPatch = _patchCount;
            float lightest = 0;
            for (; end < _pairCount && _pairs[end].Root == root; end++)
            {
                ref PilePair pair = ref _pairs[end];
                pair.FirstPatch = _patchCount;
                _patchCount += pair.PatchRoom;
                entries[pair.A].Pile = _pileCount;
                if (entries[pair.B].IsRigid) entries[pair.B].Pile = _pileCount;
                BodyOf[pair.A] = BodyOf[pair.B] = 0;
                lightest = MathF.Max(lightest, MathF.Max(entries[pair.A].InverseMass, entries[pair.B].InverseMass));
            }

            int bodies = _members[root].Count + 1;
            if (_pileCount == _piles.Length) Array.Resize(ref _piles, Math.Max(16, _pileCount * 2));
            _piles[_pileCount++] = new Pile(first, end - first, _bodyCount, bodies, firstPatch, _patchCount - firstPatch, lightest);
            _bodyCount += bodies;
            first = end;
        }

        if (Bodies.Length < _bodyCount) Bodies = new PileBody[Math.Max(_bodyCount, Bodies.Length * 2)];
        if (Patches.Length < _patchCount) Patches = new Patch[Math.Max(_patchCount, Patches.Length * 2)];
        if (Memory.Length < _patchCount) Memory = new PatchMemory[Math.Max(_patchCount, Memory.Length * 2)];
    }

    private int Root(int entry)
    {
        while (_members[entry].Parent != entry) entry = _members[entry].Parent = _members[_members[entry].Parent].Parent;
        return entry;
    }

    /// <summary>Makes two bodies members of one pile. The lowest entry stands for it, so the order in which pairs were found does not matter.</summary>
    private void Join(int a, int b)
    {
        (int low, int high) = (Root(a), Root(b));
        if (low == high) return;
        if (low > high) (low, high) = (high, low);
        _members[high].Parent = low;
        _members[low].Count += _members[high].Count;
    }

    /// <summary>The bodies of all piles. Those with an entry are the ones whose paths and velocities the piles changed.</summary>
    internal ReadOnlySpan<PileBody> SolvedBodies => Bodies.AsSpan(0, _bodyCount);
}
