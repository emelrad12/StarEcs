using System.Buffers.Binary;
using Silk.NET.Vulkan;

namespace StarEcs.Gpu;

/// <summary>A compiled compute shader and what it binds, ready to run in a <see cref="GpuWork"/>.</summary>
public sealed unsafe class ComputeShader : GpuObject
{
    /// <summary>The most bytes of values that a run can give a shader directly. Every card takes this many.</summary>
    public const int MaxValueBytes = 128;

    /// <summary>The most resources that a shader can bind. Every card takes this many.</summary>
    public const int MaxBindings = 32;

    private const uint SpirvMark = 0x07230203;

    private readonly GpuBinding[] _bindings;
    private readonly DescriptorSetLayout _set;

    internal ComputeShader(Accelerator accelerator, ReadOnlySpan<byte> spirv, ReadOnlySpan<GpuBinding> bindings) : base(accelerator)
    {
        if (spirv.Length < 4 || spirv.Length % 4 != 0 || BinaryPrimitives.ReadUInt32LittleEndian(spirv) != SpirvMark) throw new ArgumentException("This is not SPIR-V.", nameof(spirv));
        if (bindings.Length > MaxBindings) throw new ArgumentException($"A shader binds at most {MaxBindings} resources, not {bindings.Length}.", nameof(bindings));
        _bindings = bindings.ToArray();
        Span<DescriptorSetLayoutBinding> slots = stackalloc DescriptorSetLayoutBinding[bindings.Length];
        for (int index = 0; index < slots.Length; index++) slots[index] = new DescriptorSetLayoutBinding((uint)index, TypeOf(bindings[index]), 1, ShaderStageFlags.ComputeBit);
        fixed (DescriptorSetLayoutBinding* first = slots)
        {
            // Pushed: the bindings are written into the list of steps, so nothing has to be kept for each run.
            var set = new DescriptorSetLayoutCreateInfo
            {
                SType = StructureType.DescriptorSetLayoutCreateInfo,
                Flags = DescriptorSetLayoutCreateFlags.PushDescriptorBitKhr,
                BindingCount = (uint)slots.Length,
                PBindings = first,
            };
            VulkanCard.Check(Card.Api.CreateDescriptorSetLayout(Card.Device, &set, null, out _set), "take a shader's bindings");
        }

        DescriptorSetLayout sets = _set;
        var values = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, MaxValueBytes);
        var layout = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &sets,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &values,
        };
        VulkanCard.Check(Card.Api.CreatePipelineLayout(Card.Device, &layout, null, out PipelineLayout made), "take a shader's bindings");
        Layout = made;
        Pipeline = Compile(spirv);
    }

    internal PipelineLayout Layout { get; }

    internal Pipeline Pipeline { get; }

    /// <summary>What the shader binds, in the order of the binding numbers.</summary>
    public ReadOnlySpan<GpuBinding> Bindings => _bindings;

    internal static DescriptorType TypeOf(GpuBinding binding) => binding switch
    {
        GpuBinding.Buffer => DescriptorType.StorageBuffer,
        GpuBinding.Scene => DescriptorType.AccelerationStructureKhr,
        _ => throw new ArgumentOutOfRangeException(nameof(binding), binding, "Not a kind of binding."),
    };

    private Pipeline Compile(ReadOnlySpan<byte> spirv)
    {
        // Copied, because the driver needs whole words at an address that is a multiple of four.
        uint[] words = new uint[spirv.Length / 4];
        spirv.CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(words.AsSpan()));
        fixed (uint* code = words)
        fixed (byte* main = "main"u8)
        {
            var module = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)spirv.Length, PCode = code };
            VulkanCard.Check(Card.Api.CreateShaderModule(Card.Device, &module, null, out ShaderModule shader), "read a shader");
            var create = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Layout = Layout,
                Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = shader, PName = main },
            };
            VulkanCard.Check(Card.Api.CreateComputePipelines(Card.Device, default, 1, &create, null, out Pipeline pipeline), "compile a shader");
            Card.Api.DestroyShaderModule(Card.Device, shader, null);
            return pipeline;
        }
    }

    private protected override void Free()
    {
        Card.Api.DestroyPipeline(Card.Device, Pipeline, null);
        Card.Api.DestroyPipelineLayout(Card.Device, Layout, null);
        Card.Api.DestroyDescriptorSetLayout(Card.Device, _set, null);
    }
}
