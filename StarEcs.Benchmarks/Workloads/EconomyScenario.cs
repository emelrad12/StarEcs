using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace StarEcs.Benchmarks.Workloads;

internal sealed unsafe class EconomyScenario : FrameScenario
{
    private const int SettlementCount = 24_576;
    private const int ChunkSize = 12;
    private const float DeltaTime = 1f / 60f;

    private readonly int[] _buildingLevel = BenchmarkData.Allocate<int>(SettlementCount);
    private readonly float[] _constructionProgress = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly Context[] _contextStorage = BenchmarkData.Allocate<Context>(1);
    private readonly float[] _demand = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly float[] _fertility = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly float[] _food = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly float[] _goods = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly float[] _labor = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly float[] _population = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly float[] _price = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly float[] _rawMaterials = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly int[] _recipe = BenchmarkData.Allocate<int>(SettlementCount);
    private readonly float[] _satisfaction = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly FrameStage[] _stages;
    private readonly float[] _taxRevenue = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly float[] _tradeBalance = BenchmarkData.Allocate<float>(SettlementCount);
    private readonly int[] _tradePartner = BenchmarkData.Allocate<int>(SettlementCount);
    private readonly Context* _context;

    internal EconomyScenario()
    {
        for (var index = 0; index < SettlementCount; index++)
        {
            _fertility[index] = 0.25f + BenchmarkData.Unit(index, 0xD131_0BA6u) * 1.75f;
            _labor[index] = 20f + BenchmarkData.Unit(index, 0x98DF_B5ACu) * 480f;
            _rawMaterials[index] = 40f + BenchmarkData.Unit(index, 0x2FFD_72DBu) * 280f;
            _food[index] = 25f + BenchmarkData.Unit(index, 0xD01A_DFB7u) * 180f;
            _goods[index] = 15f + BenchmarkData.Unit(index, 0xB8E1_AFEDu) * 130f;
            _demand[index] = 10f + BenchmarkData.Unit(index, 0x6A26_7E96u) * 90f;
            _price[index] = 0.5f + BenchmarkData.Unit(index, 0xBA7C_9045u) * 4.5f;
            _population[index] = 80f + BenchmarkData.Unit(index, 0xF12C_7F99u) * 1_920f;
            _satisfaction[index] = 0.35f + BenchmarkData.Unit(index, 0x24A1_9947u) * 0.6f;
            _constructionProgress[index] = BenchmarkData.Unit(index, 0xB391_6CF7u);
            _recipe[index] = index & 3;
            _buildingLevel[index] = 1 + (index & 7);
            _tradePartner[index] = (index * 12_289 + 4_099) % SettlementCount;
        }

        _context = BenchmarkData.Pointer(_contextStorage);
        *_context = new Context
        {
            Fertility = BenchmarkData.Pointer(_fertility),
            Labor = BenchmarkData.Pointer(_labor),
            RawMaterials = BenchmarkData.Pointer(_rawMaterials),
            Food = BenchmarkData.Pointer(_food),
            Goods = BenchmarkData.Pointer(_goods),
            Demand = BenchmarkData.Pointer(_demand),
            Price = BenchmarkData.Pointer(_price),
            Population = BenchmarkData.Pointer(_population),
            Satisfaction = BenchmarkData.Pointer(_satisfaction),
            TradeBalance = BenchmarkData.Pointer(_tradeBalance),
            ConstructionProgress = BenchmarkData.Pointer(_constructionProgress),
            TaxRevenue = BenchmarkData.Pointer(_taxRevenue),
            Recipe = BenchmarkData.Pointer(_recipe),
            BuildingLevel = BenchmarkData.Pointer(_buildingLevel),
            TradePartner = BenchmarkData.Pointer(_tradePartner),
        };

        var context = (nint)_context;
        _stages =
        [
            new("Harvest resources", SettlementCount, ChunkSize, &HarvestResources, context),
            new("Manufacture goods", SettlementCount, ChunkSize, &ManufactureGoods, context),
            new("Consume household needs", SettlementCount, ChunkSize, &ConsumeHouseholdNeeds, context),
            new("Update market prices", SettlementCount, ChunkSize, &UpdateMarketPrices, context),
            new("Evaluate trade routes", SettlementCount, ChunkSize, &EvaluateTradeRoutes, context),
            new("Advance construction", SettlementCount, ChunkSize, &AdvanceConstruction, context),
            new("Update population", SettlementCount, ChunkSize, &UpdatePopulation, context),
            new("Collect taxes", SettlementCount, ChunkSize, &CollectTaxes, context),
        ];
    }

    internal override FrameScenarioKind Kind => FrameScenarioKind.Economy;

