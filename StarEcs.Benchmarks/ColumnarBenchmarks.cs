using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace StarEcs.Benchmarks;

/// <summary>
/// Columnar components against the other ways to store the same body (columnar components spec, performance acceptance, D16): one columnar component, one
/// component per field, one struct-layout component, and raw placed arrays with no ECS. Each integrate adds velocity times a step to position for 100,000
/// entities, single-threaded, touching 7.2 MB of logical data (read X/Y/Z, read VX/VY/VZ, write X/Y/Z) over a 4.8 MB working set. Setup checks every
/// integrate gives the same positions. Report-only: nothing here is a pass or fail threshold.
/// </summary>
[Config(typeof(ColumnarBenchConfig))]
public class ColumnarBenchmarks
{
    internal const int Count = 100_000;
    internal const long IntegrateBytes = Count * 9L * sizeof(double); // 7.2 MB: read X,Y,Z + read VX,VY,Z + write X,Y,Z
    // Dual-channel DDR5-5600 theoretical peak on the AMD Ryzen 9 9955HX3D target laptop: 5600 MT/s * 8 B * 2 channels.
    // Note: 4.8 MB fits inside L3 cache (32 MiB CCD1 / 96 MiB CCD0), so L3-resident sweeps can approach or exceed DRAM peak.
    internal const double TheoreticalDramBytesPerSecond = 89.6e9;

    private const int Accesses = 1024;
    private const double Step = 0.5;

    private WorldLifetime<ColumnarBenchWorld> _world = null!;
    private Entity<ColumnarBenchWorld, ColumnarBodyEntity>[] _columnar = [];
    private Entity<ColumnarBenchWorld, StructBodyEntity>[] _structs = [];
    private double[] _rawVX = [], _rawVY = [], _rawVZ = [], _rawX = [], _rawY = [], _rawZ = [];
    private int _startVX, _startVY, _startVZ, _startX, _startY, _startZ;
    private nint _baseVX, _baseVY, _baseVZ, _baseX, _baseY, _baseZ;

    [GlobalSetup]
    public void Setup()
    {
        Ecs.Initialize(new EcsSettings { Assemblies = [typeof(BenchmarkHelper).Assembly] }, BenchmarkSchedulerMode.SingleThreaded.Features());
        _world = Ecs.CreateWorld<ColumnarBenchWorld>();
        _columnar = new Entity<ColumnarBenchWorld, ColumnarBodyEntity>[Count];
        _structs = new Entity<ColumnarBenchWorld, StructBodyEntity>[Count];
        _rawVX = AllocatePlaced(0, 6, out _startVX, out _baseVX);
        _rawVY = AllocatePlaced(1, 6, out _startVY, out _baseVY);
        _rawVZ = AllocatePlaced(2, 6, out _startVZ, out _baseVZ);
        _rawX = AllocatePlaced(3, 6, out _startX, out _baseX);
        _rawY = AllocatePlaced(4, 6, out _startY, out _baseY);
        _rawZ = AllocatePlaced(5, 6, out _startZ, out _baseZ);
        for (var index = 0; index < Count; index++)
        {
            var body = Body(index);
            _columnar[index] = Ecs.Spawn<ColumnarBenchWorld, ColumnarBodyEntity>().Commit();
            _columnar[index].Set(new ColumnarBenchBody { X = body.X, Y = body.Y, Z = body.Z, VX = body.VX, VY = body.VY, VZ = body.VZ });
            var fields = Ecs.Spawn<ColumnarBenchWorld, FieldBodyEntity>().Commit();
            fields.Get<PositionX>().Value = body.X;
            fields.Get<PositionY>().Value = body.Y;
            fields.Get<PositionZ>().Value = body.Z;
            fields.Get<VelocityX>().Value = body.VX;
            fields.Get<VelocityY>().Value = body.VY;
            fields.Get<VelocityZ>().Value = body.VZ;
            _structs[index] = Ecs.Spawn<ColumnarBenchWorld, StructBodyEntity>().Commit();
            _structs[index].Set(body);
            _rawX[_startX + index] = body.X;
            _rawY[_startY + index] = body.Y;
            _rawZ[_startZ + index] = body.Z;
            _rawVX[_startVX + index] = body.VX;
            _rawVY[_startVY + index] = body.VY;
            _rawVZ[_startVZ + index] = body.VZ;
        }

        Check();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _world.Dispose();
        Ecs.Dispose();
    }

