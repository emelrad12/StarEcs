using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Benchmarks.Workloads;

internal sealed unsafe class MovementAndPhysicsScenario : FrameScenario
{
    private const int EntityCount = 65_536;
    private const int ChunkSize = 32;
    private const float DeltaTime = 1f / 60f;
    private const float WorldExtent = 512f;

    private readonly float[] _accelerationX = BenchmarkData.Allocate<float>(EntityCount);
    private readonly float[] _accelerationY = BenchmarkData.Allocate<float>(EntityCount);
    private readonly Context[] _contextStorage = BenchmarkData.Allocate<Context>(1);
    private readonly float[] _heading = BenchmarkData.Allocate<float>(EntityCount);
    private readonly float[] _inverseMass = BenchmarkData.Allocate<float>(EntityCount);
    private readonly float[] _positionX = BenchmarkData.Allocate<float>(EntityCount);
    private readonly float[] _positionY = BenchmarkData.Allocate<float>(EntityCount);
    private readonly int[] _spatialCell = BenchmarkData.Allocate<int>(EntityCount);
    private readonly FrameStage[] _stages;
    private readonly float[] _terrainHeight = BenchmarkData.Allocate<float>(EntityCount);
    private readonly float[] _velocityX = BenchmarkData.Allocate<float>(EntityCount);
    private readonly float[] _velocityY = BenchmarkData.Allocate<float>(EntityCount);
    private readonly float[] _worldX = BenchmarkData.Allocate<float>(EntityCount);
    private readonly float[] _worldY = BenchmarkData.Allocate<float>(EntityCount);
    private readonly Context* _context;

    internal MovementAndPhysicsScenario()
    {
        for (var index = 0; index < EntityCount; index++)
        {
            _positionX[index] = BenchmarkData.Signed(index, 0xA341_316Cu) * WorldExtent;
            _positionY[index] = BenchmarkData.Signed(index, 0xC801_3EA4u) * WorldExtent;
            _velocityX[index] = BenchmarkData.Signed(index, 0xAD90_777Du) * 18f;
            _velocityY[index] = BenchmarkData.Signed(index, 0x7E95_761Eu) * 18f;
            _inverseMass[index] = 0.25f + BenchmarkData.Unit(index, 0x9E37_79B9u) * 1.75f;
        }

        _context = BenchmarkData.Pointer(_contextStorage);
        *_context = new Context
        {
            PositionX = BenchmarkData.Pointer(_positionX),
            PositionY = BenchmarkData.Pointer(_positionY),
            VelocityX = BenchmarkData.Pointer(_velocityX),
            VelocityY = BenchmarkData.Pointer(_velocityY),
            AccelerationX = BenchmarkData.Pointer(_accelerationX),
            AccelerationY = BenchmarkData.Pointer(_accelerationY),
            InverseMass = BenchmarkData.Pointer(_inverseMass),
            TerrainHeight = BenchmarkData.Pointer(_terrainHeight),
            SpatialCell = BenchmarkData.Pointer(_spatialCell),
            WorldX = BenchmarkData.Pointer(_worldX),
            WorldY = BenchmarkData.Pointer(_worldY),
            Heading = BenchmarkData.Pointer(_heading),
        };

        var context = (nint)_context;
        _stages =
        [
            new("Gather input forces", EntityCount, ChunkSize, &GatherInputForces, context),
            new("Integrate velocity", EntityCount, ChunkSize, &IntegrateVelocity, context),
            new("Sample terrain", EntityCount, ChunkSize, &SampleTerrain, context),
            new("Integrate position", EntityCount, ChunkSize, &IntegratePosition, context),
            new("Resolve world bounds", EntityCount, ChunkSize, &ResolveWorldBounds, context),
            new("Update spatial cells", EntityCount, ChunkSize, &UpdateSpatialCells, context),
            new("Build render transforms", EntityCount, ChunkSize, &BuildRenderTransforms, context),
        ];
    }

    internal override FrameScenarioKind Kind => FrameScenarioKind.MovementAndPhysics;

    internal override ReadOnlySpan<FrameStage> Stages => _stages;

    internal override int StateSizeInBytes =>
        (11 * EntityCount * sizeof(float)) + (EntityCount * sizeof(int)) + sizeof(Context);

