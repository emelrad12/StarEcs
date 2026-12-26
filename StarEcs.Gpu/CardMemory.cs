using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace StarEcs.Gpu;

/// <summary>A piece of memory that the card can use for anything: buffers of shaders, copies, and structures that rays search.</summary>
internal sealed unsafe class CardMemory : IDisposable
{
    private const BufferUsageFlags Anything = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.ShaderDeviceAddressBit
        | BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;

    internal readonly Buffer Handle;

    /// <summary>Where the memory begins, as shaders and structure builds address it.</summary>
    internal readonly ulong Address;

    /// <summary>Where the processor reads and writes the memory, or null for the card's own.</summary>
    internal readonly void* Mapped;

    private readonly VulkanCard _card;
    private readonly DeviceMemory _memory;

    internal CardMemory(VulkanCard card, ulong size, GpuMemory kind)
    {
        _card = card;
        var create = new BufferCreateInfo { SType = StructureType.BufferCreateInfo, Size = size, Usage = Anything };
        VulkanCard.Check(card.Api.CreateBuffer(card.Device, &create, null, out Handle), $"make a buffer of {size} bytes");
        card.Api.GetBufferMemoryRequirements(card.Device, Handle, out MemoryRequirements needs);
        var addressable = new MemoryAllocateFlagsInfo { SType = StructureType.MemoryAllocateFlagsInfo, Flags = MemoryAllocateFlags.DeviceAddressBit };
        var allocate = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            PNext = &addressable,
            AllocationSize = needs.Size,
            MemoryTypeIndex = card.MemoryType(needs.MemoryTypeBits, PropertiesOf(kind)),
        };
        VulkanCard.Check(card.Api.AllocateMemory(card.Device, &allocate, null, out _memory), $"give {needs.Size} bytes of {kind} memory");
        VulkanCard.Check(card.Api.BindBufferMemory(card.Device, Handle, _memory, 0), "use its memory");
        var address = new BufferDeviceAddressInfo { SType = StructureType.BufferDeviceAddressInfo, Buffer = Handle };
        Address = card.Api.GetBufferDeviceAddress(card.Device, &address);
        if (kind == GpuMemory.Card) return;

        void* mapped;
        VulkanCard.Check(card.Api.MapMemory(card.Device, _memory, 0, size, 0, &mapped), "show its memory to the processor");
        Mapped = mapped;
    }

    private static MemoryPropertyFlags PropertiesOf(GpuMemory kind) => kind switch
    {
        GpuMemory.Upload => MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
        GpuMemory.Card => MemoryPropertyFlags.DeviceLocalBit,
        // Cached, because the processor would otherwise read it many times slower.
        GpuMemory.Download => MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit | MemoryPropertyFlags.HostCachedBit,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of memory."),
    };

    public void Dispose()
    {
        _card.Api.DestroyBuffer(_card.Device, Handle, null);
        _card.Api.FreeMemory(_card.Device, _memory, null);
    }
}
