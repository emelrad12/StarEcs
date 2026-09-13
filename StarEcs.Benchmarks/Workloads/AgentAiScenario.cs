using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Benchmarks.Workloads;

internal sealed unsafe class AgentAiScenario : FrameScenario
{
    private const int AgentCount = 16_384;
    private const int ChunkSize = 8;
    private const float DeltaTime = 1f / 60f;

    private readonly Context[] _contextStorage = BenchmarkData.Allocate<Context>(1);
    private readonly float[] _desiredX = BenchmarkData.Allocate<float>(AgentCount);
    private readonly float[] _desiredY = BenchmarkData.Allocate<float>(AgentCount);
    private readonly float[] _fear = BenchmarkData.Allocate<float>(AgentCount);
    private readonly float[] _hunger = BenchmarkData.Allocate<float>(AgentCount);
    private readonly float[] _memory = BenchmarkData.Allocate<float>(AgentCount);
    private readonly int[] _nearestAgent = BenchmarkData.Allocate<int>(AgentCount);
    private readonly float[] _nearestDistance = BenchmarkData.Allocate<float>(AgentCount);
    private readonly int[] _pathNode = BenchmarkData.Allocate<int>(AgentCount);
    private readonly float[] _pathProgress = BenchmarkData.Allocate<float>(AgentCount);
    private readonly float[] _positionX = BenchmarkData.Allocate<float>(AgentCount);
    private readonly float[] _positionY = BenchmarkData.Allocate<float>(AgentCount);
    private readonly FrameStage[] _stages;
    private readonly int[] _state = BenchmarkData.Allocate<int>(AgentCount);
    private readonly float[] _utility = BenchmarkData.Allocate<float>(AgentCount);
    private readonly float[] _velocityX = BenchmarkData.Allocate<float>(AgentCount);
    private readonly float[] _velocityY = BenchmarkData.Allocate<float>(AgentCount);
    private readonly Context* _context;

    internal AgentAiScenario()
    {
        for (var index = 0; index < AgentCount; index++)
        {
            _positionX[index] = BenchmarkData.Signed(index, 0xBE54_66CFu) * 1_024f;
            _positionY[index] = BenchmarkData.Signed(index, 0x34E9_0C6Cu) * 1_024f;
            _velocityX[index] = BenchmarkData.Signed(index, 0xC0AC_29B7u) * 4f;
            _velocityY[index] = BenchmarkData.Signed(index, 0xC97C_50DDu) * 4f;
            _hunger[index] = BenchmarkData.Unit(index, 0x3F84_D5B5u);
            _fear[index] = BenchmarkData.Unit(index, 0xB547_0917u);
            _memory[index] = BenchmarkData.Unit(index, 0x9216_D5D9u);
            _pathNode[index] = index & 31;
            _pathProgress[index] = BenchmarkData.Unit(index, 0x8979_FB1Bu);
            _nearestAgent[index] = -1;
        }

        _context = BenchmarkData.Pointer(_contextStorage);
        *_context = new Context
        {
            PositionX = BenchmarkData.Pointer(_positionX),
            PositionY = BenchmarkData.Pointer(_positionY),
            VelocityX = BenchmarkData.Pointer(_velocityX),
            VelocityY = BenchmarkData.Pointer(_velocityY),
            Hunger = BenchmarkData.Pointer(_hunger),
            Fear = BenchmarkData.Pointer(_fear),
            NearestAgent = BenchmarkData.Pointer(_nearestAgent),
            NearestDistance = BenchmarkData.Pointer(_nearestDistance),
            Utility = BenchmarkData.Pointer(_utility),
            State = BenchmarkData.Pointer(_state),
            DesiredX = BenchmarkData.Pointer(_desiredX),
            DesiredY = BenchmarkData.Pointer(_desiredY),
            PathNode = BenchmarkData.Pointer(_pathNode),
            PathProgress = BenchmarkData.Pointer(_pathProgress),
            Memory = BenchmarkData.Pointer(_memory),
        };

        var context = (nint)_context;
        _stages =
        [
            new("Sense nearby agents", AgentCount, ChunkSize, &SenseNearbyAgents, context),
            new("Update needs", AgentCount, ChunkSize, &UpdateNeeds, context),
            new("Score actions", AgentCount, ChunkSize, &ScoreActions, context),
            new("Select behavior", AgentCount, ChunkSize, &SelectBehavior, context),
            new("Compute steering", AgentCount, ChunkSize, &ComputeSteering, context),
            new("Follow navigation paths", AgentCount, ChunkSize, &FollowNavigationPaths, context),
            new("Integrate agents", AgentCount, ChunkSize, &IntegrateAgents, context),
            new("Update blackboard memory", AgentCount, ChunkSize, &UpdateBlackboardMemory, context),
        ];
    }

    internal override FrameScenarioKind Kind => FrameScenarioKind.AgentAi;

    internal override ReadOnlySpan<FrameStage> Stages => _stages;

    internal override int StateSizeInBytes =>
        (12 * AgentCount * sizeof(float)) + (3 * AgentCount * sizeof(int)) + sizeof(Context);