    internal override ulong Sample()
    {
        return BenchmarkData.Sample(_context->WorldX, EntityCount)
            ^ BitOperations.RotateLeft(BenchmarkData.Sample(_context->WorldY, EntityCount), 17)
            ^ BitOperations.RotateLeft(BenchmarkData.Sample(_context->Heading, EntityCount), 39);
    }

    internal override ulong StateHash()
    {
        const ulong offset = 14_695_981_039_346_656_037UL;
        var hash = BenchmarkData.Hash(offset, _context->PositionX, EntityCount);
        hash = BenchmarkData.Hash(hash, _context->PositionY, EntityCount);
        hash = BenchmarkData.Hash(hash, _context->VelocityX, EntityCount);
        hash = BenchmarkData.Hash(hash, _context->VelocityY, EntityCount);
        hash = BenchmarkData.Hash(hash, _context->TerrainHeight, EntityCount);
        hash = BenchmarkData.Hash(hash, _context->SpatialCell, EntityCount);
        hash = BenchmarkData.Hash(hash, _context->WorldX, EntityCount);
        hash = BenchmarkData.Hash(hash, _context->WorldY, EntityCount);
        return BenchmarkData.Hash(hash, _context->Heading, EntityCount);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void GatherInputForces(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var phase = (index & 255) * (MathF.Tau / 256f);
            var inverseMass = context->InverseMass[index];
            context->AccelerationX[index] =
                ((MathF.Sin(phase) * 14f) - (context->VelocityX[index] * 0.08f)) * inverseMass;
            context->AccelerationY[index] =
                ((MathF.Cos(phase) * 14f) - (context->VelocityY[index] * 0.08f)) * inverseMass;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void IntegrateVelocity(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var velocityX = context->VelocityX[index] + context->AccelerationX[index] * DeltaTime;
            var velocityY = context->VelocityY[index] + context->AccelerationY[index] * DeltaTime;
            var speedSquared = (velocityX * velocityX) + (velocityY * velocityY);
            if (speedSquared > 576f)
            {
                var scale = 24f / MathF.Sqrt(speedSquared);
                velocityX *= scale;
                velocityY *= scale;
            }

            context->VelocityX[index] = velocityX;
            context->VelocityY[index] = velocityY;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void SampleTerrain(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var terrain =
                (MathF.Sin(context->PositionX[index] * 0.015625f) * 3f) +
                (MathF.Cos(context->PositionY[index] * 0.0234375f) * 2f);
            context->TerrainHeight[index] = terrain;
            if (context->PositionY[index] < terrain)
            {
                context->VelocityY[index] += (terrain - context->PositionY[index]) * 0.35f;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void IntegratePosition(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            context->PositionX[index] += context->VelocityX[index] * DeltaTime;
            context->PositionY[index] += context->VelocityY[index] * DeltaTime;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ResolveWorldBounds(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var positionX = context->PositionX[index];
            var positionY = context->PositionY[index];

            if (MathF.Abs(positionX) > WorldExtent)
            {
                positionX = Math.Clamp(positionX, -WorldExtent, WorldExtent);
                context->VelocityX[index] *= -0.72f;
            }

            if (MathF.Abs(positionY) > WorldExtent)
            {
                positionY = Math.Clamp(positionY, -WorldExtent, WorldExtent);
                context->VelocityY[index] *= -0.72f;
            }

            context->PositionX[index] = positionX;
            context->PositionY[index] = positionY;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UpdateSpatialCells(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var cellX = (int)((context->PositionX[index] + WorldExtent) * 0.0625f);
            var cellY = (int)((context->PositionY[index] + WorldExtent) * 0.0625f);
            context->SpatialCell[index] = cellX | (cellY << 6);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void BuildRenderTransforms(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var velocityX = context->VelocityX[index];
            var velocityY = context->VelocityY[index];
            context->WorldX[index] = context->PositionX[index] + velocityX * (DeltaTime * 0.5f);
            context->WorldY[index] = context->PositionY[index] + velocityY * (DeltaTime * 0.5f);
            context->Heading[index] = MathF.Atan2(velocityY, velocityX);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Context
    {
        internal float* PositionX;
        internal float* PositionY;
        internal float* VelocityX;
        internal float* VelocityY;
        internal float* AccelerationX;
        internal float* AccelerationY;
        internal float* InverseMass;
        internal float* TerrainHeight;
        internal int* SpatialCell;
        internal float* WorldX;
        internal float* WorldY;
        internal float* Heading;
    }
}
