using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace StarEcs.Physics;

/// <summary>
/// A convex solid worked out once, at registration: its corners, flat faces and edges, around the middle of its bounding box. All of its numbers lie in one
/// array, coordinate after coordinate, each padded to a whole number of vectors, so a test of one hull reads a few neighbouring cache lines eight lanes at a
/// time.
/// </summary>
internal sealed class HullData
{
    /// <summary>The fewest and most points a hull may be given.</summary>
    internal const int MinPoints = 4, MaxPoints = 64;

    /// <summary>The most edges a solid with that many corners can have, a whole number of vectors.</summary>
    internal const int MaxEdges = 192;

    /// <summary>
    /// The numbers of an edge: where it starts, its unit direction, its length, the normals of its two faces, and how many times as far as along either normal
    /// something can lie along a direction between them, which is one over the cosine of half their angle.
    /// </summary>
    internal const int EdgeValues = 14;

    internal readonly int CornerCount, FaceCount, EdgeCount;

    /// <summary>The distance between the coordinates of the corners, of the faces and of the edges in the array: their counts, padded to whole vectors.</summary>
    internal readonly int CornerStride, FaceStride, EdgeStride;

    /// <summary>The middle of the solid's bounding box, which its corners are relative to.</summary>
    internal readonly Vector3 Centre;

    /// <summary>Half the solid's bounding box.</summary>
    internal readonly Vector3 HalfExtents;

    /// <summary>The radius of the sphere around <see cref="Centre"/> that holds the solid.</summary>
    internal readonly float BoundRadius;

    /// <summary>The solid reaches at least this far from <see cref="Centre"/> in every direction. Negative when the centre is outside of it.</summary>
    internal readonly float InnerRadius;

    private readonly float[] _values;
    private readonly int[] _faceStarts;
    private readonly byte[] _faceCorners;

    /// <summary>
    /// A solid with the given <paramref name="corners"/>, relative to <paramref name="centre"/>, and faces, each with its outward unit normal, its distance along
    /// it and its corners counter-clockwise as seen from outside.
    /// </summary>
    internal HullData(ReadOnlySpan<Vector3> corners, Vector3 centre, Vector3 halfExtents, IReadOnlyList<(Vector3 Normal, float Offset, int[] Corners)> faces)
    {
        (Centre, HalfExtents) = (centre, halfExtents);
        (CornerCount, FaceCount, EdgeCount) = (corners.Length, faces.Count, faces.Sum(face => face.Corners.Length) / 2);
        (CornerStride, FaceStride, EdgeStride) = (Padded(CornerCount), Padded(FaceCount), Padded(EdgeCount));
        _values = new float[3 * CornerStride + 4 * FaceStride + EdgeValues * EdgeStride];

        // Lanes past the last corner or edge repeat the first, which changes no greatest or least value; those past the last face lie beyond everything.
        for (int lane = 0; lane < CornerStride; lane++)
        {
            Vector3 corner = corners[lane < CornerCount ? lane : 0];
            Put(0, CornerStride, lane, corner);
            BoundRadius = MathF.Max(BoundRadius, corner.Length());
        }

        InnerRadius = faces.Min(face => face.Offset) is var inner && inner >= 0 ? inner : -BoundRadius;
        _faceStarts = new int[FaceCount + 1];
        _faceCorners = new byte[2 * EdgeCount];
        var sideOf = new Dictionary<(int From, int To), int>();
        for (int face = 0; face < FaceStride; face++)
        {
            (Vector3 normal, float offset, int[] loop) = face < FaceCount ? faces[face] : (Vector3.Zero, float.PositiveInfinity, []);
            Put(FacesAt, FaceStride, face, normal);
            _values[FacesAt + 3 * FaceStride + face] = offset;
            if (face >= FaceCount) continue;
            _faceStarts[face + 1] = _faceStarts[face] + loop.Length;
            for (int corner = 0; corner < loop.Length; corner++)
            {
                _faceCorners[_faceStarts[face] + corner] = (byte)loop[corner];
                sideOf.Add((loop[corner], loop[(corner + 1) % loop.Length]), face);
            }
        }

        // An edge runs counter-clockwise around its first face, so it points along the cross product of its first face's normal and its second's.
        int edge = 0;
        foreach (((int from, int to), int face) in sideOf)
            if (from < to)
                PutEdge(edge++, corners[from], corners[to], faces[face].Normal, faces[sideOf[(to, from)]].Normal);
        for (; edge < EdgeStride; edge++)
            for (int value = 0; value < EdgeValues; value++)
                _values[EdgesAt + value * EdgeStride + edge] = _values[EdgesAt + value * EdgeStride];
    }

    private int FacesAt => 3 * CornerStride;

    private int EdgesAt => FacesAt + 4 * FaceStride;

