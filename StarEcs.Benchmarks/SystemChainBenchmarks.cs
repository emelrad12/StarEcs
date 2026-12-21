using BenchmarkDotNet.Attributes;
using StarEcs.Scheduling;

namespace StarEcs.Benchmarks;

/// <summary>
/// A frame of 100 systems that each do almost nothing, run one after another as a game's update runs them: every system schedules its query and completes it
/// before the next starts. Each query touches 64 entities per archetype, so the frame measures per-query overhead (resolving archetypes, scheduling,
/// completing) rather than the walk. The cross-archetype chain matches three archetypes; the single-archetype chain names one. Every system is declared Tiny,
/// as its work is, so the scheduler runs it on the calling thread (runtime weight hints spec C3).
/// </summary>
[Config(typeof(SteadyStateConfig))]
[MemoryDiagnoser]
public class SystemChainBenchmarks
{
    private SystemChainScenario _scenario = null!;

    [Params(BenchmarkSchedulerMode.SingleThreaded, BenchmarkSchedulerMode.Parallel)]
    public BenchmarkSchedulerMode SchedulerMode { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, SchedulerMode.Features());
        SchedulerMode.Validate(StarEcs.Scheduling.Scheduler.Engine);
        _scenario = new();
    }

    [Benchmark]
    public void CrossArchetype100Systems() => CrossArchetypeChain.Run();

    [Benchmark]
    public void SingleArchetype100Systems() => SingleArchetypeChain.Run();

    [GlobalCleanup]
    public void Cleanup()
    {
        _scenario.Dispose();
        Ecs.Dispose();
    }
}

internal sealed class SystemChainScenario : IDisposable
{
    internal const int EntitiesPerArchetype = 64;
    internal const int Systems = 100;

    private readonly WorldLifetime<ChainWorld> _world;

    internal SystemChainScenario()
    {
        _world = Ecs.CreateWorld<ChainWorld>();
        for (var index = 0; index < EntitiesPerArchetype; index++)
        {
            Ecs.Spawn<ChainWorld, ChainShip>().Commit();
            Ecs.Spawn<ChainWorld, ChainRock>().Commit();
            Ecs.Spawn<ChainWorld, ChainDebris>().Commit();
        }
    }

    /// <summary>Runs each chain once and returns the counters' total: every system adds one to each entity it visits.</summary>
    internal static long RunValidation(BenchmarkSchedulerMode mode)
    {
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, mode.Features());
        try
        {
            mode.Validate(StarEcs.Scheduling.Scheduler.Engine);
            using var scenario = new SystemChainScenario();
            CrossArchetypeChain.Run();
            SingleArchetypeChain.Run();
            return Sum<ChainShip>() + Sum<ChainRock>() + Sum<ChainDebris>();
        }
        finally { Ecs.Dispose(); }
    }

    public void Dispose() => _world.Dispose();

    private static long Sum<TArchetype>() where TArchetype : struct, IArchetype
    {
        var counters = GeneratedQuery.GetComponents<ChainWorld, TArchetype, ChainCounter>();
        long total = 0;
        for (var index = 0; index < GeneratedQuery.GetUsedLength<ChainWorld, TArchetype>(); index++)
        {
            total += counters[index].Value;
        }

        return total;
    }
}

internal readonly struct ChainWorld : IWorld;

public partial struct ChainShip : IArchetype;

public partial struct ChainRock : IArchetype;

public partial struct ChainDebris : IArchetype;

[Component, PartOf(typeof(ChainShip), typeof(ChainRock), typeof(ChainDebris))]
public struct ChainCounter
{
    public int Value;
}

