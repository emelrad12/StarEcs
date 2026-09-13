using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Benchmarks.Workloads;

internal sealed unsafe class CrowdedCombatScenario : FrameScenario
{
    private const int UnitCount = 32_768;
    private const int ChunkSize = 16;
    private const float DeltaTime = 1f / 60f;

    private readonly int[] _alive = BenchmarkData.Allocate<int>(UnitCount);
    private readonly float[] _aimX = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _aimY = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _armor = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _attackDamage = BenchmarkData.Allocate<float>(UnitCount);
    private readonly int[] _attackIntent = BenchmarkData.Allocate<int>(UnitCount);
    private readonly Context[] _contextStorage = BenchmarkData.Allocate<Context>(1);
    private readonly float[] _cooldown = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _facingX = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _facingY = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _health = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _incomingDamage = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _morale = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _positionX = BenchmarkData.Allocate<float>(UnitCount);
    private readonly float[] _positionY = BenchmarkData.Allocate<float>(UnitCount);
    private readonly FrameStage[] _stages;
    private readonly float[] _statusTime = BenchmarkData.Allocate<float>(UnitCount);
    private readonly int[] _target = BenchmarkData.Allocate<int>(UnitCount);
    private readonly int[] _team = BenchmarkData.Allocate<int>(UnitCount);
    private readonly Context* _context;

    internal CrowdedCombatScenario()
    {
        for (var index = 0; index < UnitCount; index++)
        {
            _positionX[index] = BenchmarkData.Signed(index, 0x243F_6A88u) * 220f;
            _positionY[index] = BenchmarkData.Signed(index, 0x85A3_08D3u) * 220f;
            _facingX[index] = BenchmarkData.Signed(index, 0x1319_8A2Eu);
            _facingY[index] = BenchmarkData.Signed(index, 0x0370_7344u);
            _cooldown[index] = BenchmarkData.Unit(index, 0xA409_3822u) * 1.5f;
            _health[index] = 60f + BenchmarkData.Unit(index, 0x299F_31D0u) * 140f;
            _armor[index] = BenchmarkData.Unit(index, 0x082E_FA98u) * 0.65f;
            _morale[index] = 0.35f + BenchmarkData.Unit(index, 0xEC4E_6C89u) * 0.65f;
            _statusTime[index] = BenchmarkData.Unit(index, 0x4528_21E6u) * 3f;
            _team[index] = index & 3;
            _target[index] = -1;
            _alive[index] = 1;
        }

        _context = BenchmarkData.Pointer(_contextStorage);
        *_context = new Context
        {
            PositionX = BenchmarkData.Pointer(_positionX),
            PositionY = BenchmarkData.Pointer(_positionY),
            FacingX = BenchmarkData.Pointer(_facingX),
            FacingY = BenchmarkData.Pointer(_facingY),
            AimX = BenchmarkData.Pointer(_aimX),
            AimY = BenchmarkData.Pointer(_aimY),
            Cooldown = BenchmarkData.Pointer(_cooldown),
            Health = BenchmarkData.Pointer(_health),
            Armor = BenchmarkData.Pointer(_armor),
            AttackDamage = BenchmarkData.Pointer(_attackDamage),
            IncomingDamage = BenchmarkData.Pointer(_incomingDamage),
            Morale = BenchmarkData.Pointer(_morale),
            StatusTime = BenchmarkData.Pointer(_statusTime),
            Team = BenchmarkData.Pointer(_team),
            Target = BenchmarkData.Pointer(_target),
            AttackIntent = BenchmarkData.Pointer(_attackIntent),
            Alive = BenchmarkData.Pointer(_alive),
        };

        var context = (nint)_context;
        _stages =
        [
            new("Tick weapon cooldowns", UnitCount, ChunkSize, &TickCooldowns, context),
            new("Acquire nearby targets", UnitCount, ChunkSize, &AcquireTargets, context),
            new("Update aim vectors", UnitCount, ChunkSize, &UpdateAim, context),
            new("Evaluate attacks", UnitCount, ChunkSize, &EvaluateAttacks, context),
            new("Gather incoming damage", UnitCount, ChunkSize, &GatherIncomingDamage, context),
            new("Resolve armor and damage", UnitCount, ChunkSize, &ResolveDamage, context),
            new("Update morale", UnitCount, ChunkSize, &UpdateMorale, context),
            new("Tick status effects", UnitCount, ChunkSize, &TickStatuses, context),
            new("Update alive state", UnitCount, ChunkSize, &UpdateAliveState, context),
        ];
    }

    internal override FrameScenarioKind Kind => FrameScenarioKind.CrowdedCombat;

    internal override ReadOnlySpan<FrameStage> Stages => _stages;

    internal override int StateSizeInBytes =>
        (13 * UnitCount * sizeof(float)) + (4 * UnitCount * sizeof(int)) + sizeof(Context);

    internal override ulong Sample()
    {
        return BenchmarkData.Sample(_context->Health, UnitCount)
            ^ BitOperations.RotateLeft(BenchmarkData.Sample(_context->AimX, UnitCount), 23)
            ^ (uint)_context->Target[UnitCount / 3];
    }

