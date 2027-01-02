using System.Numerics;

namespace StarEcs.Physics;

/// <summary>
/// The shortest way by which shape B, whose body origin is at <paramref name="offset"/> from A's, gets out of shape A without turning. Every two pieces that
/// overlap have a shortest way apart of their own, but one such way may lead deeper into another piece, or point against that piece's way, so the shapes need
/// one that clears all their pieces.
///
/// Two pieces are apart if they are so along any one of a few directions. So a way out is a choice of one direction for every two pieces that would be in the
/// way, and it goes just far enough for all of them. The search takes the shortest way it knows. If two pieces overlap at its end, it goes on with one longer
/// way for each direction that parts those two. The first way with a clear end is therefore the shortest there is.
/// </summary>
internal readonly ref struct WayOut(ShapeTable table, in ShapeData shapeA, Quaternion rotationA, in ShapeData shapeB, Quaternion rotationB, Vector3 offset)
{
    /// <summary>
    /// How many ways the search goes on from, and how many it can hold. That finds the shortest way for all but shapes of many pieces that are stuck deep in each
    /// other. They take the best of the ways found by going straight on, which is seldom much longer.
    /// </summary>
    private const int MaxOpened = 64, MaxWays = 1024;

    /// <summary>The most different directions that one way is made of.</summary>
    private const int MaxChoices = 12;

    /// <summary>The most directions along which two pieces can be apart: the faces of two boxes and their edges against each other.</summary>
    private const int MaxDirections = 15;

    /// <summary>
    /// The share of the way through a piece up to which a body is hardly in it, and how many times longer than the overlap its way out then is if it leaves that
    /// piece on the far side.
    /// </summary>
    private const float Shallow = 1f / 3, FarSide = (1 - Shallow) / Shallow;

    /// <summary>How far short of what a direction asks a way may end, in metres, because of rounding. Pieces that touch may overlap by ten times as much.</summary>
    private const float Slack = 1e-3f;

    /// <summary>To how many looks at two pieces that are not near each other a test of two that are comes, if one of them is a convex hull.</summary>
    private const int ConvexLooks = 100;

    private readonly ShapeData _shapeA = shapeA, _shapeB = shapeB;

    /// <summary>How many pairs of pieces are looked at only to find out which are near each other: all of them, unless a shape has a tree.</summary>
    private int LooksPerVisit => _shapeA.Pieces is null && _shapeB.Pieces is null ? _shapeA.Count * _shapeB.Count : _shapeA.Count + _shapeB.Count;

    /// <summary>A direction in which B must go at least so far.</summary>
    private readonly record struct Choice(Vector3 Direction, float Least);

    /// <summary>A way that satisfies its own choice and those of all the ways it goes on from.</summary>
    private readonly record struct Candidate(Vector3 Way, float LengthSquared, Choice Choice, int From);

    /// <summary>How far B must move from where it is. Zero if the two only touch. <paramref name="looked"/> counts the pairs of pieces it looked at.</summary>
    internal Vector3 Find(out int looked)
    {
        looked = 0;
        Span<Candidate> ways = stackalloc Candidate[MaxWays];
        ways[0] = new Candidate(Vector3.Zero, 0, default, -1);
        int count = 1;
        (Vector3 best, float bestLength) = (Vector3.Zero, float.PositiveInfinity);
        for (int opened = 0; ; opened++)
        {
            int shortest = Shortest(ways[..count]);
            Vector3 way = ways[shortest].Way;
            if (ways[shortest].LengthSquared >= bestLength) return best;
            if (!FindDeepest(way, out WorldPrimitive a, out WorldPrimitive b, out _, ref looked)) return way;
            if (opened == MaxOpened || count + 2 * MaxDirections > MaxWays) return best;
            if (opened > 0)
            {
                Vector3 straight = Straight(way, ref looked);
                if (straight.LengthSquared() < bestLength) (best, bestLength) = (straight, straight.LengthSquared());
            }

            GoOn(ways, ref count, shortest, bestLength, a, b);
            // It has been gone on from, so it is never the shortest again.
            ways[shortest] = ways[shortest] with { LengthSquared = float.PositiveInfinity };
        }
    }

    /// <summary>
    /// Whether a way out goes right through a piece that B is hardly in. That is the way out for a body that is squeezed between two sides of a hull, such as the
    /// floor and the ceiling of a room in which it has turned upright. It belongs in the room, and fits there again once it is turned.
    /// </summary>
    internal bool LeadsThrough(Vector3 way)
    {
        int looked = 0;
        if (!FindDeepest(Vector3.Zero, out WorldPrimitive a, out WorldPrimitive b, out SweepHit hit, ref looked)) return false;
        float through = Reach(a, hit.Normal) + Reach(a, -hit.Normal) + Reach(b, hit.Normal) + Reach(b, -hit.Normal);
        return hit.Depth < Shallow * through && way.Length() > FarSide * hit.Depth;
    }

    private static int Shortest(ReadOnlySpan<Candidate> ways)
    {
        int shortest = 0;
        for (int index = 1; index < ways.Length; index++)
            if (ways[index].LengthSquared < ways[shortest].LengthSquared)
                shortest = index;
        return shortest;
    }

    /// <summary>Adds the ways shorter than <paramref name="limit"/>, squared, that go on from one of them so that two pieces, which overlap at its end, are apart.</summary>
    private static void GoOn(Span<Candidate> ways, ref int count, int from, float limit, in WorldPrimitive a, in WorldPrimitive b)
    {
        Span<Choice> choices = stackalloc Choice[MaxChoices];
        int made = 0;
        for (int index = from; ways[index].From >= 0; index = ways[index].From)
        {
            // Of several choices of one direction the last asks for the most, because the way before it did not satisfy it.
            if (Has(choices[..made], ways[index].Choice.Direction)) continue;
            if (made == MaxChoices - 1) return;
            choices[made++] = ways[index].Choice;
        }

        Span<Vector3> directions = stackalloc Vector3[MaxDirections];
        foreach (Vector3 direction in directions[..Directions(a, b, directions)])
        {
            float along = Vector3.Dot(b.Centre - a.Centre - ways[from].Way, direction);
            for (int side = -1; side <= 1; side += 2)
            {
                choices[made] = new Choice(direction * side, Reach(a, direction * side) + Reach(b, direction * -side) - along * side);
                if (TryMeet(choices[..(made + 1)], out Vector3 way) && way.LengthSquared() < limit) ways[count++] = new Candidate(way, way.LengthSquared(), choices[made], from);
            }
        }
    }

    private static bool Has(ReadOnlySpan<Choice> choices, Vector3 direction)
    {
        foreach (ref readonly Choice choice in choices)
            if (Vector3.Dot(choice.Direction, direction) > 1 - 1e-6f)
                return true;
        return false;
    }

    /// <summary>
    /// The shortest way that satisfies all choices, if there is one. The way before it was the shortest for all but the last, which it did not satisfy, so this
    /// one goes exactly as far as the last asks, and as up to two of the others do.
    /// </summary>
    private static bool TryMeet(ReadOnlySpan<Choice> choices, out Vector3 way)
    {
        way = default;
        Choice last = choices[^1];
        float shortest = float.PositiveInfinity;
        Take(last.Direction * last.Least, choices, ref way, ref shortest);
        for (int first = 0; first < choices.Length - 1; first++)
        {
            Choice one = choices[first];
            float cosine = Vector3.Dot(last.Direction, one.Direction), apart = 1 - cosine * cosine;
            if (apart > 1e-6f) Take((last.Direction * (last.Least - one.Least * cosine) + one.Direction * (one.Least - last.Least * cosine)) / apart, choices, ref way, ref shortest);
            for (int second = 0; second < first; second++)
            {
                Choice two = choices[second];
                Vector3 across = Vector3.Cross(one.Direction, two.Direction);
                float volume = Vector3.Dot(last.Direction, across);
                if (MathF.Abs(volume) < 1e-4f) continue;
                Vector3 corner = across * last.Least + Vector3.Cross(two.Direction, last.Direction) * one.Least + Vector3.Cross(last.Direction, one.Direction) * two.Least;
                Take(corner / volume, choices, ref way, ref shortest);
            }
        }

        return shortest < float.PositiveInfinity;
    }

    /// <summary>Takes a way if it is the shortest so far that satisfies all choices.</summary>
    private static void Take(Vector3 candidate, ReadOnlySpan<Choice> choices, ref Vector3 way, ref float shortest)
    {
        float length = candidate.LengthSquared();
        if (!(length < shortest)) return;
        foreach (ref readonly Choice choice in choices)
            if (Vector3.Dot(candidate, choice.Direction) < choice.Least - Slack)
                return;
        (way, shortest) = (candidate, length);
    }

    /// <summary>The way out straight on along a way that does not lead out yet, past one piece after another until none is in the way.</summary>
    private Vector3 Straight(Vector3 way, ref int looked)
    {
        var path = new StraightPath { Forward = Vector3.Normalize(way) };
        while (true)
        {
            path.Gone = 0;
            Visit(way, ref path);
            looked += LooksPerVisit;
            if (path.Gone == 0) break;
            way += path.Forward * path.Gone;
        }

        looked += path.Looked;
        return way;
    }

    /// <summary>Goes on along a straight way past each piece that it is given, as far as it takes B's piece to get out of A's.</summary>
    private ref struct StraightPath : IPieceVisitor
    {
        public Vector3 Forward;

        /// <summary>How far it has gone since the pieces were placed.</summary>
        public float Gone;

        public int Looked;

        public void Visit(scoped in WorldPrimitive a, int indexA, scoped in WorldPrimitive b, int indexB)
        {
            Looked += LooksOf(a, b);
            WorldPrimitive gone = b;
            gone.Centre += Forward * Gone;
            if (!PrimitiveMath.Sweep(a, gone, Vector3.Zero, 0, out _)) return;

            float further = float.PositiveInfinity;
            Span<Vector3> directions = stackalloc Vector3[MaxDirections];
            foreach (Vector3 direction in directions[..Directions(a, gone, directions)])
            {
                float slope = Vector3.Dot(Forward, direction);
                if (MathF.Abs(slope) < 1e-4f) continue;
                Vector3 onward = slope < 0 ? -direction : direction;
                further = MathF.Min(further, (Reach(a, onward) + Reach(gone, -onward) - Vector3.Dot(gone.Centre - a.Centre, onward)) / MathF.Abs(slope));
            }

            Gone += further;
        }
    }

    /// <summary>Gives <paramref name="visitor"/> every two pieces that are near each other when B has gone <paramref name="way"/>.</summary>
    private void Visit<TVisitor>(Vector3 way, ref TVisitor visitor) where TVisitor : struct, IPieceVisitor, allows ref struct =>
        ShapeMath.VisitPieces(table, _shapeA, rotationA, _shapeB, rotationB, offset + way, Vector3.Zero, 0, ref visitor);

    private static int LooksOf(in WorldPrimitive a, in WorldPrimitive b) => a.Kind == PrimitiveKind.Hull || b.Kind == PrimitiveKind.Hull ? ConvexLooks : 1;

    /// <summary>The two pieces that overlap most when B has gone <paramref name="way"/>, as they then stand. False if none overlap by more than touching ones may.</summary>
    private bool FindDeepest(Vector3 way, out WorldPrimitive deepestA, out WorldPrimitive deepestB, out SweepHit deepest, ref int looked)
    {
        var search = new DeepestSearch();
        Visit(way, ref search);
        (deepestA, deepestB, deepest) = (search.A, search.B, search.Hit);
        looked += LooksPerVisit + search.Looked;
        return deepest.Depth > 0;
    }

    /// <summary>Keeps the two pieces that overlap most.</summary>
    private struct DeepestSearch : IPieceVisitor
    {
        public WorldPrimitive A, B;
        public SweepHit Hit;
        public int Looked;

        public void Visit(in WorldPrimitive a, int indexA, in WorldPrimitive b, int indexB)
        {
            Looked += LooksOf(a, b);
            if (PrimitiveMath.Sweep(a, b, Vector3.Zero, 0, out SweepHit hit) && hit.Depth > Hit.Depth) (A, B, Hit) = (a, b, hit);
        }
    }

    /// <summary>
    /// The directions along which two pieces can be apart. For two boxes these are all there are. A round piece has one for every point of it, and a convex hull
    /// has many: the one in which the two are nearest to being apart now, and enough others that some lead every way.
    /// </summary>
    private static int Directions(in WorldPrimitive a, in WorldPrimitive b, Span<Vector3> directions)
    {
        if (a.Kind != PrimitiveKind.Box || b.Kind != PrimitiveKind.Box)
        {
            Vector3 nearest = PrimitiveMath.Measure(a, b).Normal, across = PrimitiveMath.SquareTo(nearest);
            (directions[0], directions[1], directions[2]) = (nearest, across, Vector3.Cross(nearest, across));
            return 3;
        }

        (directions[0], directions[1], directions[2], directions[3], directions[4], directions[5]) = (a.AxisX, a.AxisY, a.AxisZ, b.AxisX, b.AxisY, b.AxisZ);
        int count = 6;
        for (int edgeA = 0; edgeA < 3; edgeA++)
        {
            for (int edgeB = 3; edgeB < 6; edgeB++)
            {
                Vector3 direction = Vector3.Cross(directions[edgeA], directions[edgeB]);
                float length = direction.Length();
                if (length < 1e-3f) continue;
                // Boxes that stand square to each other have edges that ask for the direction of a face again.
                direction /= length;
                bool isFace = false;
                for (int face = 0; face < 6; face++) isFace |= MathF.Abs(Vector3.Dot(direction, directions[face])) > 1 - 1e-6f;
                if (!isFace) directions[count++] = direction;
            }
        }

        return count;
    }

    /// <summary>How far a piece reaches from its centre along a direction.</summary>
    private static float Reach(in WorldPrimitive piece, Vector3 direction) => piece.Kind == PrimitiveKind.Hull
        ? HullMath.Reach(piece, direction)
        : PrimitiveMath.ProjectedRadius(piece, direction) + MathF.Abs(Vector3.Dot(piece.HalfSegment, direction)) + piece.Radius;
}
