using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Gpu.Tests;

/// <summary>Rays that a shader of these tests traces in scenes of boxes.</summary>
[TestClass]
public class RaySceneTest
{
    private static readonly BoxBounds[] TwoBoxes = [new(new Vector3(-1, -1, -1), new Vector3(1, 1, 1)), new(new Vector3(4, -1, -2), new Vector3(6, 3, 2))];

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Line(Vector3 From, float Length, Vector3 Way, uint Mask);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Found(int Instance, int Box, float Along);

    private static Found[] Trace(RayScene scene, GpuBuffer<RayInstance>? instances, int placed, params ReadOnlySpan<Line> lines)
    {
        Accelerator card = TestCard.Card;
        using ComputeShader find = card.CreateShader(TestCard.Spirv("find"), GpuBinding.Scene, GpuBinding.Buffer, GpuBinding.Buffer, GpuBinding.Buffer);
        using GpuBuffer<Line> rays = TestCard.Upload(lines);
        using GpuBuffer<BoxBounds> boxes = TestCard.Upload<BoxBounds>(TwoBoxes);
        using GpuBuffer<Found> answer = card.CreateBuffer<Found>(lines.Length, GpuMemory.Download);
        using GpuWork work = card.CreateWork();
        if (instances is not null) work.Build(scene, instances, placed);
        work.Run(find, (lines.Length + 63) / 64, lines.Length, scene, rays, boxes, answer);
        work.Start();
        work.Wait();
        return answer.Span.ToArray();
    }

    [TestMethod]
    public void Build_ModelsMovedAndTurned_AreHitWhereTheyAre()
    {
        Accelerator card = TestCard.Card;
        using BoxModel model = card.CreateBoxModel(TwoBoxes);
        Assert.AreEqual(2, model.Boxes);
        // The second is turned a quarter about Z, which takes its other box from X to Y.
        using GpuBuffer<RayInstance> instances = TestCard.Upload(
            new RayInstance(model, new Vector3(100, 0, 0), Quaternion.Identity, number: 7),
            new RayInstance(model, new Vector3(0, 50, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), number: 8));
        using RayScene scene = card.CreateRayScene(2);

        Found[] found = Trace(scene, instances, 2,
            new Line(new Vector3(0, 0.1f, 0.2f), 1000, Vector3.UnitX, 0xFF),
            new Line(new Vector3(200, 0.1f, 0.2f), 1000, -Vector3.UnitX, 0xFF),
            new Line(new Vector3(0.1f, 100, 0.2f), 1000, -Vector3.UnitY, 0xFF),
            new Line(new Vector3(0.1f, 0, 0.2f), 1000, Vector3.UnitY, 0xFF),
            new Line(new Vector3(0, 0.1f, 0.2f), 98, Vector3.UnitX, 0xFF),
            new Line(new Vector3(0, 10, 0), 1000, Vector3.UnitX, 0xFF));

        Assert.AreSequenceEqual<(int, int)>([(7, 0), (7, 1), (8, 1), (8, 0), (-1, -1), (-1, -1)], found.Select(hit => (hit.Instance, hit.Box)));
        float[] along = [99, 94, 44, 49];
        for (int index = 0; index < along.Length; index++) Assert.AreEqual(along[index], found[index].Along, 1e-3f, $"ray {index}");
    }