    internal override ulong StateHash()
    {
        const ulong offset = 14_695_981_039_346_656_037UL;
        var hash = BenchmarkData.Hash(offset, _context->Cooldown, UnitCount);
        hash = BenchmarkData.Hash(hash, _context->Target, UnitCount);
        hash = BenchmarkData.Hash(hash, _context->AimX, UnitCount);
        hash = BenchmarkData.Hash(hash, _context->AimY, UnitCount);
        hash = BenchmarkData.Hash(hash, _context->AttackIntent, UnitCount);
        hash = BenchmarkData.Hash(hash, _context->AttackDamage, UnitCount);
        hash = BenchmarkData.Hash(hash, _context->IncomingDamage, UnitCount);
        hash = BenchmarkData.Hash(hash, _context->Health, UnitCount);
        hash = BenchmarkData.Hash(hash, _context->Morale, UnitCount);
        hash = BenchmarkData.Hash(hash, _context->StatusTime, UnitCount);
        return BenchmarkData.Hash(hash, _context->Alive, UnitCount);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void TickCooldowns(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            context->Cooldown[index] = MathF.Max(0f, context->Cooldown[index] - DeltaTime);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AcquireTargets(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var bestTarget = -1;
            var bestDistanceSquared = float.MaxValue;
            var candidateCount = 2 + (index & 7);

            for (var candidateOffset = 1; candidateOffset <= candidateCount; candidateOffset++)
            {
                var candidate = (index + candidateOffset * 977) & (UnitCount - 1);
                if (context->Team[candidate] == context->Team[index] || context->Alive[candidate] == 0)
                {
                    continue;
                }

                var deltaX = context->PositionX[candidate] - context->PositionX[index];
                var deltaY = context->PositionY[candidate] - context->PositionY[index];
                var distanceSquared = (deltaX * deltaX) + (deltaY * deltaY);
                if (distanceSquared < bestDistanceSquared)
                {
                    bestDistanceSquared = distanceSquared;
                    bestTarget = candidate;
                }
            }

            context->Target[index] = bestTarget;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UpdateAim(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var target = context->Target[index];
            if (target < 0)
            {
                context->AimX[index] = context->FacingX[index];
                context->AimY[index] = context->FacingY[index];
                continue;
            }

            var deltaX = context->PositionX[target] - context->PositionX[index];
            var deltaY = context->PositionY[target] - context->PositionY[index];
            var inverseLength = 1f / MathF.Sqrt(MathF.Max(0.0001f, deltaX * deltaX + deltaY * deltaY));
            context->AimX[index] = deltaX * inverseLength;
            context->AimY[index] = deltaY * inverseLength;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void EvaluateAttacks(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var target = context->Target[index];
            var canAttack = target >= 0 && context->Cooldown[index] == 0f && context->Morale[index] > 0.42f;
            context->AttackIntent[index] = canAttack ? 1 : 0;
            context->AttackDamage[index] = canAttack ? 4f + ((index * 13) & 15) : 0f;

            if (canAttack)
            {
                context->Cooldown[index] = 0.25f + ((index & 7) * 0.035f);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void GatherIncomingDamage(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var incomingDamage = 0f;
            for (var candidateOffset = 1; candidateOffset <= 9; candidateOffset++)
            {
                var attacker = (index - candidateOffset * 977) & (UnitCount - 1);
                if (context->AttackIntent[attacker] != 0 && context->Target[attacker] == index)
                {
                    incomingDamage += context->AttackDamage[attacker];
                }
            }

            context->IncomingDamage[index] = incomingDamage;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ResolveDamage(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var damage = context->IncomingDamage[index] * (1f - context->Armor[index]);
            var statusMultiplier = context->StatusTime[index] > 0f ? 1.15f : 1f;
            context->Health[index] = MathF.Max(1f, context->Health[index] - damage * statusMultiplier);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UpdateMorale(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var healthFactor = Math.Clamp(context->Health[index] * 0.00625f, 0f, 1f);
            var combatPressure = context->IncomingDamage[index] * 0.003f;
            context->Morale[index] = Math.Clamp(
                context->Morale[index] + (healthFactor - 0.5f) * 0.002f - combatPressure,
                0f,
                1f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void TickStatuses(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var statusTime = MathF.Max(0f, context->StatusTime[index] - DeltaTime);
            if (statusTime == 0f && (index & 127) == 0)
            {
                statusTime = 2f;
            }

            context->StatusTime[index] = statusTime;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UpdateAliveState(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            context->Alive[index] = context->Health[index] > 1f && context->Morale[index] > 0.05f ? 1 : 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Context
    {
        internal float* PositionX;
        internal float* PositionY;
        internal float* FacingX;
        internal float* FacingY;
        internal float* AimX;
        internal float* AimY;
        internal float* Cooldown;
        internal float* Health;
        internal float* Armor;
        internal float* AttackDamage;
        internal float* IncomingDamage;
        internal float* Morale;
        internal float* StatusTime;
        internal int* Team;
        internal int* Target;
        internal int* AttackIntent;
        internal int* Alive;
    }
}
