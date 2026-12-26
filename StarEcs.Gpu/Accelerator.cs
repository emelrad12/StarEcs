namespace StarEcs.Gpu;

/// <summary>
/// The graphics card: it runs compute shaders and traces rays with the card's ray tracing hardware. The program has one, which StarEcs opens and closes. Any
/// thread may use it. What is made here lives until it is disposed, or until StarEcs is. After that nothing more can be made.
/// <para>
/// A card or driver that fails throws <see cref="InvalidOperationException"/>, also when the card has no memory left.
/// </para>
/// </summary>
public sealed class Accelerator
{
    private readonly HashSet<GpuObject> _objects = [];
    private readonly Lock _sync = new();
    private volatile bool _closed;

    private Accelerator(VulkanCard card) => Card = card;

    internal VulkanCard Card { get; }

    /// <summary>The card's name, as its driver gives it.</summary>
    public string Name => Card.Name;

    /// <summary>Opens the machine's best card, or returns null when it has none that traces rays.</summary>
    internal static Accelerator? Open() => VulkanCard.Open() is { } card ? new Accelerator(card) : null;

    /// <summary>Makes an array of <paramref name="count"/> values, at least one, whose content is undefined at first.</summary>
    public GpuBuffer<T> CreateBuffer<T>(int count, GpuMemory memory) where T : unmanaged
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (!Enum.IsDefined(memory)) throw new ArgumentOutOfRangeException(nameof(memory), memory, "Not a kind of memory.");
        return Keep(new GpuBuffer<T>(this, count, memory));
    }

    /// <summary>
    /// Makes a shader ready to run. <paramref name="spirv"/> is a compute shader compiled to SPIR-V for Vulkan 1.2, with the entry point <c>main</c>.
    /// <paramref name="bindings"/> says what it binds in descriptor set 0, in the order of the binding numbers, which start at 0 and have no gaps.
    /// </summary>
    public ComputeShader CreateShader(ReadOnlySpan<byte> spirv, params ReadOnlySpan<GpuBinding> bindings) => Keep(new ComputeShader(this, spirv, bindings));

    /// <summary>Makes a model of at least one box, which a <see cref="RayScene"/> can place many times. It is built on the card before this returns.</summary>
    public BoxModel CreateBoxModel(ReadOnlySpan<BoxBounds> boxes)
    {
        if (boxes.IsEmpty) throw new ArgumentException("A model needs at least one box.", nameof(boxes));
        using GpuBuffer<BoxBounds> input = CreateBuffer<BoxBounds>(boxes.Length, GpuMemory.Upload);
        boxes.CopyTo(input.Span);
        BoxModel model = Keep(new BoxModel(this, boxes.Length));
        using GpuWork work = CreateWork();
        work.Build(model, input);
        work.Start();
        work.Wait();
        model.Structure.NeverBuildAgain();
        return model;
    }

    /// <summary>
    /// Makes a scene with room for <paramref name="capacity"/> placed models, from one to <see cref="RayScene.MaxCapacity"/>. Rays can search it once a
    /// <see cref="GpuWork"/> has built it.
    /// </summary>
    public RayScene CreateRayScene(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, RayScene.MaxCapacity);
        return Keep(new RayScene(this, capacity));
    }

    /// <summary>Makes an empty list of steps for the card.</summary>
    public GpuWork CreateWork() => Keep(new GpuWork(this));

    private T Keep<T>(T made) where T : GpuObject
    {
        lock (_sync) _objects.Add(made);
        return made;
    }

    internal void ThrowIfClosed() => ObjectDisposedException.ThrowIf(_closed, this);

    /// <summary>Takes something that is being disposed off the list. False when it was disposed before.</summary>
    internal bool Forget(GpuObject made)
    {
        lock (_sync) return _objects.Remove(made);
    }

    /// <summary>Waits for all work, frees everything that was made here, and closes the card.</summary>
    internal void Close()
    {
        _closed = true;
        Card.WaitUntilIdle();
        foreach (GpuObject made in _objects.ToArray()) made.Dispose();
        Card.Dispose();
    }
}
