using System.Numerics;

namespace StarEcs.Physics;

/// <summary>
/// Builds the smallest convex solid around a set of points. It starts from a tetrahedron and adds the farthest point outside until none is left, replacing the
/// triangles the point sees with a fan of new ones. Then it merges triangles that lie in one plane into flat faces, so a face rests on another as one patch.
/// <para>
/// Points come from models in floats, so points meant to lie in one plane are off it by rounding. A point no farther outside than the slack, a few times that
/// rounding, counts as inside, and triangles whose corners all lie within a few slacks of one plane, and that face the same way, are one face. Where a finely
/// rounded side bends away from that plane, the triangles within the slacks need not form a convex face, and a tighter limit is tried.
/// </para>
/// <para>
/// Such points make triangles far thinner than they are long, for which the side a point lies on is lost in the rounding of doubles, and one wrong side leaves a
/// surface that does not close. So the points are put on a grid much finer than a float, and sides are told apart in whole numbers, exactly.
/// </para>
/// </summary>
internal static class HullBuilder
{
    /// <summary>The slack, as a fraction of the size of the solid and of its distance from the body's origin.</summary>
    private const double Slack = 1e-6;

    /// <summary>How many slacks a corner may lie off the plane of its face.</summary>
    private const double FaceSlacks = 4;

    /// <summary>The limits tried for the corners of one face, in slacks. When none gives a convex face, its first triangle is a face by itself.</summary>
    private static readonly double[] FaceLimits = [FaceSlacks, 1, 0.25];

    /// <summary>How many slacks thick a solid must be; a thinner one is flat.</summary>
    private const double FlatSlacks = 10;

    /// <summary>
    /// The bits of a coordinate on the grid, besides its sign. Two points are then at most 2^41 cells apart along an axis, so six times the volume of a tetrahedron,
    /// a sum of six products of three such distances, fits in 127 bits.
    /// </summary>
    private const int GridBits = 40;