    /// <summary>Raw no-ECS upper bound: interleaved AVX2 loop over pinned placed arrays (no scheduler, walk, mask, or bounds checks).</summary>
    [Benchmark]
    public unsafe void RawVectorArrays()
    {
        var scale = Vector256.Create(Step);
        ref var x = ref Unsafe.AsRef<double>((void*)_baseX);
        ref var y = ref Unsafe.AsRef<double>((void*)_baseY);
        ref var z = ref Unsafe.AsRef<double>((void*)_baseZ);
        ref readonly var vx = ref Unsafe.AsRef<double>((void*)_baseVX);
        ref readonly var vy = ref Unsafe.AsRef<double>((void*)_baseVY);
        ref readonly var vz = ref Unsafe.AsRef<double>((void*)_baseVZ);
        for (var index = 0; index < Count; index += 4)
        {
            var offset = (nuint)index;
            (Vector256.LoadUnsafe(ref x, offset) + Vector256.LoadUnsafe(in vx, offset) * scale).StoreUnsafe(ref x, offset);
            (Vector256.LoadUnsafe(ref y, offset) + Vector256.LoadUnsafe(in vy, offset) * scale).StoreUnsafe(ref y, offset);
            (Vector256.LoadUnsafe(ref z, offset) + Vector256.LoadUnsafe(in vz, offset) * scale).StoreUnsafe(ref z, offset);
        }
    }

    /// <summary>Raw no-ECS upper bound for field-at-a-time loops: three separate AVX2 loops over pinned placed arrays.</summary>
    [Benchmark]
    public unsafe void RawVectorArraysFieldAtATime()
    {
        var scale = Vector256.Create(Step);
        IntegrateRaw(ref Unsafe.AsRef<double>((void*)_baseX), in Unsafe.AsRef<double>((void*)_baseVX), scale);
        IntegrateRaw(ref Unsafe.AsRef<double>((void*)_baseY), in Unsafe.AsRef<double>((void*)_baseVY), scale);
        IntegrateRaw(ref Unsafe.AsRef<double>((void*)_baseZ), in Unsafe.AsRef<double>((void*)_baseVZ), scale);
    }