    internal override ReadOnlySpan<FrameStage> Stages => _stages;

    internal override int StateSizeInBytes =>
        (12 * SettlementCount * sizeof(float)) + (3 * SettlementCount * sizeof(int)) + sizeof(Context);

    internal override ulong Sample()
    {
        return BenchmarkData.Sample(_context->Price, SettlementCount)
            ^ BitOperations.RotateLeft(BenchmarkData.Sample(_context->Population, SettlementCount), 19)
            ^ BitOperations.RotateLeft(BenchmarkData.Sample(_context->TaxRevenue, SettlementCount), 43);
    }

    internal override ulong StateHash()
    {
        const ulong offset = 14_695_981_039_346_656_037UL;
        var hash = BenchmarkData.Hash(offset, _context->Labor, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->RawMaterials, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->Food, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->Goods, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->Demand, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->Price, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->TradeBalance, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->ConstructionProgress, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->BuildingLevel, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->Population, SettlementCount);
        hash = BenchmarkData.Hash(hash, _context->Satisfaction, SettlementCount);
        return BenchmarkData.Hash(hash, _context->TaxRevenue, SettlementCount);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void HarvestResources(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var workers = context->Labor[index];
            var fertility = context->Fertility[index];
            context->RawMaterials[index] += workers * fertility * 0.00045f;
            context->Food[index] += workers * (0.0003f + fertility * 0.00022f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ManufactureGoods(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var recipeEfficiency = 0.72f + context->Recipe[index] * 0.11f;
            var capacity = context->Labor[index] * (0.0006f + context->BuildingLevel[index] * 0.00008f);
            var consumed = MathF.Min(context->RawMaterials[index], capacity);
            context->RawMaterials[index] -= consumed;
            context->Goods[index] += consumed * recipeEfficiency;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ConsumeHouseholdNeeds(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var neededFood = context->Population[index] * 0.00032f;
            var consumedFood = MathF.Min(context->Food[index], neededFood);
            context->Food[index] -= consumedFood;

            var coverage = consumedFood / MathF.Max(0.001f, neededFood);
            var satisfaction = context->Satisfaction[index] * 0.985f + coverage * 0.015f;
            context->Satisfaction[index] = Math.Clamp(satisfaction, 0f, 1f);
            context->Demand[index] = context->Population[index] * (0.018f + (1f - satisfaction) * 0.012f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UpdateMarketPrices(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var scarcity = (context->Demand[index] + 4f) / (context->Goods[index] + 4f);
            var targetPrice = Math.Clamp(0.4f + scarcity * 3.2f, 0.25f, 12f);
            context->Price[index] += (targetPrice - context->Price[index]) * 0.08f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void EvaluateTradeRoutes(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var partner = context->TradePartner[index];
            var priceSpread = context->Price[partner] - context->Price[index];
            var available = MathF.Min(context->Goods[index], context->Demand[partner]);
            context->TradeBalance[index] = Math.Clamp(priceSpread * available * 0.0125f, -2f, 2f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AdvanceConstruction(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var trade = context->TradeBalance[index];
            context->Goods[index] = MathF.Max(0f, context->Goods[index] - MathF.Max(0f, trade));

            var investment = MathF.Min(context->Goods[index] * 0.0015f, 0.02f + MathF.Abs(trade) * 0.004f);
            var progress = context->ConstructionProgress[index] + investment;
            if (progress >= 1f)
            {
                progress -= 1f;
                context->BuildingLevel[index]++;
            }

            context->ConstructionProgress[index] = progress;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UpdatePopulation(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var population = context->Population[index];
            var growthRate = (context->Satisfaction[index] - 0.48f) * 0.0025f;
            population = Math.Clamp(population + population * growthRate * DeltaTime, 10f, 10_000f);
            context->Population[index] = population;
            context->Labor[index] = population * (0.22f + context->Satisfaction[index] * 0.18f);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void CollectTaxes(int start, int end, nint rawContext)
    {
        var context = (Context*)rawContext;
        for (var index = start; index < end; index++)
        {
            var commerce = context->Goods[index] * context->Price[index];
            var tariff = MathF.Abs(context->TradeBalance[index]) * context->Price[index] * 0.04f;
            context->TaxRevenue[index] = commerce * 0.006f + tariff + context->Population[index] * 0.0008f;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Context
    {
        internal float* Fertility;
        internal float* Labor;
        internal float* RawMaterials;
        internal float* Food;
        internal float* Goods;
        internal float* Demand;
        internal float* Price;
        internal float* Population;
        internal float* Satisfaction;
        internal float* TradeBalance;
        internal float* ConstructionProgress;
        internal float* TaxRevenue;
        internal int* Recipe;
        internal int* BuildingLevel;
        internal int* TradePartner;
    }
}
