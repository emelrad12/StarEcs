// Finds the first hull on each ray of a batch.
//
// The card's hardware looks for boxes around the pieces of the hulls, in floats, and what it finds is tested here against the piece itself. Where that test is
// not certain to agree with the processor's, the answer is to ask the processor: when the ray starts so near a surface that its direction decides whether it
// touches, when it starts in a round piece, and when it passes a piece so near its edge that the touching tolerance decides.

// A place, in whole steps of 1/1024 m from the middle of the scene and 1024ths of a step, ten bits for each axis. Differences are exact however far out both
// ends are, and a place is never off by more than a micrometre: at a flat angle, much less than a millimetre beside a ray is centimetres along it.
struct Position { int3 steps; uint parts; };
static const float Step = 1.0 / 1024;
static const uint Nothing = 0xFFFFFFFF, AskTheProcessor = 0xFFFFFFFE;
static const int Box = 2, Convex = 3;

struct RayData { Position from; float3 way; float length; uint mask; uint group; };
struct BodyData { Position at; float4 rotation; uint layers; uint group; int firstPiece; float touching; };
struct Piece { float3 centre; float radius; float3 axisX; float halfLength; float3 axisY; int kind; float3 axisZ; float3 halfExtents; int firstFace; int faceCount; };

// A face of a convex piece: its outward normal, and how far along it the face lies from the piece's centre.
struct Face { float3 normal; float offset; };

// A place on a ray, as the sum of two distances from its start: to where the ray is nearest to a body, and on from there. For a ray that starts inside a piece,
// the sum is negative: how deep.
struct Hit { uint body; float nearest; float further; uint normal; };

struct Values { uint count; };
[[vk::push_constant]] Values values;
[[vk::binding(0)]] RaytracingAccelerationStructure scene;
[[vk::binding(1)]] StructuredBuffer<RayData> rays;
[[vk::binding(2)]] StructuredBuffer<BodyData> bodies;
[[vk::binding(3)]] StructuredBuffer<Piece> pieces;
[[vk::binding(4)]] StructuredBuffer<Face> faces;
[[vk::binding(5)]] RWStructuredBuffer<Hit> hits;

int3 Parts(Position place) { return int3(place.parts & 1023, (place.parts >> 10) & 1023, place.parts >> 20); }

float3 Turn(float4 rotation, float3 v)
{
    float3 t = 2 * cross(rotation.xyz, v);
    return v + rotation.w * t + cross(rotation.xyz, t);
}

// How much later one place on a ray is than another. Places near each other have distances near each other, whose differences are exact.
float Later(float2 a, float2 b) { return (a.x - b.x) + (a.y - b.y); }

// The place on the ray that is nearest to a body, and where that is from the body. The ray may start thousands of kilometres away, where a float is only good
// to decimetres, so the sum is worked out with what each step of it rounds off.
float3 Approach(RayData ray, BodyData body, out float nearest)
{
    // The whole way as two sums that a float holds exactly: multiples of four metres, and the rest.
    float3 far = float3((ray.from.steps >> 12) - (body.at.steps >> 12)) * 4;
    float3 rest = float3(((ray.from.steps & 4095) - (body.at.steps & 4095)) * 1024 + Parts(ray.from) - Parts(body.at)) * (Step / 1024);
    nearest = clamp(-dot(far + rest, ray.way), 0, ray.length);

    // The way there, and what its product rounds off.
    precise float3 way = ray.way * nearest;
    precise float3 a = 4097 * ray.way, aHigh = a - (a - ray.way), aLow = ray.way - aHigh;
    precise float b = 4097 * nearest, bHigh = b - (b - nearest), bLow = nearest - bHigh;
    precise float3 lostInProduct = ((aHigh * bHigh - way) + aHigh * bLow + aLow * bHigh) + aLow * bLow;

    // The sum with the start, and what it rounds off.
    precise float3 sum = far + way, part = sum - far;
    precise float3 lostInSum = (far - (sum - part)) + (way - part);
    precise float3 place = sum + (lostInSum + rest + lostInProduct);
    return place;
}

// From where to where a line is within a ball around the origin. The components along a dropped axis are zero, which makes the ball a cylinder.
bool WithinBall(float3 from, float3 way, float radius, out float enter, out float leave)
{
    float square = dot(way, way);
    enter = -1e30;
    leave = 1e30;
    if (square < 1e-12) return dot(from, from) <= radius * radius;
    float middle = -dot(from, way) / square;
    float3 across = from + way * middle;
    float left = radius * radius - dot(across, across), spread = sqrt(max(left, 0) / square);
    enter = middle - spread;
    leave = middle + spread;
    return left >= 0;
}

float3 Inverse(float3 way) { return 1 / select(abs(way) < 1e-15, select(way < 0, -1e-15, 1e-15), way); }