    /// <summary>A place on the grid, or the way from one to another.</summary>
    private readonly record struct Cell(Int128 X, Int128 Y, Int128 Z)
    {
        public static Cell operator -(Cell a, Cell b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static Int128 Dot(Cell a, Cell b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Cell Cross(Cell a, Cell b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public Double3 Times(double size) => new((double)X * size, (double)Y * size, (double)Z * size);
    }

    /// <summary>A triangle of the unfinished solid, its corners counter-clockwise from outside, and the direction square to it on the grid.</summary>
    private sealed class Triangle(int a, int b, int c, Cell square, Double3 normal, double offset, double area)
    {
        public readonly int[] Corners = [a, b, c];
        public readonly Cell Square = square;
        public readonly Double3 Normal = normal;
        public readonly double Area = area;
        public bool IsRemoved, IsSeen;

        /// <summary>The flat face the triangle belongs to, or -1 before it has one.</summary>
        public int Face = -1;

        public double Height(Double3 point) => Double3.Dot(Normal, point) - offset;
    }

    /// <summary>The solid around <paramref name="points"/>, which are finite, or null when they all lie in one plane.</summary>
    internal static HullData? Build(ReadOnlySpan<Vector3> points)
    {
        Vector3 low = points[0], high = points[0];
        foreach (Vector3 point in points) (low, high) = (Vector3.Min(low, point), Vector3.Max(high, point));
        Vector3 centre = low * 0.5f + high * 0.5f, extents = high * 0.5f - low * 0.5f;
        double reach = Math.Max(low.Length(), high.Length()) + 2.0 * extents.Length();

        var local = new Vector3[points.Length];
        for (int index = 0; index < local.Length; index++) local[index] = points[index] - centre;
        var solid = new Solid(local, CellSize(local), Slack * reach);
        if (!solid.Start()) return null;
        return solid.Grow() && solid.Finish(centre, extents) is { } hull
            ? hull
            : throw new InvalidOperationException($"No convex solid was found around the {points.Length} points of a hull centred on {centre}.");
    }

    /// <summary>The size of the grid's cells: a power of two, so a place on the grid has an exact point.</summary>
    private static double CellSize(Vector3[] corners)
    {
        float farthest = corners.Max(corner => MathF.Max(MathF.Abs(corner.X), MathF.Max(MathF.Abs(corner.Y), MathF.Abs(corner.Z))));
        return farthest > 0 ? Math.ScaleB(1, Math.ILogB(farthest) + 1 - GridBits) : 1;
    }

    private static Cell OnGrid(Vector3 corner, double cellSize) =>
        new((Int128)Math.Round(corner.X / cellSize), (Int128)Math.Round(corner.Y / cellSize), (Int128)Math.Round(corner.Z / cellSize));

    /// <summary>The unfinished solid. Every pair of neighbouring corners belongs to two triangles, one for each direction around it.</summary>
    private sealed class Solid(Vector3[] corners, double cellSize, double slack)
    {
        private readonly Cell[] _cells = [.. corners.Select(corner => OnGrid(corner, cellSize))];
        private readonly Double3[] _points = [.. corners.Select(corner => OnGrid(corner, cellSize).Times(cellSize))];
        private readonly List<Triangle> _triangles = [];

        /// <summary>The triangle whose boundary runs from one corner to another, at index <c>from * 64 + to</c>.</summary>
        private readonly Triangle?[] _besideEdge = new Triangle?[HullData.MaxPoints * HullData.MaxPoints];

        /// <summary>Starts with the tetrahedron of four points far apart; false when all points lie in one plane.</summary>
        public bool Start()
        {
            double flat = FlatSlacks * slack;
            int a = Farthest(point => Length(point - _points[0]), out _);
            int b = Farthest(point => Length(point - _points[a]), out double length);
            if (length <= flat) return false;
            Double3 along = (_points[b] - _points[a]) * (1 / length);
            int c = Farthest(point => Length(Double3.Cross(point - _points[a], along)), out double width);
            if (width <= flat) return false;
            Double3 square = Double3.Cross(_points[b] - _points[a], _points[c] - _points[a]);
            square *= 1 / Length(square);
            int d = Farthest(point => Math.Abs(Double3.Dot(point - _points[a], square)), out double height);
            if (height <= flat) return false;

            // The three corners are counter-clockwise seen from the side the fourth is not on.
            if (Double3.Dot(_points[d] - _points[a], square) > 0) (b, c) = (c, b);
            return Add(a, b, c) && Add(a, c, d) && Add(c, b, d) && Add(b, a, d);
        }

        /// <summary>
        /// Adds the farthest point outside until every point is inside; false when the surface does not close. Beyond a sharp end, where no triangle faces outward,
        /// a point can be far from the solid and yet hardly above any triangle, so when none is higher than the slack, its true distance counts.
        /// </summary>
        public bool Grow()
        {
            for (int round = 0; round < 4 * _points.Length; round++)
            {
                Triangle? facing = null;
                int farthest = 0;
                double height = slack;
                foreach (Triangle triangle in _triangles)
                {
                    for (int point = 0; point < _points.Length; point++)
                        if (triangle.Height(_points[point]) is var above && above > height) (facing, farthest, height) = (triangle, point, above);
                }

                if (facing is null) (facing, farthest) = FindBeyondAnEnd();
                if (facing is null) return true;
                if (!Raise(facing, farthest)) return false;
            }

            return false;
        }

        /// <summary>The point farthest from the solid, if that is more than the slack, and the triangle it lies highest above. No point is higher than the slack.</summary>
        private (Triangle? Facing, int Point) FindBeyondAnEnd()
        {
            (Triangle? facing, int farthest, double most) = (null, 0, slack);
            for (int point = 0; point < _points.Length; point++)
            {
                (Triangle? highest, double height, double nearest) = (null, 0, double.PositiveInfinity);
                foreach (Triangle triangle in _triangles)
                {
                    double above = triangle.Height(_points[point]);
                    if (above <= 0 || !Sees(point, triangle)) continue;
                    nearest = Math.Min(nearest, Distance(_points[point], triangle));
                    if (above > height) (highest, height) = (triangle, above);
                }

                if (highest is not null && nearest > most) (facing, farthest, most) = (highest, point, nearest);
            }

            return (facing, farthest);
        }

        /// <summary>Whether a point lies above a triangle, exactly: not when it is level with it.</summary>
        private bool Sees(int point, Triangle triangle) => Cell.Dot(triangle.Square, _cells[point] - _cells[triangle.Corners[0]]) > 0;

        /// <summary>The distance from a point above a triangle to it.</summary>
        private double Distance(Double3 point, Triangle triangle)
        {
            double nearest = double.PositiveInfinity;
            bool isOver = true;
            for (int side = 0; side < 3; side++)
            {
                Double3 from = _points[triangle.Corners[side]], to = _points[triangle.Corners[(side + 1) % 3]];
                isOver &= Double3.Dot(Double3.Cross(triangle.Normal, to - from), point - from) >= 0;
                nearest = Math.Min(nearest, Distance(point, from, to));
            }

            return isOver ? triangle.Height(point) : nearest;
        }

        /// <summary>The distance from a point to a segment.</summary>
        private static double Distance(Double3 point, Double3 from, Double3 to)
        {
            Double3 along = to - from;
            double lengthSquared = Double3.Dot(along, along), at = lengthSquared > 0 ? Math.Clamp(Double3.Dot(point - from, along) / lengthSquared, 0, 1) : 0;
            return Length(point - from - along * at);
        }

        /// <summary>
        /// Replaces every triangle the point sees, from <paramref name="facing"/> outward, with a fan from the point to the rim of what it sees. The slack says
        /// whether a point is worth adding, not what it sees: a thin triangle left standing because the point is only a little above it would be folded over.
        /// </summary>
        private bool Raise(Triangle facing, int point)
        {
            var seen = new List<Triangle> { facing };
            facing.IsSeen = true;
            var rim = new List<(int From, int To)>();
            for (int index = 0; index < seen.Count; index++)
            {
                int[] loop = seen[index].Corners;
                for (int side = 0; side < 3; side++)
                {
                    int from = loop[side], to = loop[(side + 1) % 3];
                    Triangle beyond = _besideEdge[to * HullData.MaxPoints + from]!;
                    if (beyond.IsSeen) continue;
                    if (!Sees(point, beyond))
                    {
                        rim.Add((from, to));
                        continue;
                    }

                    beyond.IsSeen = true;
                    seen.Add(beyond);
                }
            }

            foreach (Triangle triangle in seen)
            {
                triangle.IsRemoved = true;
                for (int side = 0; side < 3; side++) _besideEdge[triangle.Corners[side] * HullData.MaxPoints + triangle.Corners[(side + 1) % 3]] = null;
            }

            _triangles.RemoveAll(triangle => triangle.IsRemoved);
            return rim.All(side => Add(side.From, side.To, point));
        }

        /// <summary>Merges the triangles into flat faces and packs the solid; null when they do not form a closed one.</summary>
        public HullData? Finish(Vector3 centre, Vector3 extents)
        {
            var merged = new List<(List<int> Loop, Double3 Normal, double Offset)>();
            foreach (Triangle seed in _triangles.OrderByDescending(triangle => triangle.Area))
            {
                if (seed.Face >= 0) continue;
                if (Merge(seed, merged.Count) is not { } face) return null;
                merged.Add(face);
            }

            DropCornersInLine([.. merged.Select(face => face.Loop)]);
            int[] used = [.. merged.SelectMany(face => face.Loop).Distinct().Order()];
            var faces = new List<(Vector3, float, int[])>();
            var sides = new HashSet<(int From, int To)>();
            foreach ((List<int> loop, Double3 normal, double offset) in merged)
            {
                faces.Add((normal.ToVector3(), (float)offset, [.. loop.Select(corner => Array.IndexOf(used, corner))]));
                for (int corner = 0; corner < loop.Count; corner++)
                    if (!sides.Add((loop[corner], loop[(corner + 1) % loop.Count])))
                        return null;
            }

            if (sides.Any(side => !sides.Contains((side.To, side.From))) || used.Length - sides.Count / 2 + faces.Count != 2) return null;
            return new HullData([.. used.Select(corner => corners[corner])], centre, extents, faces);
        }

        /// <summary>
        /// Makes a face of the seed and the triangles joined to it that lie in its plane: its corners in order, its outward normal and its distance along it. Null
        /// when the seed itself does not lie on the solid's surface.
        /// </summary>
        private (List<int> Loop, Double3 Normal, double Offset)? Merge(Triangle seed, int face)
        {
            foreach (double limit in FaceLimits)
            {
                List<Triangle> joined = Spread(seed, face, limit * slack);
                if (Rim(joined, face) is { } loop && Plane(loop) is { } plane) return (loop, plane.Normal, plane.Offset);
                foreach (Triangle triangle in joined) triangle.Face = -1;
            }

            seed.Face = face;
            List<int> alone = [.. seed.Corners];
            if (Plane(alone) is { } own) return (alone, own.Normal, own.Offset);

            // The normal of a sliver no wider than the limit is noise. Any plane that holds every point serves for one.
            double longest = Enumerable.Range(0, 3).Max(side => Length(_points[alone[(side + 1) % 3]] - _points[alone[side]]));
            return 2 * seed.Area <= 2 * FaceSlacks * slack * longest ? (alone, seed.Normal, Support(seed.Normal)) : null;
        }

        /// <summary>
        /// Gives a face to the seed and every triangle joined to it whose corners lie within <paramref name="limit"/> of the seed's plane. Near a sharp end the
        /// triangles of the far side lie as close to that plane, but face away from it: taking them in would cut the end off.
        /// </summary>
        private List<Triangle> Spread(Triangle seed, int face, double limit)
        {
            seed.Face = face;
            var joined = new List<Triangle> { seed };
            for (int index = 0; index < joined.Count; index++)
            {
                for (int side = 0; side < 3; side++)
                {
                    Triangle beyond = Beyond(joined[index], side);
                    if (beyond.Face >= 0 || Double3.Dot(beyond.Normal, seed.Normal) <= 0 || !beyond.Corners.All(corner => Math.Abs(seed.Height(_points[corner])) <= limit)) continue;
                    beyond.Face = face;
                    joined.Add(beyond);
                }
            }

            return joined;
        }

        /// <summary>The corners around a face of joined triangles, walked along its rim; null when the rim is not one loop.</summary>
        private List<int>? Rim(List<Triangle> joined, int face)
        {
            var sides = joined.SelectMany(triangle => Enumerable.Range(0, 3).Select(side => (Triangle: triangle, Side: side)))
                .Where(side => Beyond(side.Triangle, side.Side).Face != face).ToList();
            if (sides.Count < 3) return null;
            var loop = new List<int>();
            (Triangle at, int along) = sides[0];
            do
            {
                loop.Add(at.Corners[along]);
                if (loop.Count > sides.Count) return null;

                // The next side of the rim is found by turning around the side's end, across the triangles of the same face.
                along = (along + 1) % 3;
                for (int turns = 0; Beyond(at, along) is var beyond && beyond.Face == face; turns++)
                {
                    if (turns > joined.Count) return null;
                    along = Array.IndexOf(beyond.Corners, at.Corners[along]);
                    at = beyond;
                }
            }
            while (at != sides[0].Triangle || along != sides[0].Side);
            return loop.Count == sides.Count ? loop : null;
        }

        private Triangle Beyond(Triangle triangle, int side) => _besideEdge[triangle.Corners[(side + 1) % 3] * HullData.MaxPoints + triangle.Corners[side]]!;

        /// <summary>
        /// Drops the corners between only two faces that lie on the line between their neighbours but for rounding: they are points of an edge, and no corners of the
        /// solid. One that lies off that line is where two faces run out to a sharp end, and stays.
        /// </summary>
        private void DropCornersInLine(List<int>[] loops)
        {
            // The corners dropped from between two others, which must stay near the line when one of those is dropped in turn.
            var dropped = new Dictionary<(int, int), List<int>>();
            List<int> Between(int one, int other) => dropped.GetValueOrDefault((Math.Min(one, other), Math.Max(one, other))) ?? [];
            foreach (int corner in loops.SelectMany(loop => loop).GroupBy(corner => corner).Where(group => group.Count() == 2).Select(group => group.Key).ToArray())
            {
                List<int>[] around = [.. loops.Where(loop => loop.Contains(corner))];
                if (around.Any(loop => loop.Count <= 3)) continue;
                int at = around[0].IndexOf(corner), before = around[0][(at + around[0].Count - 1) % around[0].Count], after = around[0][(at + 1) % around[0].Count];
                List<int> inside = [corner, .. Between(before, corner), .. Between(corner, after)];
                if (inside.Any(point => Distance(_points[point], _points[before], _points[after]) > FaceSlacks * slack)) continue;
                dropped[(Math.Min(before, after), Math.Max(before, after))] = inside;
                Array.ForEach(around, loop => loop.Remove(corner));
            }
        }

        /// <summary>
        /// The plane of a face, square to the area its corners enclose and moved out to hold every point; null when a corner lies off it or the area is not convex.
        /// </summary>
        private (Double3 Normal, double Offset)? Plane(List<int> loop)
        {
            Double3 area = default;
            for (int index = 1; index + 1 < loop.Count; index++)
                area += Double3.Cross(_points[loop[index]] - _points[loop[0]], _points[loop[index + 1]] - _points[loop[0]]);
            double length = Length(area), limit = 2 * FaceSlacks * slack;
            if (!(length > 0)) return null;
            Double3 normal = area * (1 / length);
            double offset = Support(normal);
            for (int index = 0; index < loop.Count; index++)
            {
                Double3 corner = _points[loop[index]], side = _points[loop[(index + 1) % loop.Count]] - corner;
                if (offset - Double3.Dot(normal, corner) > limit) return null;
                Double3 inward = Double3.Cross(normal, side) * (1 / Length(side));
                foreach (int other in loop)
                    if (Double3.Dot(_points[other] - corner, inward) < -limit)
                        return null;
            }

            return (normal, offset);
        }

        /// <summary>How far the points reach along a direction.</summary>
        private double Support(Double3 direction) => _points.Max(point => Double3.Dot(direction, point));

        /// <summary>Adds a triangle; false when its corners lie on one line, so it has no plane, or when another triangle already lies on the same side of an edge.</summary>
        private bool Add(int a, int b, int c)
        {
            Cell square = Cell.Cross(_cells[b] - _cells[a], _cells[c] - _cells[a]);
            Double3 cross = square.Times(cellSize * cellSize);
            double length = Length(cross);
            if (!(length > 0)) return false;
            Double3 normal = cross * (1 / length);
            ref Triangle? besideAb = ref _besideEdge[a * HullData.MaxPoints + b], besideBc = ref _besideEdge[b * HullData.MaxPoints + c];
            ref Triangle? besideCa = ref _besideEdge[c * HullData.MaxPoints + a];
            if (besideAb is not null || besideBc is not null || besideCa is not null) return false;
            var triangle = new Triangle(a, b, c, square, normal, Double3.Dot(normal, _points[a]), length / 2);
            _triangles.Add(triangle);
            besideAb = besideBc = besideCa = triangle;
            return true;
        }

        private int Farthest(Func<Double3, double> measure, out double most)
        {
            int farthest = 0;
            most = 0;
            for (int point = 0; point < _points.Length; point++)
                if (measure(_points[point]) is var distance && distance > most) (farthest, most) = (point, distance);
            return farthest;
        }

        private static double Length(Double3 vector) => Math.Sqrt(Double3.Dot(vector, vector));
    }
}