/// <summary>100 systems, each a query over every archetype with a counter.</summary>
public static partial class CrossArchetypeChain
{
    internal static void Run()
    {
        System00Query<ChainWorld>().Complete();
        System01Query<ChainWorld>().Complete();
        System02Query<ChainWorld>().Complete();
        System03Query<ChainWorld>().Complete();
        System04Query<ChainWorld>().Complete();
        System05Query<ChainWorld>().Complete();
        System06Query<ChainWorld>().Complete();
        System07Query<ChainWorld>().Complete();
        System08Query<ChainWorld>().Complete();
        System09Query<ChainWorld>().Complete();
        System10Query<ChainWorld>().Complete();
        System11Query<ChainWorld>().Complete();
        System12Query<ChainWorld>().Complete();
        System13Query<ChainWorld>().Complete();
        System14Query<ChainWorld>().Complete();
        System15Query<ChainWorld>().Complete();
        System16Query<ChainWorld>().Complete();
        System17Query<ChainWorld>().Complete();
        System18Query<ChainWorld>().Complete();
        System19Query<ChainWorld>().Complete();
        System20Query<ChainWorld>().Complete();
        System21Query<ChainWorld>().Complete();
        System22Query<ChainWorld>().Complete();
        System23Query<ChainWorld>().Complete();
        System24Query<ChainWorld>().Complete();
        System25Query<ChainWorld>().Complete();
        System26Query<ChainWorld>().Complete();
        System27Query<ChainWorld>().Complete();
        System28Query<ChainWorld>().Complete();
        System29Query<ChainWorld>().Complete();
        System30Query<ChainWorld>().Complete();
        System31Query<ChainWorld>().Complete();
        System32Query<ChainWorld>().Complete();
        System33Query<ChainWorld>().Complete();
        System34Query<ChainWorld>().Complete();
        System35Query<ChainWorld>().Complete();
        System36Query<ChainWorld>().Complete();
        System37Query<ChainWorld>().Complete();
        System38Query<ChainWorld>().Complete();
        System39Query<ChainWorld>().Complete();
        System40Query<ChainWorld>().Complete();
        System41Query<ChainWorld>().Complete();
        System42Query<ChainWorld>().Complete();
        System43Query<ChainWorld>().Complete();
        System44Query<ChainWorld>().Complete();
        System45Query<ChainWorld>().Complete();
        System46Query<ChainWorld>().Complete();
        System47Query<ChainWorld>().Complete();
        System48Query<ChainWorld>().Complete();
        System49Query<ChainWorld>().Complete();
        System50Query<ChainWorld>().Complete();
        System51Query<ChainWorld>().Complete();
        System52Query<ChainWorld>().Complete();
        System53Query<ChainWorld>().Complete();
        System54Query<ChainWorld>().Complete();
        System55Query<ChainWorld>().Complete();
        System56Query<ChainWorld>().Complete();
        System57Query<ChainWorld>().Complete();
        System58Query<ChainWorld>().Complete();
        System59Query<ChainWorld>().Complete();
        System60Query<ChainWorld>().Complete();
        System61Query<ChainWorld>().Complete();
        System62Query<ChainWorld>().Complete();
        System63Query<ChainWorld>().Complete();
        System64Query<ChainWorld>().Complete();
        System65Query<ChainWorld>().Complete();
        System66Query<ChainWorld>().Complete();
        System67Query<ChainWorld>().Complete();
        System68Query<ChainWorld>().Complete();
        System69Query<ChainWorld>().Complete();
        System70Query<ChainWorld>().Complete();
        System71Query<ChainWorld>().Complete();
        System72Query<ChainWorld>().Complete();
        System73Query<ChainWorld>().Complete();
        System74Query<ChainWorld>().Complete();
        System75Query<ChainWorld>().Complete();
        System76Query<ChainWorld>().Complete();
        System77Query<ChainWorld>().Complete();
        System78Query<ChainWorld>().Complete();
        System79Query<ChainWorld>().Complete();
        System80Query<ChainWorld>().Complete();
        System81Query<ChainWorld>().Complete();
        System82Query<ChainWorld>().Complete();
        System83Query<ChainWorld>().Complete();
        System84Query<ChainWorld>().Complete();
        System85Query<ChainWorld>().Complete();
        System86Query<ChainWorld>().Complete();
        System87Query<ChainWorld>().Complete();
        System88Query<ChainWorld>().Complete();
        System89Query<ChainWorld>().Complete();
        System90Query<ChainWorld>().Complete();
        System91Query<ChainWorld>().Complete();
        System92Query<ChainWorld>().Complete();
        System93Query<ChainWorld>().Complete();
        System94Query<ChainWorld>().Complete();
        System95Query<ChainWorld>().Complete();
        System96Query<ChainWorld>().Complete();
        System97Query<ChainWorld>().Complete();
        System98Query<ChainWorld>().Complete();
        System99Query<ChainWorld>().Complete();
    }

