using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Benchmarks.Workloads;

internal sealed unsafe class RenderPreparationScenario : FrameScenario
{
    private const int RenderableCount = 65_536;
    private const int ChunkSize = 32;
    private const float InterpolationAlpha = 0.35f;

    private readonly float[] _animationTime = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly Context[] _contextStorage = BenchmarkData.Allocate<Context>(1);
    private readonly float[] _currentX = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _currentY = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _currentZ = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _distanceSquared = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _instanceX = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _instanceY = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _instanceZ = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _interpolatedX = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _interpolatedY = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _interpolatedZ = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly int[] _lod = BenchmarkData.Allocate<int>(RenderableCount);
    private readonly int[] _material = BenchmarkData.Allocate<int>(RenderableCount);
    private readonly int[] _mesh = BenchmarkData.Allocate<int>(RenderableCount);
    private readonly float[] _poseOffset = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _previousX = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _previousY = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _previousZ = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _radius = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly uint[] _sortKey = BenchmarkData.Allocate<uint>(RenderableCount);
    private readonly FrameStage[] _stages;
    private readonly int[] _visible = BenchmarkData.Allocate<int>(RenderableCount);
    private readonly float[] _worldX = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _worldY = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly float[] _worldZ = BenchmarkData.Allocate<float>(RenderableCount);
    private readonly Context* _context;

    internal RenderPreparationScenario()
    {
        for (var index = 0; index < RenderableCount; index++)
        {
            var x = BenchmarkData.Signed(index, 0x3BD3_9E10u) * 900f;
            var y = BenchmarkData.Signed(index, 0xCB0E_F593u) * 180f;
            var z = BenchmarkData.Signed(index, 0xF2F7_4EA7u) * 900f;
            _currentX[index] = x;
            _currentY[index] = y;
            _currentZ[index] = z;
            _previousX[index] = x - BenchmarkData.Signed(index, 0xA1E3_8B93u) * 0.8f;
            _previousY[index] = y - BenchmarkData.Signed(index, 0x38B6_4B92u) * 0.3f;
            _previousZ[index] = z - BenchmarkData.Signed(index, 0x2126_0204u) * 0.8f;
            _animationTime[index] = BenchmarkData.Unit(index, 0x08CA_9A66u) * 12f;
            _radius[index] = 0.4f + BenchmarkData.Unit(index, 0x13F8_F3B4u) * 3.6f;
            _mesh[index] = index & 255;
            _material[index] = (index * 17) & 127;
        }

        _context = BenchmarkData.Pointer(_contextStorage);
        *_context = new Context
        {
            CurrentX = BenchmarkData.Pointer(_currentX),
            CurrentY = BenchmarkData.Pointer(_currentY),
            CurrentZ = BenchmarkData.Pointer(_currentZ),
            PreviousX = BenchmarkData.Pointer(_previousX),
            PreviousY = BenchmarkData.Pointer(_previousY),
            PreviousZ = BenchmarkData.Pointer(_previousZ),
            InterpolatedX = BenchmarkData.Pointer(_interpolatedX),
            InterpolatedY = BenchmarkData.Pointer(_interpolatedY),
            InterpolatedZ = BenchmarkData.Pointer(_interpolatedZ),
            AnimationTime = BenchmarkData.Pointer(_animationTime),
            PoseOffset = BenchmarkData.Pointer(_poseOffset),
            WorldX = BenchmarkData.Pointer(_worldX),
            WorldY = BenchmarkData.Pointer(_worldY),
            WorldZ = BenchmarkData.Pointer(_worldZ),
            Radius = BenchmarkData.Pointer(_radius),
            DistanceSquared = BenchmarkData.Pointer(_distanceSquared),
            InstanceX = BenchmarkData.Pointer(_instanceX),
            InstanceY = BenchmarkData.Pointer(_instanceY),
            InstanceZ = BenchmarkData.Pointer(_instanceZ),
            Mesh = BenchmarkData.Pointer(_mesh),
            Material = BenchmarkData.Pointer(_material),
            Visible = BenchmarkData.Pointer(_visible),
            Lod = BenchmarkData.Pointer(_lod),
            SortKey = BenchmarkData.Pointer(_sortKey),
        };

        var context = (nint)_context;
        _stages =
        [
            new("Advance animations", RenderableCount, ChunkSize, &AdvanceAnimations, context),
            new("Interpolate transforms", RenderableCount, ChunkSize, &InterpolateTransforms, context),
            new("Apply animated poses", RenderableCount, ChunkSize, &ApplyAnimatedPoses, context),
            new("Update render bounds", RenderableCount, ChunkSize, &UpdateRenderBounds, context),
            new("Cull against camera", RenderableCount, ChunkSize, &CullAgainstCamera, context),
            new("Select levels of detail", RenderableCount, ChunkSize, &SelectLevelsOfDetail, context),
            new("Build render sort keys", RenderableCount, ChunkSize, &BuildRenderSortKeys, context),
            new("Pack instance transforms", RenderableCount, ChunkSize, &PackInstanceTransforms, context),
        ];
    }

    internal override FrameScenarioKind Kind => FrameScenarioKind.RenderPreparation;