    internal override ulong Sample()
    {
        return BenchmarkData.Sample(_context->PositionX, AgentCount)
            ^ BitOperations.RotateLeft(BenchmarkData.Sample(_context->Memory, AgentCount), 29)
            ^ (uint)_context->State[AgentCount / 2];
    }

    internal override ulong StateHash()
    {
        const ulong offset = 14_695_981_039_346_656_037UL;
        var hash = BenchmarkData.Hash(offset, _context->NearestAgent, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->NearestDistance, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->Hunger, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->Fear, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->Utility, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->State, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->DesiredX, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->DesiredY, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->PathNode, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->PathProgress, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->PositionX, AgentCount);
        hash = BenchmarkData.Hash(hash, _context->PositionY, AgentCount);
        return BenchmarkData.Hash(hash, _context->Memory, AgentCount);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void SenseNearbyAgents(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var nearest = -1;
            var nearestDistanceSquared = float.MaxValue;
            var samples = 4 + (index & 15);

            for (var sample = 1; sample <= samples; sample++)
            {
                var candidate = (index + sample * 2_053) & (AgentCount - 1);
                var deltaX = context->PositionX[candidate] - context->PositionX[index];
                var deltaY = context->PositionY[candidate] - context->PositionY[index];
                var distanceSquared = deltaX * deltaX + deltaY * deltaY;
                if (distanceSquared < nearestDistanceSquared)
                {
                    nearest = candidate;
                    nearestDistanceSquared = distanceSquared;
                }
            }

            context->NearestAgent[index] = nearest;
            context->NearestDistance[index] = MathF.Sqrt(nearestDistanceSquared);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UpdateNeeds(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var crowding = MathF.Max(0f, 96f - context->NearestDistance[index]) * (1f / 96f);
            context->Hunger[index] = Math.Clamp(
                context->Hunger[index] + DeltaTime * (0.012f + ((index & 3) * 0.001f)),
                0f,
                1f);
            context->Fear[index] = Math.Clamp(
                context->Fear[index] * 0.995f + crowding * 0.006f,
                0f,
                1f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ScoreActions(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var seekFood = context->Hunger[index] * context->Hunger[index] * 1.2f;
            var flee = context->Fear[index] * 1.4f;
            var investigate = (1f - context->Memory[index]) * 0.55f;
            context->Utility[index] = MathF.Max(seekFood, MathF.Max(flee, investigate));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void SelectBehavior(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            context->State[index] = context->Fear[index] * 1.4f == context->Utility[index]
                ? 2
                : context->Hunger[index] * context->Hunger[index] * 1.2f == context->Utility[index]
                    ? 1
                    : 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ComputeSteering(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var nearest = context->NearestAgent[index];
            var deltaX = context->PositionX[nearest] - context->PositionX[index];
            var deltaY = context->PositionY[nearest] - context->PositionY[index];
            var inverseLength = 1f / MathF.Sqrt(MathF.Max(0.001f, deltaX * deltaX + deltaY * deltaY));
            var direction = context->State[index] == 2 ? -1f : 1f;
            context->DesiredX[index] = deltaX * inverseLength * direction;
            context->DesiredY[index] = deltaY * inverseLength * direction;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void FollowNavigationPaths(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var progress = context->PathProgress[index] + DeltaTime * (0.2f + context->Utility[index]);
            if (progress >= 1f)
            {
                progress -= 1f;
                context->PathNode[index] = (context->PathNode[index] + 1) & 31;
            }

            var nodePhase = context->PathNode[index] * (MathF.Tau / 32f);
            context->DesiredX[index] += MathF.Cos(nodePhase) * 0.35f;
            context->DesiredY[index] += MathF.Sin(nodePhase) * 0.35f;
            context->PathProgress[index] = progress;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void IntegrateAgents(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var velocityX = context->VelocityX[index] * 0.92f + context->DesiredX[index] * 0.8f;
            var velocityY = context->VelocityY[index] * 0.92f + context->DesiredY[index] * 0.8f;
            var speedSquared = velocityX * velocityX + velocityY * velocityY;
            if (speedSquared > 64f)
            {
                var scale = 8f / MathF.Sqrt(speedSquared);
                velocityX *= scale;
                velocityY *= scale;
            }

            var positionX = context->PositionX[index] + velocityX * DeltaTime;
            var positionY = context->PositionY[index] + velocityY * DeltaTime;
            context->VelocityX[index] = velocityX;
            context->VelocityY[index] = velocityY;
            context->PositionX[index] = positionX > 1_024f ? -1_024f : positionX < -1_024f ? 1_024f : positionX;
            context->PositionY[index] = positionY > 1_024f ? -1_024f : positionY < -1_024f ? 1_024f : positionY;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UpdateBlackboardMemory(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var observation = 1f / (1f + context->NearestDistance[index] * 0.01f);
            context->Memory[index] = context->Memory[index] * 0.97f + observation * 0.03f;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Context
    {
        internal float* PositionX;
        internal float* PositionY;
        internal float* VelocityX;
        internal float* VelocityY;
        internal float* Hunger;
        internal float* Fear;
        internal int* NearestAgent;
        internal float* NearestDistance;
        internal float* Utility;
        internal int* State;
        internal float* DesiredX;
        internal float* DesiredY;
        internal int* PathNode;
        internal float* PathProgress;
        internal float* Memory;
    }
}