    [Query(Weight = JobWeightHint.Tiny)] private static void System00(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System01(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System02(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System03(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System04(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System05(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System06(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System07(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System08(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System09(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System10(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System11(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System12(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System13(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System14(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System15(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System16(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System17(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System18(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System19(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System20(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System21(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System22(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System23(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System24(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System25(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System26(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System27(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System28(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System29(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System30(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System31(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System32(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System33(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System34(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System35(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System36(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System37(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System38(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System39(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System40(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System41(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System42(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System43(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System44(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System45(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System46(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System47(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System48(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System49(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System50(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System51(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System52(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System53(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System54(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System55(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System56(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System57(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System58(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System59(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System60(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System61(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System62(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System63(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System64(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System65(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System66(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System67(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System68(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System69(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System70(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System71(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System72(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System73(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System74(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System75(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System76(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System77(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System78(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System79(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System80(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System81(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System82(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System83(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System84(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System85(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System86(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System87(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System88(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System89(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System90(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System91(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System92(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System93(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System94(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System95(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System96(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System97(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System98(ref ChainCounter counter) => counter.Value++;

    [Query(Weight = JobWeightHint.Tiny)] private static void System99(ref ChainCounter counter) => counter.Value++;
}

/// <summary>100 systems, each a query over the ship archetype only.</summary>
public static partial class SingleArchetypeChain
{
    internal static void Run()
    {
        System00Query<ChainWorld>().Complete();
        System01Query<ChainWorld>().Complete();
        System02Query<ChainWorld>().Complete();
        System03Query<ChainWorld>().Complete();
        System04Query<ChainWorld>().Complete();
        System05Query<ChainWorld>().Complete();
        System06Query<ChainWorld>().Complete();
        System07Query<ChainWorld>().Complete();
        System08Query<ChainWorld>().Complete();
        System09Query<ChainWorld>().Complete();
        System10Query<ChainWorld>().Complete();
        System11Query<ChainWorld>().Complete();
        System12Query<ChainWorld>().Complete();
        System13Query<ChainWorld>().Complete();
        System14Query<ChainWorld>().Complete();
        System15Query<ChainWorld>().Complete();
        System16Query<ChainWorld>().Complete();
        System17Query<ChainWorld>().Complete();
        System18Query<ChainWorld>().Complete();
        System19Query<ChainWorld>().Complete();
        System20Query<ChainWorld>().Complete();
        System21Query<ChainWorld>().Complete();
        System22Query<ChainWorld>().Complete();
        System23Query<ChainWorld>().Complete();
        System24Query<ChainWorld>().Complete();
        System25Query<ChainWorld>().Complete();
        System26Query<ChainWorld>().Complete();
        System27Query<ChainWorld>().Complete();
        System28Query<ChainWorld>().Complete();
        System29Query<ChainWorld>().Complete();
        System30Query<ChainWorld>().Complete();
        System31Query<ChainWorld>().Complete();
        System32Query<ChainWorld>().Complete();
        System33Query<ChainWorld>().Complete();
        System34Query<ChainWorld>().Complete();
        System35Query<ChainWorld>().Complete();
        System36Query<ChainWorld>().Complete();
        System37Query<ChainWorld>().Complete();
        System38Query<ChainWorld>().Complete();
        System39Query<ChainWorld>().Complete();
        System40Query<ChainWorld>().Complete();
        System41Query<ChainWorld>().Complete();
        System42Query<ChainWorld>().Complete();
        System43Query<ChainWorld>().Complete();
        System44Query<ChainWorld>().Complete();
        System45Query<ChainWorld>().Complete();
        System46Query<ChainWorld>().Complete();
        System47Query<ChainWorld>().Complete();
        System48Query<ChainWorld>().Complete();
        System49Query<ChainWorld>().Complete();
        System50Query<ChainWorld>().Complete();
        System51Query<ChainWorld>().Complete();
        System52Query<ChainWorld>().Complete();
        System53Query<ChainWorld>().Complete();
        System54Query<ChainWorld>().Complete();
        System55Query<ChainWorld>().Complete();
        System56Query<ChainWorld>().Complete();
        System57Query<ChainWorld>().Complete();
        System58Query<ChainWorld>().Complete();
        System59Query<ChainWorld>().Complete();
        System60Query<ChainWorld>().Complete();
        System61Query<ChainWorld>().Complete();
        System62Query<ChainWorld>().Complete();
        System63Query<ChainWorld>().Complete();
        System64Query<ChainWorld>().Complete();
        System65Query<ChainWorld>().Complete();
        System66Query<ChainWorld>().Complete();
        System67Query<ChainWorld>().Complete();
        System68Query<ChainWorld>().Complete();
        System69Query<ChainWorld>().Complete();
        System70Query<ChainWorld>().Complete();
        System71Query<ChainWorld>().Complete();
        System72Query<ChainWorld>().Complete();
        System73Query<ChainWorld>().Complete();
        System74Query<ChainWorld>().Complete();
        System75Query<ChainWorld>().Complete();
        System76Query<ChainWorld>().Complete();
        System77Query<ChainWorld>().Complete();
        System78Query<ChainWorld>().Complete();
        System79Query<ChainWorld>().Complete();
        System80Query<ChainWorld>().Complete();
        System81Query<ChainWorld>().Complete();
        System82Query<ChainWorld>().Complete();
        System83Query<ChainWorld>().Complete();
        System84Query<ChainWorld>().Complete();
        System85Query<ChainWorld>().Complete();
        System86Query<ChainWorld>().Complete();
        System87Query<ChainWorld>().Complete();
        System88Query<ChainWorld>().Complete();
        System89Query<ChainWorld>().Complete();
        System90Query<ChainWorld>().Complete();
        System91Query<ChainWorld>().Complete();
        System92Query<ChainWorld>().Complete();
        System93Query<ChainWorld>().Complete();
        System94Query<ChainWorld>().Complete();
        System95Query<ChainWorld>().Complete();
        System96Query<ChainWorld>().Complete();
        System97Query<ChainWorld>().Complete();
        System98Query<ChainWorld>().Complete();
        System99Query<ChainWorld>().Complete();
    }

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System00(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System01(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System02(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System03(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System04(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System05(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System06(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System07(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System08(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System09(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System10(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System11(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System12(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System13(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System14(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System15(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System16(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System17(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System18(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System19(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System20(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System21(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System22(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System23(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System24(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System25(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System26(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System27(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System28(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System29(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System30(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System31(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System32(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System33(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System34(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System35(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System36(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System37(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System38(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System39(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System40(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System41(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System42(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System43(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System44(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System45(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System46(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System47(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System48(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System49(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System50(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System51(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System52(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System53(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System54(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System55(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System56(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System57(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System58(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System59(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System60(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System61(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System62(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System63(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System64(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System65(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System66(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System67(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System68(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System69(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System70(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System71(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System72(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System73(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System74(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System75(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System76(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System77(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System78(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System79(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System80(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System81(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System82(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System83(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System84(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System85(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System86(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System87(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System88(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System89(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System90(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System91(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System92(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System93(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System94(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System95(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System96(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System97(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System98(ref ChainCounter counter) => counter.Value++;

    [Query(typeof(ChainShip), Weight = JobWeightHint.Tiny)] private static void System99(ref ChainCounter counter) => counter.Value++;
}