    internal override ReadOnlySpan<FrameStage> Stages => _stages;

    internal override int StateSizeInBytes =>
        (19 * RenderableCount * sizeof(float)) +
        (4 * RenderableCount * sizeof(int)) +
        (RenderableCount * sizeof(uint)) +
        sizeof(Context);

    internal override ulong Sample()
    {
        return BenchmarkData.Sample(_context->InstanceX, RenderableCount)
            ^ BitOperations.RotateLeft(BenchmarkData.Sample(_context->InstanceY, RenderableCount), 21)
            ^ ((ulong)_context->SortKey[RenderableCount / 2] << 32)
            ^ _context->SortKey[RenderableCount - 1];
    }

    internal override ulong StateHash()
    {
        const ulong offset = 14_695_981_039_346_656_037UL;
        var hash = BenchmarkData.Hash(offset, _context->AnimationTime, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->PoseOffset, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->InterpolatedX, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->InterpolatedY, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->InterpolatedZ, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->WorldX, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->WorldY, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->WorldZ, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->DistanceSquared, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->Radius, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->Visible, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->Lod, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->SortKey, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->InstanceX, RenderableCount);
        hash = BenchmarkData.Hash(hash, _context->InstanceY, RenderableCount);
        return BenchmarkData.Hash(hash, _context->InstanceZ, RenderableCount);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AdvanceAnimations(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var time = context->AnimationTime[index] + (1f / 60f) * (0.75f + (index & 7) * 0.05f);
            if (time >= MathF.Tau)
            {
                time -= MathF.Tau;
            }

            context->AnimationTime[index] = time;
            context->PoseOffset[index] = MathF.Sin(time + (index & 31) * 0.125f) * 0.18f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void InterpolateTransforms(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            context->InterpolatedX[index] =
                context->PreviousX[index] + (context->CurrentX[index] - context->PreviousX[index]) * InterpolationAlpha;
            context->InterpolatedY[index] =
                context->PreviousY[index] + (context->CurrentY[index] - context->PreviousY[index]) * InterpolationAlpha;
            context->InterpolatedZ[index] =
                context->PreviousZ[index] + (context->CurrentZ[index] - context->PreviousZ[index]) * InterpolationAlpha;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ApplyAnimatedPoses(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var pose = context->PoseOffset[index];
            context->WorldX[index] = context->InterpolatedX[index] + pose * 0.15f;
            context->WorldY[index] = context->InterpolatedY[index] + pose;
            context->WorldZ[index] = context->InterpolatedZ[index] - pose * 0.1f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UpdateRenderBounds(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var x = context->WorldX[index];
            var y = context->WorldY[index] - 24f;
            var z = context->WorldZ[index] + 110f;
            context->DistanceSquared[index] = x * x + y * y + z * z;
            context->Radius[index] = MathF.Max(0.25f, context->Radius[index] + context->PoseOffset[index] * 0.002f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void CullAgainstCamera(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var depth = context->WorldZ[index] + 110f;
            var horizontalLimit = depth * 1.15f + context->Radius[index];
            var verticalLimit = depth * 0.72f + context->Radius[index];
            context->Visible[index] = depth > 0f && depth < 1_100f &&
                                      MathF.Abs(context->WorldX[index]) <= horizontalLimit &&
                                      MathF.Abs(context->WorldY[index] - 24f) <= verticalLimit
                ? 1
                : 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void SelectLevelsOfDetail(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var distanceSquared = context->DistanceSquared[index];
            context->Lod[index] = context->Visible[index] == 0
                ? 3
                : distanceSquared < 14_400f
                    ? 0
                    : distanceSquared < 90_000f
                        ? 1
                        : 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void BuildRenderSortKeys(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var depthBucket = (uint)Math.Clamp((int)(MathF.Sqrt(context->DistanceSquared[index]) * 4f), 0, 4_095);
            context->SortKey[index] = context->Visible[index] == 0
                ? uint.MaxValue
                : ((uint)context->Material[index] << 24) |
                  ((uint)context->Mesh[index] << 16) |
                  ((uint)context->Lod[index] << 12) |
                  depthBucket;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void PackInstanceTransforms(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var visible = context->Visible[index];
            context->InstanceX[index] = context->WorldX[index] * visible;
            context->InstanceY[index] = context->WorldY[index] * visible;
            context->InstanceZ[index] = context->WorldZ[index] * visible;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Context
    {
        internal float* CurrentX;
        internal float* CurrentY;
        internal float* CurrentZ;
        internal float* PreviousX;
        internal float* PreviousY;
        internal float* PreviousZ;
        internal float* InterpolatedX;
        internal float* InterpolatedY;
        internal float* InterpolatedZ;
        internal float* AnimationTime;
        internal float* PoseOffset;
        internal float* WorldX;
        internal float* WorldY;
        internal float* WorldZ;
        internal float* Radius;
        internal float* DistanceSquared;
        internal float* InstanceX;
        internal float* InstanceY;
        internal float* InstanceZ;
        internal int* Mesh;
        internal int* Material;
        internal int* Visible;
        internal int* Lod;
        internal uint* SortKey;
    }
}
