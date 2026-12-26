using Silk.NET.Vulkan;

namespace StarEcs.Gpu;

/// <summary>
/// A list of steps for the card. Each step sees what all steps before it wrote, and what all work that was started earlier wrote. <see cref="Start"/> sends the
/// list and <see cref="Wait"/> blocks until it is done, after which the list is empty and can be filled again. One thread at a time may use a list; several
/// lists may be used at once.
/// </summary>
public sealed unsafe class GpuWork : GpuObject
{
    /// <summary>The most groups that one <see cref="Run{TValues}"/> takes. Every card takes this many.</summary>
    public const int MaxGroups = 65_535;

    private const PipelineStageFlags AnyStep = PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit | PipelineStageFlags.AccelerationStructureBuildBitKhr;
    private const AccessFlags Writes = AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit | AccessFlags.AccelerationStructureWriteBitKhr;
    private const AccessFlags Reads = AccessFlags.ShaderReadBit | AccessFlags.TransferReadBit | AccessFlags.AccelerationStructureReadBitKhr;

    private readonly CommandPool _pool;
    private readonly CommandBuffer _commands;
    private readonly Fence _done;
    private bool _filling, _running;

    internal GpuWork(Accelerator accelerator) : base(accelerator)
    {
        var pool = new CommandPoolCreateInfo { SType = StructureType.CommandPoolCreateInfo, QueueFamilyIndex = Card.Family };
        VulkanCard.Check(Card.Api.CreateCommandPool(Card.Device, &pool, null, out _pool), "make a list of steps");
        var commands = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = _pool, CommandBufferCount = 1 };
        VulkanCard.Check(Card.Api.AllocateCommandBuffers(Card.Device, &commands, out _commands), "make a list of steps");
        var fence = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
        VulkanCard.Check(Card.Api.CreateFence(Card.Device, &fence, null, out _done), "make a list of steps");
    }

    /// <summary>Adds a copy of the first <paramref name="count"/> values of <paramref name="from"/> to the start of <paramref name="to"/>, another buffer.</summary>
    public void Copy<T>(GpuBuffer<T> from, GpuBuffer<T> to, int count) where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (from == to) throw new ArgumentException("A buffer cannot be copied to itself.", nameof(to));
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Math.Min(from.Count, to.Count));
        from.ThrowIfDisposed();
        to.ThrowIfDisposed();
        BeginStep();
        if (count == 0) return;
        var all = new BufferCopy(0, 0, (ulong)count * (ulong)sizeof(T));
        Card.Api.CmdCopyBuffer(_commands, from.Block.Handle, to.Block.Handle, 1, &all);
    }

    /// <summary>
    /// Adds a run of <paramref name="shader"/> with <paramref name="groups"/> groups of threads along the first axis, at most <see cref="MaxGroups"/>.
    /// </summary>
    /// <param name="values">What the shader reads as push constants: a multiple of 4 bytes, at most <see cref="ComputeShader.MaxValueBytes"/>.</param>
    /// <param name="resources">What it binds, in the order of the binding numbers. A scene must have been built, by this list or an earlier one.</param>
    public void Run<TValues>(ComputeShader shader, int groups, in TValues values, params ReadOnlySpan<GpuResource> resources) where TValues : unmanaged
    {
        ArgumentNullException.ThrowIfNull(shader);
        shader.ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(groups);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups, MaxGroups);
        if (sizeof(TValues) % 4 != 0 || sizeof(TValues) > ComputeShader.MaxValueBytes)
            throw new ArgumentException($"Values are a multiple of 4 bytes and at most {ComputeShader.MaxValueBytes}; {typeof(TValues).Name} has {sizeof(TValues)}.", nameof(values));
        if (resources.Length != shader.Bindings.Length) throw new ArgumentException($"The shader binds {shader.Bindings.Length} resources and got {resources.Length}.", nameof(resources));
        for (int index = 0; index < resources.Length; index++)
        {
            resources[index].ThrowIfDisposed();
            if (resources[index].Binding != shader.Bindings[index])
                throw new ArgumentException($"Binding {index} is a {shader.Bindings[index]} and got a {resources[index].Binding}.", nameof(resources));
            if (resources[index] is RayScene { IsBuilt: false }) throw new InvalidOperationException($"The scene at binding {index} was never built.");
        }

        BeginStep();
        Card.Api.CmdBindPipeline(_commands, PipelineBindPoint.Compute, shader.Pipeline);
        Bind(shader, resources);
        fixed (TValues* first = &values) Card.Api.CmdPushConstants(_commands, shader.Layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(TValues), first);
        Card.Api.CmdDispatch(_commands, (uint)groups, 1, 1);
    }

    /// <summary>Adds the building of <paramref name="scene"/> from the first <paramref name="count"/> values of <paramref name="instances"/>.</summary>
    public void Build(RayScene scene, GpuBuffer<RayInstance> instances, int count)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(instances);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Math.Min(scene.Capacity, instances.Count));
        scene.ThrowIfDisposed();
        instances.ThrowIfDisposed();
        BeginStep();
        scene.Structure.Build(_commands, instances.Block.Address, (uint)count);
        scene.IsBuilt = true;
    }

    /// <summary>Adds the building of <paramref name="model"/>, which has as many boxes as <paramref name="boxes"/>.</summary>
    internal void Build(BoxModel model, GpuBuffer<BoxBounds> boxes)
    {
        BeginStep();
        model.Structure.Build(_commands, boxes.Block.Address, (uint)boxes.Count);
    }

    /// <summary>Sends the steps to the card and returns at once.</summary>
    public void Start()
    {
        ThrowIfDisposed();
        ThrowIfRunning();
        if (!_filling) Begin();
        Barrier(PipelineStageFlags.HostBit, AccessFlags.HostReadBit);
        VulkanCard.Check(Card.Api.EndCommandBuffer(_commands), "take a list of steps");
        Card.Submit(_commands, _done);
        (_filling, _running) = (false, true);
    }

    /// <summary>
    /// Blocks until every step is done. The calling thread sleeps and runs no queued work meanwhile. That is safe on a worker too, because the card needs none
    /// of them to finish.
    /// </summary>
    public void Wait()
    {
        ThrowIfDisposed();
        if (!_running) throw new InvalidOperationException("This work was not started.");
        WaitUntilDone();
    }

    private void WaitUntilDone()
    {
        Fence done = _done;
        VulkanCard.Check(Card.Api.WaitForFences(Card.Device, 1, &done, true, ulong.MaxValue), "finish its work");
        VulkanCard.Check(Card.Api.ResetFences(Card.Device, 1, &done), "finish its work");
        _running = false;
    }

    private void ThrowIfRunning()
    {
        if (_running) throw new InvalidOperationException("This work was started and has not been waited for.");
    }

    private void Begin()
    {
        VulkanCard.Check(Card.Api.ResetCommandPool(Card.Device, _pool, 0), "empty a list of steps");
        var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
        VulkanCard.Check(Card.Api.BeginCommandBuffer(_commands, &begin), "begin a list of steps");
        _filling = true;
    }

    /// <summary>Has the next step wait for everything before it, this list's steps and those of work started earlier.</summary>
    private void BeginStep()
    {
        ThrowIfDisposed();
        ThrowIfRunning();
        if (!_filling) Begin();
        Barrier(AnyStep, Reads | Writes);
    }

    private void Barrier(PipelineStageFlags next, AccessFlags access)
    {
        var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = Writes, DstAccessMask = access };
        Card.Api.CmdPipelineBarrier(_commands, AnyStep, next, 0, 1, &barrier, 0, null, 0, null);
    }

    private void Bind(ComputeShader shader, ReadOnlySpan<GpuResource> resources)
    {
        if (resources.IsEmpty) return;
        DescriptorBufferInfo* buffers = stackalloc DescriptorBufferInfo[resources.Length];
        AccelerationStructureKHR* structures = stackalloc AccelerationStructureKHR[resources.Length];
        var scenes = stackalloc WriteDescriptorSetAccelerationStructureKHR[resources.Length];
        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[resources.Length];
        for (int index = 0; index < resources.Length; index++)
        {
            writes[index] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstBinding = (uint)index,
                DescriptorCount = 1,
                DescriptorType = ComputeShader.TypeOf(resources[index].Binding),
            };
            if (resources[index] is GpuBuffer buffer)
            {
                buffers[index] = new DescriptorBufferInfo(buffer.Block.Handle, 0, Vk.WholeSize);
                writes[index].PBufferInfo = &buffers[index];
            }
            else
            {
                structures[index] = ((RayScene)resources[index]).Structure.Handle;
                scenes[index] = new WriteDescriptorSetAccelerationStructureKHR
                {
                    SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
                    AccelerationStructureCount = 1,
                    PAccelerationStructures = &structures[index],
                };
                writes[index].PNext = &scenes[index];
            }
        }

        Card.Descriptors.CmdPushDescriptorSet(_commands, PipelineBindPoint.Compute, shader.Layout, 0, (uint)resources.Length, writes);
    }

    private protected override void Free()
    {
        if (_running) WaitUntilDone();
        Card.Api.DestroyFence(Card.Device, _done, null);
        Card.Api.DestroyCommandPool(Card.Device, _pool, null);
    }
}