// From where to where a line is within a piece that is larger by a margin on every side, all in the piece's own frame.
bool Within(Piece piece, float3 from, float3 way, float margin, out float enter, out float leave)
{
    if (piece.kind == Box)
    {
        float3 inverse = Inverse(way), middle = -from * inverse, spread = (piece.halfExtents + margin) * abs(inverse);
        enter = max(middle.x - spread.x, max(middle.y - spread.y, middle.z - spread.z));
        leave = min(middle.x + spread.x, min(middle.y + spread.y, middle.z + spread.z));
        return enter <= leave && all(piece.halfExtents + margin > 0);
    }

    if (piece.kind == Convex)
    {
        enter = -1e30;
        leave = 1e30;
        for (int index = 0; index < piece.faceCount; index++)
        {
            Face face = faces[piece.firstFace + index];
            float slope = dot(face.normal, way), passes = (face.offset + margin - dot(face.normal, from)) * Inverse(slope.xxx).x;
            if (slope < 0) enter = max(enter, passes);
            else leave = min(leave, passes);
        }

        return enter <= leave;
    }

    float radius = piece.radius + margin, first, last;
    float3 end = float3(0, piece.halfLength, 0);
    enter = 1e30;
    leave = -1e30;
    if (radius <= 0) return false;
    if (WithinBall(from - end, way, radius, first, last)) { enter = min(enter, first); leave = max(leave, last); }
    if (piece.halfLength == 0) return enter <= leave;

    if (WithinBall(from + end, way, radius, first, last)) { enter = min(enter, first); leave = max(leave, last); }
    if (WithinBall(float3(from.x, 0, from.z), float3(way.x, 0, way.z), radius, first, last))
    {
        float inverse = Inverse(way).y, middle = -from.y * inverse, spread = piece.halfLength * abs(inverse);
        first = max(first, middle - spread);
        last = min(last, middle + spread);
        if (first <= last) { enter = min(enter, first); leave = max(leave, last); }
    }

    return enter <= leave;
}

// How deep inside a box or a convex piece a place is, in the piece's own frame; negative outside.
float DepthOf(Piece piece, float3 place)
{
    float3 inside = piece.halfExtents - abs(place);
    float depth = min(inside.x, min(inside.y, inside.z));
    if (piece.kind == Convex)
        for (int index = 0; index < piece.faceCount; index++) depth = min(depth, faces[piece.firstFace + index].offset - dot(faces[piece.firstFace + index].normal, place));
    return depth;
}

// Out of the face of a box or a convex piece that is nearest to a place inside it, in the piece's own frame.
float3 NormalInside(Piece piece, float3 place)
{
    if (piece.kind == Convex)
    {
        Face nearest = faces[piece.firstFace];
        for (int index = 1; index < piece.faceCount; index++)
        {
            Face face = faces[piece.firstFace + index];
            if (face.offset - dot(face.normal, place) < nearest.offset - dot(nearest.normal, place)) nearest = face;
        }

        return nearest.normal;
    }

    float3 depth = piece.halfExtents - abs(place);
    if (depth.x <= depth.y && depth.x <= depth.z) return float3(place.x < 0 ? -1 : 1, 0, 0);
    if (depth.y <= depth.z) return float3(0, place.y < 0 ? -1 : 1, 0);
    return float3(0, 0, place.z < 0 ? -1 : 1);
}

// Out of the surface where a line enters a piece, in the piece's own frame.
float3 NormalAt(Piece piece, float3 from, float3 way, float enter)
{
    if (piece.kind == Convex)
    {
        float3 normal = -way;
        float last = -1e30;
        for (int index = 0; index < piece.faceCount; index++)
        {
            Face face = faces[piece.firstFace + index];
            float slope = dot(face.normal, way), passes = (face.offset - dot(face.normal, from)) * Inverse(slope.xxx).x;
            if (slope < 0 && passes > last)
            {
                last = passes;
                normal = face.normal;
            }
        }

        return normal;
    }

    if (piece.kind != Box)
    {
        float3 at = from + way * enter;
        return normalize(at - float3(0, clamp(at.y, -piece.halfLength, piece.halfLength), 0));
    }

    float3 inverse = Inverse(way), near = -from * inverse - piece.halfExtents * abs(inverse);
    if (near.x >= near.y && near.x >= near.z) return float3(way.x < 0 ? 1 : -1, 0, 0);
    if (near.y >= near.z) return float3(0, way.y < 0 ? 1 : -1, 0);
    return float3(0, 0, way.z < 0 ? 1 : -1);
}

// A unit vector in 32 bits: laid onto an octahedron, which is then unfolded into a square.
uint Pack(float3 v)
{
    v /= abs(v.x) + abs(v.y) + abs(v.z);
    float2 place = v.z >= 0 ? v.xy : (1 - abs(v.yx)) * select(v.xy >= 0, 1.0, -1.0);
    int2 whole = int2(round(clamp(place, -1, 1) * 32767));
    return (uint(whole.x) & 0xFFFF) | (uint(whole.y) << 16);
}

