using Silk.NET.Vulkan;

namespace StarEcs.Gpu;

/// <summary>A structure that rays search, with room for a number of boxes or placed models, and the memory that building it needs.</summary>
internal sealed unsafe class RayStructure : IDisposable
{
    internal readonly AccelerationStructureKHR Handle;

    /// <summary>What a structure of placed models names this one by.</summary>
    internal readonly ulong Address;

    private readonly VulkanCard _card;
    private readonly AccelerationStructureTypeKHR _type;
    private readonly CardMemory _storage;

    /// <summary>What building needs, or null once the structure is never built again.</summary>
    private CardMemory? _scratch;

    internal RayStructure(VulkanCard card, AccelerationStructureTypeKHR type, uint capacity)
    {
        (_card, _type) = (card, type);
        AccelerationStructureGeometryKHR geometry = Geometry(0);
        AccelerationStructureBuildGeometryInfoKHR build = Describe(&geometry);
        var sizes = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
        card.Structures.GetAccelerationStructureBuildSizes(card.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, &build, &capacity, &sizes);
        _storage = new CardMemory(card, sizes.AccelerationStructureSize, GpuMemory.Card);
        _scratch = new CardMemory(card, sizes.BuildScratchSize + card.ScratchAlignment, GpuMemory.Card);
        var create = new AccelerationStructureCreateInfoKHR { SType = StructureType.AccelerationStructureCreateInfoKhr, Buffer = _storage.Handle, Size = sizes.AccelerationStructureSize, Type = type };
        AccelerationStructureKHR handle;
        VulkanCard.Check(card.Structures.CreateAccelerationStructure(card.Device, &create, null, &handle), "make a structure for rays");
        Handle = handle;
        var address = new AccelerationStructureDeviceAddressInfoKHR { SType = StructureType.AccelerationStructureDeviceAddressInfoKhr, AccelerationStructure = handle };
        Address = card.Structures.GetAccelerationStructureDeviceAddress(card.Device, &address);
    }

    /// <summary>Records the build from the <paramref name="count"/> boxes or instances at <paramref name="input"/>.</summary>
    internal void Build(CommandBuffer commands, ulong input, uint count)
    {
        AccelerationStructureGeometryKHR geometry = Geometry(input);
        AccelerationStructureBuildGeometryInfoKHR build = Describe(&geometry);
        build.DstAccelerationStructure = Handle;
        ulong alignment = _card.ScratchAlignment;
        build.ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = (_scratch!.Address + alignment - 1) / alignment * alignment };
        var range = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = count };
        AccelerationStructureBuildRangeInfoKHR* ranges = &range;
        _card.Structures.CmdBuildAccelerationStructures(commands, 1, &build, &ranges);
    }

    private AccelerationStructureBuildGeometryInfoKHR Describe(AccelerationStructureGeometryKHR* geometry) => new()
    {
        SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
        Type = _type,
        Mode = BuildAccelerationStructureModeKHR.BuildKhr,
        Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
        GeometryCount = 1,
        PGeometries = geometry,
    };

    private AccelerationStructureGeometryKHR Geometry(ulong input)
    {
        var geometry = new AccelerationStructureGeometryKHR { SType = StructureType.AccelerationStructureGeometryKhr };
        var data = new DeviceOrHostAddressConstKHR { DeviceAddress = input };
        if (_type == AccelerationStructureTypeKHR.BottomLevelKhr)
        {
            geometry.GeometryType = GeometryTypeKHR.AabbsKhr;
            geometry.Geometry.Aabbs = new AccelerationStructureGeometryAabbsDataKHR { SType = StructureType.AccelerationStructureGeometryAabbsDataKhr, Data = data, Stride = (ulong)sizeof(BoxBounds) };
        }
        else
        {
            geometry.GeometryType = GeometryTypeKHR.InstancesKhr;
            geometry.Geometry.Instances = new AccelerationStructureGeometryInstancesDataKHR { SType = StructureType.AccelerationStructureGeometryInstancesDataKhr, Data = data };
        }

        return geometry;
    }

    /// <summary>Frees what only building needs, for a structure that is built once.</summary>
    internal void NeverBuildAgain()
    {
        _scratch?.Dispose();
        _scratch = null;
    }

    public void Dispose()
    {
        _card.Structures.DestroyAccelerationStructure(_card.Device, Handle, null);
        _storage.Dispose();
        NeverBuildAgain();
    }
}