    /// <summary>Raw no-ECS scalar upper bound: single scalar loop over pinned placed arrays.</summary>
    [Benchmark]
    public unsafe void RawScalarArrays()
    {
        var x = (double*)_baseX;
        var y = (double*)_baseY;
        var z = (double*)_baseZ;
        var vx = (double*)_baseVX;
        var vy = (double*)_baseVY;
        var vz = (double*)_baseVZ;
        for (var index = 0; index < Count; index++)
        {
            x[index] += vx[index] * Step;
            y[index] += vy[index] * Step;
            z[index] += vz[index] * Step;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void IntegrateRaw(ref double positions, ref readonly double velocities, Vector256<double> scale)
    {
        for (var index = 0; index < Count; index += 4)
        {
            var offset = (nuint)index;
            (Vector256.LoadUnsafe(ref positions, offset) + Vector256.LoadUnsafe(in velocities, offset) * scale).StoreUnsafe(ref positions, offset);
        }
    }

    private static double[] AllocatePlaced(int column, int columnCount, out int start, out nint pinnedBase)
    {
        var array = GC.AllocateArray<double>(Count + ColumnPlacement.GetSlack(sizeof(double)), pinned: true);
        var dataAddress = Marshal.UnsafeAddrOfPinnedArrayElement(array, 0);
        start = ColumnPlacement.GetStart(dataAddress, sizeof(double), ColumnPlacement.GetTarget(column, columnCount));
        pinnedBase = dataAddress + (nint)start * sizeof(double);
        return array;
    }

    /// <summary>Vectorized over <c>Body.Columns</c>: four doubles per load and store.</summary>
    [Benchmark]
    public void VectorColumns() => ColumnarBenchQueries.VectorColumnsQuery<ColumnarBenchWorld>(Step).Complete();

    /// <summary>
    /// <c>Body.Columns</c> with the same checked loads and masked stores, one field per loop as the per-field benchmark runs, to separate the loop's shape from
    /// the layout and the API.
    /// </summary>
    [Benchmark]
    public void VectorColumnsFieldAtATime() => ColumnarBenchQueries.VectorColumnsFieldAtATimeQuery<ColumnarBenchWorld>(Step).Complete();

    /// <summary>Vectorized over six components of one field each, as spans cast to doubles with the same masked stores.</summary>
    [Benchmark]
    public void VectorFieldComponents() => ColumnarBenchQueries.VectorFieldsQuery<ColumnarBenchWorld>(Step).Complete();

    /// <summary>Vectorized query over the struct-layout body, one entity at a time inside each piece.</summary>
    [Benchmark]
    public void VectorStructLayout() => ColumnarBenchQueries.VectorStructsQuery<ColumnarBenchWorld>(Step).Complete();

    /// <summary>Per entity through <c>Body.Ref</c>.</summary>
    [Benchmark]
    public void PerEntityRef() => ColumnarBenchQueries.PerEntityRefQuery<ColumnarBenchWorld>(Step).Complete();

    /// <summary>Per entity through six <c>ref</c> and <c>in</c> components of one field each.</summary>
    [Benchmark]
    public void PerEntityFieldComponents() => ColumnarBenchQueries.PerEntityFieldsQuery<ColumnarBenchWorld>(Step).Complete();

    /// <summary>Per entity through a <c>ref</c> to the struct-layout body.</summary>
    [Benchmark]
    public void PerEntityStructLayout() => ColumnarBenchQueries.PerEntityStructQuery<ColumnarBenchWorld>(Step).Complete();

    /// <summary><c>Read</c> of the columnar body, gathering six columns, for 1,024 typed handles.</summary>
    [Benchmark]
    public double ReadColumnar()
    {
        var sum = 0.0;
        for (var index = 0; index < Accesses; index++) sum += _columnar[index].Read<ColumnarBenchBody>().X;
        return sum;
    }

    /// <summary><c>Read</c> of the struct-layout body for 1,024 typed handles.</summary>
    [Benchmark]
    public double ReadStruct()
    {
        var sum = 0.0;
        for (var index = 0; index < Accesses; index++) sum += _structs[index].Read<StructBenchBody>().X;
        return sum;
    }

    /// <summary><c>Get</c> of the struct-layout body for 1,024 typed handles, the baseline <c>Read</c> copies from.</summary>
    [Benchmark(Baseline = true)]
    public double GetStruct()
    {
        var sum = 0.0;
        for (var index = 0; index < Accesses; index++) sum += _structs[index].Get<StructBenchBody>().X;
        return sum;
    }

    /// <summary><c>Set</c> of the columnar body, scattering six columns, for 1,024 typed handles.</summary>
    [Benchmark]
    public void SetColumnar()
    {
        var body = new ColumnarBenchBody { X = 1, VX = 2 };
        for (var index = 0; index < Accesses; index++) _columnar[index].Set(body);
    }

    /// <summary><c>Set</c> of the struct-layout body for 1,024 typed handles.</summary>
    [Benchmark]
    public void SetStruct()
    {
        var body = new StructBenchBody { X = 1, VX = 2 };
        for (var index = 0; index < Accesses; index++) _structs[index].Set(body);
    }

    private static StructBenchBody Body(int index) => new() { X = index, Y = index * 2, Z = index * 3, VX = 1, VY = 2, VZ = 3 };

    /// <summary>Runs every integrate once and checks all layouts (including the raw arrays) agree.</summary>
    private void Check()
    {
        RawVectorArrays();
        RawVectorArraysFieldAtATime();
        RawScalarArrays();
        VectorColumns();
        VectorColumnsFieldAtATime();
        VectorFieldComponents();
        VectorStructLayout();
        PerEntityRef();
        PerEntityFieldComponents();
        PerEntityStructLayout();
        var fields = ComponentArray<ColumnarBenchWorld, FieldBodyEntity, PositionX>.Items;
        for (var index = 0; index < Count; index++)
        {
            var expected = index + 2 * Step;
            if (ColumnarBenchBody.Of(_columnar[index]).X != expected + Step || _rawX[_startX + index] != expected + Step ||
                _structs[index].Get<StructBenchBody>().X != expected || fields[index].Value != expected)
            {
                throw new InvalidOperationException($"Entity {index} integrated to different positions.");
            }
        }
    }
}

/// <summary>Uses <see cref="BenchmarkJobs.SteadyState"/> across three launches and adds effective throughput and comparison against the Ryzen 9 9955HX3D DDR5-5600 peak.</summary>
public sealed class ColumnarBenchConfig : ManualConfig
{
    public ColumnarBenchConfig()
    {
        AddJob(BenchmarkJobs.SteadyState.WithLaunchCount(3));
        AddColumn(new ThroughputColumn());
        AddColumn(new TheoreticalBandwidthColumn());
    }
}

file sealed class ThroughputColumn : IColumn
{
    public string Id => nameof(ThroughputColumn);
    public string ColumnName => "Throughput";
    public bool AlwaysShow => true;
    public ColumnCategory Category => ColumnCategory.Custom;
    public int PriorityInCategory => 0;
    public bool IsNumeric => true;
    public UnitType UnitType => UnitType.Dimensionless;
    public string Legend => "Effective logical read+write bandwidth for the 7.2 MB integrate pass (read X/Y/Z, read VX/VY/VZ, write X/Y/Z).";
    public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase) => false;
    public bool IsAvailable(Summary summary) => true;
    public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style) => GetValue(summary, benchmarkCase);