    /// <summary>The first corner's X. The corners' Y and Z follow, <see cref="CornerStride"/> apart.</summary>
    internal ref float Corners
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref MemoryMarshal.GetArrayDataReference(_values);
    }

    /// <summary>The first face's normal's X. Its Y and Z and the face's offset follow, <see cref="FaceStride"/> apart.</summary>
    internal ref float Faces
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref Unsafe.Add(ref Corners, FacesAt);
    }

    /// <summary>The first edge's start's X. The rest of its <see cref="EdgeValues"/> numbers follow, <see cref="EdgeStride"/> apart.</summary>
    internal ref float Edges
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ref Unsafe.Add(ref Corners, EdgesAt);
    }

    /// <summary>The solid around <paramref name="points"/>, which are finite, or null when they all lie in one plane.</summary>
    internal static HullData? Around(ReadOnlySpan<Vector3> points) => HullBuilder.Build(points);

    /// <summary>A box around the origin, along the axes.</summary>
    internal static HullData Box(Vector3 halfExtents)
    {
        Span<Vector3> corners = stackalloc Vector3[8];
        for (int corner = 0; corner < 8; corner++) corners[corner] = new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1) * halfExtents;
        return new HullData(corners, Vector3.Zero, halfExtents,
        [
            (-Vector3.UnitX, halfExtents.X, [0, 4, 6, 2]), (Vector3.UnitX, halfExtents.X, [1, 3, 7, 5]),
            (-Vector3.UnitY, halfExtents.Y, [0, 1, 5, 4]), (Vector3.UnitY, halfExtents.Y, [2, 6, 7, 3]),
            (-Vector3.UnitZ, halfExtents.Z, [0, 2, 3, 1]), (Vector3.UnitZ, halfExtents.Z, [4, 5, 7, 6]),
        ]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Vector3 Corner(int index)
    {
        ref float x = ref Unsafe.Add(ref Corners, index);
        return new Vector3(x, Unsafe.Add(ref x, CornerStride), Unsafe.Add(ref x, 2 * CornerStride));
    }

    /// <summary>The outward unit normal of a face, and how far along it the face lies from <see cref="Centre"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal (Vector3 Normal, float Offset) Face(int index)
    {
        ref float x = ref Unsafe.Add(ref Faces, index);
        return (new Vector3(x, Unsafe.Add(ref x, FaceStride), Unsafe.Add(ref x, 2 * FaceStride)), Unsafe.Add(ref x, 3 * FaceStride));
    }

    /// <summary>The corners of a face, in order around it.</summary>
    internal ReadOnlySpan<byte> FaceCorners(int index) => _faceCorners.AsSpan(_faceStarts[index].._faceStarts[index + 1]);

    /// <summary>An edge: where it starts, its unit direction, its length and its two faces' normals.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal HullEdge Edge(int index) => new(EdgeVector(index, 0), EdgeVector(index, 3), Unsafe.Add(ref Edges, index + 6 * EdgeStride), EdgeVector(index, 7), EdgeVector(index, 10));

    /// <summary>Writes an edge's direction and its two faces' normals, nine numbers that lie <paramref name="stride"/> apart.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CopyEdge(int index, ref float to, nuint stride)
    {
        ref float edge = ref Unsafe.Add(ref Edges, index);
        nuint from = (nuint)EdgeStride;
        for (nuint value = 0; value < 3; value++)
        {
            Unsafe.Add(ref to, value * stride) = Unsafe.Add(ref edge, (3 + value) * from);
            Unsafe.Add(ref to, (3 + value) * stride) = Unsafe.Add(ref edge, (7 + value) * from);
            Unsafe.Add(ref to, (6 + value) * stride) = Unsafe.Add(ref edge, (10 + value) * from);
        }
    }

    /// <summary>The corner that reaches farthest along <paramref name="direction"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int Farthest(Vector3 direction)
    {
        ref float x = ref Corners;
        nuint stride = (nuint)CornerStride;
        Vector256<float> alongX = Vector256.Create(direction.X), alongY = Vector256.Create(direction.Y), alongZ = Vector256.Create(direction.Z);
        Vector256<float> best = Along(ref x, stride, 0, alongX, alongY, alongZ);
        Vector256<int> bestAt = Vector256<int>.Zero;
        for (nuint at = 8; at < stride; at += 8)
        {
            Vector256<float> reach = Along(ref x, stride, at, alongX, alongY, alongZ);
            Vector256<float> better = Avx.CompareGreaterThan(reach, best);
            best = Avx.Max(reach, best);
            bestAt = Avx2.BlendVariable(bestAt, Vector256.Create((int)at), better.AsInt32());
        }

        int lane = LaneOfGreatest(best, out _);
        return bestAt.GetElement(lane) + lane;
    }

    /// <summary>The face whose plane <paramref name="point"/> lies highest above, and how high: negative when the point is inside.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int FaceBelow(Vector3 point, out float height)
    {
        ref float x = ref Faces;
        nuint stride = (nuint)FaceStride;
        Vector256<float> pointX = Vector256.Create(point.X), pointY = Vector256.Create(point.Y), pointZ = Vector256.Create(point.Z);
        Vector256<float> best = Along(ref x, stride, 0, pointX, pointY, pointZ) - Vector256.LoadUnsafe(ref x, 3 * stride);
        Vector256<int> bestAt = Vector256<int>.Zero;
        for (nuint at = 8; at < stride; at += 8)
        {
            Vector256<float> above = Along(ref x, stride, at, pointX, pointY, pointZ) - Vector256.LoadUnsafe(ref x, 3 * stride + at);
            Vector256<float> better = Avx.CompareGreaterThan(above, best);
            best = Avx.Max(above, best);
            bestAt = Avx2.BlendVariable(bestAt, Vector256.Create((int)at), better.AsInt32());
        }

        int lane = LaneOfGreatest(best, out height);
        return bestAt.GetElement(lane) + lane;
    }

    /// <summary>The face that looks most along <paramref name="direction"/>.</summary>
    internal int FaceAlong(Vector3 direction)
    {
        ref float x = ref Faces;
        nuint stride = (nuint)FaceStride;
        Vector256<float> alongX = Vector256.Create(direction.X), alongY = Vector256.Create(direction.Y), alongZ = Vector256.Create(direction.Z);
        Vector256<float> best = Vector256.Create(float.NegativeInfinity);
        Vector256<int> bestAt = Vector256<int>.Zero;
        for (nuint at = 0; at < stride; at += 8)
        {
            Vector256<float> along = Along(ref x, stride, at, alongX, alongY, alongZ);
            bestAt = Avx2.BlendVariable(bestAt, Vector256.Create((int)at), Avx.CompareGreaterThan(along, best).AsInt32());
            best = Avx.Max(along, best);
        }

        int lane = LaneOfGreatest(best, out _);
        return bestAt.GetElement(lane) + lane;
    }

    /// <summary>The products of eight vectors, whose X, Y and Z lie <paramref name="stride"/> apart, with one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<float> Along(ref float x, nuint stride, nuint at, Vector256<float> alongX, Vector256<float> alongY, Vector256<float> alongZ) =>
        Fma.MultiplyAdd(Vector256.LoadUnsafe(ref x, at), alongX,
            Fma.MultiplyAdd(Vector256.LoadUnsafe(ref x, stride + at), alongY, Vector256.LoadUnsafe(ref x, 2 * stride + at) * alongZ));

    /// <summary>The first lane that holds the greatest of eight values.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int LaneOfGreatest(Vector256<float> values, out float greatest)
    {
        Vector128<float> half = Sse.Max(values.GetLower(), values.GetUpper());
        half = Sse.Max(half, Sse.MoveHighToLow(half, half));
        half = Sse.MaxScalar(half, Sse3.MoveHighAndDuplicate(half));
        greatest = half.ToScalar();
        return BitOperations.TrailingZeroCount(Avx.CompareEqual(values, Vector256.Create(greatest)).ExtractMostSignificantBits());
    }

    private Vector3 EdgeVector(int edge, int value)
    {
        ref float x = ref Unsafe.Add(ref Edges, edge + value * EdgeStride);
        return new Vector3(x, Unsafe.Add(ref x, EdgeStride), Unsafe.Add(ref x, 2 * EdgeStride));
    }

    private void PutEdge(int edge, Vector3 from, Vector3 to, Vector3 firstNormal, Vector3 secondNormal)
    {
        double x = (double)to.X - from.X, y = (double)to.Y - from.Y, z = (double)to.Z - from.Z, length = Math.Sqrt(x * x + y * y + z * z);
        Put(EdgesAt, EdgeStride, edge, from);
        Put(EdgesAt + 3 * EdgeStride, EdgeStride, edge, new Vector3((float)(x / length), (float)(y / length), (float)(z / length)));
        _values[EdgesAt + 6 * EdgeStride + edge] = (float)length;
        Put(EdgesAt + 7 * EdgeStride, EdgeStride, edge, firstNormal);
        Put(EdgesAt + 10 * EdgeStride, EdgeStride, edge, secondNormal);
        _values[EdgesAt + 13 * EdgeStride + edge] = 2 / (firstNormal + secondNormal).Length();
    }

    private void Put(int at, int stride, int lane, Vector3 vector) => (_values[at + lane], _values[at + stride + lane], _values[at + 2 * stride + lane]) = (vector.X, vector.Y, vector.Z);

    private static int Padded(int count) => (count + 7) & ~7;
}

/// <summary>An edge of a convex solid, which points along the cross product of its first face's normal and its second's.</summary>
internal readonly record struct HullEdge(Vector3 Start, Vector3 Direction, float Length, Vector3 FirstNormal, Vector3 SecondNormal);