struct Placed { float3 from; float3 way; };

// A ray in the frame of a piece, from where it is nearest to the body.
Placed Place(BodyData body, Piece piece, float3 approach, float3 way)
{
    float4 back = float4(-body.rotation.xyz, body.rotation.w);
    float3 from = Turn(back, approach) - piece.centre;
    way = Turn(back, way);
    Placed placed;
    placed.from = float3(dot(from, piece.axisX), dot(from, piece.axisY), dot(from, piece.axisZ));
    placed.way = float3(dot(way, piece.axisX), dot(way, piece.axisY), dot(way, piece.axisZ));
    return placed;
}

Hit Find(RayData ray)
{
    Hit answer = { Nothing, 0, 0, 0 };
    if (ray.mask == 0) return answer;

    RayDesc path;
    path.Origin = float3(ray.from.steps) * Step;
    path.Direction = ray.way;
    path.TMin = 0;
    path.TMax = ray.length + 1;
    float2 best = float2(1e30, 0), unsure = float2(1e30, 0);
    float deepest = 0, unsureDepth = 0;
    uint bestPiece = 0;
    // How far the search still goes. Kept here because Vulkan does not say what CommittedRayT is before the first commit.
    float latest = path.TMax;
    RayQuery<RAY_FLAG_NONE> query;
    query.TraceRayInline(scene, RAY_FLAG_NONE, 0xFF, path);
    while (query.Proceed())
    {
        uint number = query.CandidateInstanceIndex();
        BodyData body = bodies[number];
        if ((body.layers & ray.mask) == 0 || (ray.group != 0 && ray.group == body.group)) continue;

        float nearest, enter, leave, sureEnter, sureLeave;
        float3 approach = Approach(ray, body, nearest);
        Piece piece = pieces[body.firstPiece + query.CandidatePrimitiveIndex()];
        Placed placed = Place(body, piece, approach, ray.way);
        if (!Within(piece, placed.from, placed.way, body.touching, enter, leave) || nearest + leave < 0 || Later(float2(nearest, enter), float2(ray.length, 0)) > 0) continue;
        if (nearest + enter <= 0)
        {
            // Of the pieces that hold the start, the one it is deepest in is hit. Nothing further along the ray matters any more.
            bool isRound = piece.kind != Box && piece.kind != Convex;
            float depth = isRound ? 0 : DepthOf(piece, placed.from - placed.way * nearest);
            if (depth <= body.touching) unsureDepth = max(unsureDepth, isRound ? 1e30 : body.touching);
            else if (depth > deepest)
            {
                deepest = depth;
                bestPiece = query.CandidatePrimitiveIndex();
                answer.body = number;
            }

            latest = min(latest, 0.01);
            query.CommitProceduralPrimitiveHit(latest);
            continue;
        }

        if (deepest > 0) continue;

        // Well inside the piece before the ray ends: a hit, and where it enters the piece itself is where it is.
        if (Within(piece, placed.from, placed.way, -0.5 * body.touching, sureEnter, sureLeave) && Later(float2(nearest, sureEnter), float2(ray.length, 0)) <= 0)
        {
            Within(piece, placed.from, placed.way, 0, enter, leave);
            float2 place = float2(nearest, enter);
            if (Later(place, best) >= 0) continue;
            best = place;
            bestPiece = query.CandidatePrimitiveIndex();
            answer.body = number;
            latest = clamp(nearest + enter, 0, latest);
            query.CommitProceduralPrimitiveHit(latest);
        }
        else if (Later(float2(nearest, enter), unsure) < 0) unsure = float2(nearest, enter);
    }

    if (unsureDepth > deepest || (deepest == 0 && Later(unsure, best) < 0)) answer.body = AskTheProcessor;
    if (answer.body >= AskTheProcessor) return answer;

    BodyData body = bodies[answer.body];
    Piece piece = pieces[body.firstPiece + bestPiece];
    float nearest;
    float3 approach = Approach(ray, body, nearest);
    Placed placed = Place(body, piece, approach, ray.way);
    float3 normal = deepest > 0 ? NormalInside(piece, placed.from - placed.way * nearest) : NormalAt(piece, placed.from, placed.way, best.y);
    answer.nearest = deepest > 0 ? 0 : best.x;
    answer.further = deepest > 0 ? -deepest : best.y;
    answer.normal = Pack(Turn(body.rotation, piece.axisX * normal.x + piece.axisY * normal.y + piece.axisZ * normal.z));
    return answer;
}

[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x < values.count) hits[id.x] = Find(rays[id.x]);
}