    [TestMethod]
    public void Build_AgainAfterAMoveAndWithFewerInstances_FindsOnlyWhatIsThereNow()
    {
        Accelerator card = TestCard.Card;
        using BoxModel model = card.CreateBoxModel(TwoBoxes);
        using GpuBuffer<RayInstance> instances = TestCard.Upload(
            new RayInstance(model, new Vector3(10, 0, 0), Quaternion.Identity, 0), new RayInstance(model, new Vector3(0, 10, 0), Quaternion.Identity, 1));
        using RayScene scene = card.CreateRayScene(1000);
        Line right = new(new Vector3(0, 0.1f, 0.2f), 1000, Vector3.UnitX, 0xFF), up = new(new Vector3(0.1f, 0, 0.2f), 1000, Vector3.UnitY, 0xFF);
        Assert.AreSequenceEqual<int>([0, 1], Trace(scene, instances, 2, right, up).Select(hit => hit.Instance));

        Assert.AreSequenceEqual<int>([0, 1], Trace(scene, null, 0, right, up).Select(hit => hit.Instance), "work after the one that built it");

        instances.Span[0] = new RayInstance(model, new Vector3(20, 0, 0), Quaternion.Identity, 5);
        instances.Span[1] = default;
        Assert.AreSequenceEqual<int>([5, -1], Trace(scene, instances, 2, right, up).Select(hit => hit.Instance), "a default instance places nothing");
        Found[] moved = Trace(scene, instances, 1, right, up);
        Assert.AreSequenceEqual<int>([5, -1], moved.Select(hit => hit.Instance));
        Assert.AreEqual(19, moved[0].Along, 1e-3f);

        Assert.AreSequenceEqual<int>([-1, -1], Trace(scene, instances, 0, right, up).Select(hit => hit.Instance), "an empty scene");
    }

    [TestMethod]
    public void Trace_RayWhoseMaskSharesNoBitWithTheNearest_HitsTheOneBehind()
    {
        Accelerator card = TestCard.Card;
        using BoxModel model = card.CreateBoxModel(TwoBoxes);
        using GpuBuffer<RayInstance> instances = TestCard.Upload(
            new RayInstance(model, new Vector3(10, 0, 0), Quaternion.Identity, 1, mask: 1), new RayInstance(model, new Vector3(30, 0, 0), Quaternion.Identity, RayInstance.MaxNumber, mask: 2));
        using RayScene scene = card.CreateRayScene(2);
        Line all = new(new Vector3(0, 0.1f, 0.2f), 1000, Vector3.UnitX, 0xFF);

        Found[] found = Trace(scene, instances, 2, all, all with { Mask = 1 }, all with { Mask = 2 }, all with { Mask = 4 });
        Assert.AreSequenceEqual<int>([1, 1, RayInstance.MaxNumber, -1], found.Select(hit => hit.Instance));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RayInstance(model, default, Quaternion.Identity, RayInstance.MaxNumber + 1));
    }

    [TestMethod]
    public void Run_SceneThatWasNeverBuilt_ThrowsAndTheSceneCanStillBeBuilt()
    {
        Accelerator card = TestCard.Card;
        using BoxModel model = card.CreateBoxModel(TwoBoxes);
        using GpuBuffer<RayInstance> instances = TestCard.Upload(new RayInstance(model, new Vector3(10, 0, 0), Quaternion.Identity, 3));
        using RayScene scene = card.CreateRayScene(1);
        var right = new Line(new Vector3(0, 0.1f, 0.2f), 1000, Vector3.UnitX, 0xFF);

        Assert.Contains("never built", Assert.ThrowsExactly<InvalidOperationException>(() => Trace(scene, null, 0, right)).Message);
        Assert.AreEqual(3, Trace(scene, instances, 1, right)[0].Instance);
    }

    [TestMethod]
    public void RayInstance_InMemory_IsAsShadersWriteIt()
    {
        using BoxModel model = TestCard.Card.CreateBoxModel(TwoBoxes);
        RayInstance instance = new(model, new Vector3(1, 2, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), number: 5, mask: 3);
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<RayInstance>(in instance));

        Assert.AreEqual(64, Marshal.SizeOf<RayInstance>());
        float[] rows = MemoryMarshal.Cast<byte, float>(bytes[..48]).ToArray();
        float[] expected = [0, -1, 0, 1, 1, 0, 0, 2, 0, 0, 1, 3];
        for (int index = 0; index < rows.Length; index++) Assert.AreEqual(expected[index], rows[index], 1e-6f, $"value {index}");
        Assert.AreEqual(5u | 3u << 24, MemoryMarshal.Read<uint>(bytes[48..]));
        Assert.AreEqual(0u, MemoryMarshal.Read<uint>(bytes[52..]));
        Assert.AreEqual(model.Address, MemoryMarshal.Read<ulong>(bytes[56..]));
    }
}