    public string GetValue(Summary summary, BenchmarkCase benchmarkCase)
    {
        if (!Bandwidth.IsIntegrate(benchmarkCase) || summary[benchmarkCase]?.ResultStatistics is not { Mean: > 0 } stats)
        {
            return "-";
        }

        // IntegrateBytes / mean(ns) == GB/s.
        return $"{ColumnarBenchmarks.IntegrateBytes / stats.Mean:F1} GB/s";
    }
}

file sealed class TheoreticalBandwidthColumn : IColumn
{
    public string Id => nameof(TheoreticalBandwidthColumn);
    public string ColumnName => "vs 89.6 GB/s DRAM";
    public bool AlwaysShow => true;
    public ColumnCategory Category => ColumnCategory.Custom;
    public int PriorityInCategory => 1;
    public bool IsNumeric => true;
    public UnitType UnitType => UnitType.Dimensionless;
    public string Legend => "Effective integrate throughput divided by dual-channel DDR5-5600 peak (89.6 GB/s; 80.36 us floor for 7.2 MB). Above 100% indicates L3 cache residency.";
    public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase) => false;
    public bool IsAvailable(Summary summary) => true;
    public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style) => GetValue(summary, benchmarkCase);

    public string GetValue(Summary summary, BenchmarkCase benchmarkCase)
    {
        if (!Bandwidth.IsIntegrate(benchmarkCase) || summary[benchmarkCase]?.ResultStatistics is not { Mean: > 0 } stats)
        {
            return "-";
        }

        var bytesPerSecond = ColumnarBenchmarks.IntegrateBytes / (stats.Mean * 1e-9);
        return $"{100.0 * bytesPerSecond / ColumnarBenchmarks.TheoreticalDramBytesPerSecond:F1}%";
    }
}

file static class Bandwidth
{
    public static bool IsIntegrate(BenchmarkCase benchmarkCase) =>
        benchmarkCase.Descriptor.WorkloadMethod.Name.StartsWith("Raw", StringComparison.Ordinal) ||
        benchmarkCase.Descriptor.WorkloadMethod.Name.StartsWith("Vector", StringComparison.Ordinal) ||
        benchmarkCase.Descriptor.WorkloadMethod.Name.StartsWith("PerEntity", StringComparison.Ordinal);
}

public readonly struct ColumnarBenchWorld : IWorld;

[Component(Layout = ComponentLayout.Columns)]
public partial struct ColumnarBenchBody
{
    public double X, Y, Z, VX, VY, VZ;
}

[Component]
public struct StructBenchBody
{
    public double X, Y, Z, VX, VY, VZ;
}

[Component] public struct PositionX { public double Value; }
[Component] public struct PositionY { public double Value; }
[Component] public struct PositionZ { public double Value; }
[Component] public struct VelocityX { public double Value; }
[Component] public struct VelocityY { public double Value; }
[Component] public struct VelocityZ { public double Value; }

[WithComponent(typeof(ColumnarBenchBody))]
public struct ColumnarBodyEntity : IArchetype;

[WithComponent(typeof(PositionX), typeof(PositionY), typeof(PositionZ), typeof(VelocityX), typeof(VelocityY), typeof(VelocityZ))]
public struct FieldBodyEntity : IArchetype;

[WithComponent(typeof(StructBenchBody))]
public struct StructBodyEntity : IArchetype;

internal static partial class ColumnarBenchQueries
{
    private const int Lanes = 4;

    [VectorizedQuery(typeof(ColumnarBodyEntity), VectorSize = 64)]
    private static void VectorColumns<TWorld>(QueryBatch batch, ColumnarBenchBody.Columns bodies, double step) where TWorld : struct, IWorld
    {
        var scale = Vector256.Create(step);
        for (var index = 0; index < batch.Length; index += Lanes)
        {
            bodies.X.Store(index, bodies.X.Load(index) + bodies.VX.Load(index) * scale);
            bodies.Y.Store(index, bodies.Y.Load(index) + bodies.VY.Load(index) * scale);
            bodies.Z.Store(index, bodies.Z.Load(index) + bodies.VZ.Load(index) * scale);
        }
    }

