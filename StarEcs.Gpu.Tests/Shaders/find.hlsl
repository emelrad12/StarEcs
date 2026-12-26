// Finds the first box on each ray. The boxes of the models are what is hit, so the test here is against the same corners.
struct Line { float3 from; float length; float3 way; uint mask; };
struct Corners { float3 low; float3 high; };
struct Found { int instance; int box; float along; };
struct Values { uint count; };
[[vk::push_constant]] Values values;
[[vk::binding(0)]] RaytracingAccelerationStructure scene;
[[vk::binding(1)]] StructuredBuffer<Line> lines;
[[vk::binding(2)]] StructuredBuffer<Corners> boxes;
[[vk::binding(3)]] RWStructuredBuffer<Found> results;

[numthreads(64, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= values.count) return;
    Line ray = lines[id.x];
    RayDesc desc;
    desc.Origin = ray.from;
    desc.Direction = ray.way;
    desc.TMin = 0;
    desc.TMax = ray.length;
    Found best = { -1, -1, 0 };
    // Kept here because Vulkan does not say what CommittedRayT is before the first commit.
    float latest = ray.length;
    RayQuery<RAY_FLAG_NONE> query;
    query.TraceRayInline(scene, RAY_FLAG_NONE, ray.mask, desc);
    while (query.Proceed())
    {
        Corners box = boxes[query.CandidatePrimitiveIndex()];
        float3 inverse = 1 / query.CandidateObjectRayDirection(), a = (box.low - query.CandidateObjectRayOrigin()) * inverse, b = (box.high - query.CandidateObjectRayOrigin()) * inverse;
        float3 near = min(a, b), far = max(a, b);
        float enter = max(max(near.x, near.y), max(near.z, 0)), leave = min(far.x, min(far.y, far.z));
        if (enter > leave || enter > latest) continue;
        latest = enter;
        query.CommitProceduralPrimitiveHit(enter);
        best.instance = query.CandidateInstanceID();
        best.box = query.CandidatePrimitiveIndex();
        best.along = enter;
    }

    results[id.x] = best;
}