    [VectorizedQuery(typeof(ColumnarBodyEntity), VectorSize = 64)]
    private static void VectorColumnsFieldAtATime<TWorld>(QueryBatch batch, ColumnarBenchBody.Columns bodies, double step) where TWorld : struct, IWorld
    {
        var scale = Vector256.Create(step);
        Integrate(batch, bodies.X, bodies.VX, scale);
        Integrate(batch, bodies.Y, bodies.VY, scale);
        Integrate(batch, bodies.Z, bodies.VZ, scale);
    }

    private static void Integrate(QueryBatch batch, Column<double> positions, Column<double> velocities, Vector256<double> scale)
    {
        for (var index = 0; index < batch.Length; index += Lanes)
        {
            positions.Store(index, positions.Load(index) + velocities.Load(index) * scale);
        }
    }

    [VectorizedQuery(typeof(FieldBodyEntity), VectorSize = 64)]
    private static void VectorFields<TWorld>(QueryBatch batch, Span<PositionX> x, Span<PositionY> y, Span<PositionZ> z, ReadOnlySpan<VelocityX> vx, ReadOnlySpan<VelocityY> vy,
        ReadOnlySpan<VelocityZ> vz, double step) where TWorld : struct, IWorld
    {
        var scale = Vector256.Create(step);
        Integrate(batch, MemoryMarshal.Cast<PositionX, double>(x), MemoryMarshal.Cast<VelocityX, double>(vx), scale);
        Integrate(batch, MemoryMarshal.Cast<PositionY, double>(y), MemoryMarshal.Cast<VelocityY, double>(vy), scale);
        Integrate(batch, MemoryMarshal.Cast<PositionZ, double>(z), MemoryMarshal.Cast<VelocityZ, double>(vz), scale);
    }

    [VectorizedQuery(typeof(StructBodyEntity), VectorSize = 64)]
    private static void VectorStructs<TWorld>(QueryBatch batch, Span<StructBenchBody> bodies, double step) where TWorld : struct, IWorld
    {
        for (var index = 0; index < batch.Length; index++)
        {
            if (batch.IsFull || batch.IsSelected(index))
            {
                ref var body = ref bodies[index];
                body.X += body.VX * step;
                body.Y += body.VY * step;
                body.Z += body.VZ * step;
            }
        }
    }

    [Query(typeof(ColumnarBodyEntity))]
    private static void PerEntityRef<TWorld>(ColumnarBenchBody.Ref body, double step) where TWorld : struct, IWorld
    {
        body.X += body.VX * step;
        body.Y += body.VY * step;
        body.Z += body.VZ * step;
    }

    [Query(typeof(FieldBodyEntity))]
    private static void PerEntityFields<TWorld>(ref PositionX x, ref PositionY y, ref PositionZ z, in VelocityX vx, in VelocityY vy, in VelocityZ vz, double step)
        where TWorld : struct, IWorld
    {
        x.Value += vx.Value * step;
        y.Value += vy.Value * step;
        z.Value += vz.Value * step;
    }

    [Query(typeof(StructBodyEntity))]
    private static void PerEntityStruct<TWorld>(ref StructBenchBody body, double step) where TWorld : struct, IWorld
    {
        body.X += body.VX * step;
        body.Y += body.VY * step;
        body.Z += body.VZ * step;
    }

    /// <summary>The columnar store by hand: blend with the lane mask unless the piece is full.</summary>
    private static void Integrate(QueryBatch batch, Span<double> positions, ReadOnlySpan<double> velocities, Vector256<double> scale)
    {
        ref var position = ref MemoryMarshal.GetReference(positions);
        ref var velocity = ref MemoryMarshal.GetReference(velocities);
        for (var index = 0; index < batch.Length; index += Lanes)
        {
            var old = Vector256.LoadUnsafe(ref position, (nuint)index);
            var value = old + Vector256.LoadUnsafe(ref velocity, (nuint)index) * scale;
            if (!batch.IsFull) value = Vector256.ConditionalSelect(batch.LaneMask<double>(index), value, old);
            value.StoreUnsafe(ref position, (nuint)index);
        }
    }
}
