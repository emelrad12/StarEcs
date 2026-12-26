using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace StarEcs.Gpu;

/// <summary>The Vulkan device behind an <see cref="Accelerator"/>, with the one queue that all its work goes to.</summary>
internal sealed unsafe class VulkanCard : IDisposable
{
    private static readonly string[] Extensions =
        [KhrAccelerationStructure.ExtensionName, "VK_KHR_ray_query", KhrDeferredHostOperations.ExtensionName, KhrPushDescriptor.ExtensionName];

    internal readonly Vk Api;
    internal readonly Device Device;
    internal readonly string Name;

    /// <summary>The queue family that every command pool is made for.</summary>
    internal readonly uint Family;

    internal readonly KhrAccelerationStructure Structures;
    internal readonly KhrPushDescriptor Descriptors;

    /// <summary>What the address of the memory that a structure is built in must be a multiple of.</summary>
    internal readonly uint ScratchAlignment;

    private readonly Instance _instance;
    private readonly Queue _queue;
    private readonly Lock _submitting = new();
    private readonly PhysicalDeviceMemoryProperties _memory;

    private VulkanCard(Vk api, Instance instance, PhysicalDevice card)
    {
        (Api, _instance) = (api, instance);
        var structureLimits = new PhysicalDeviceAccelerationStructurePropertiesKHR { SType = StructureType.PhysicalDeviceAccelerationStructurePropertiesKhr };
        var about = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &structureLimits };
        api.GetPhysicalDeviceProperties2(card, &about);
        Name = SilkMarshal.PtrToString((nint)about.Properties.DeviceName)!;
        ScratchAlignment = structureLimits.MinAccelerationStructureScratchOffsetAlignment;
        api.GetPhysicalDeviceMemoryProperties(card, out _memory);

        // A queue that only computes runs beside the one that draws, so the work here does not wait for a picture and does not hold one up.
        QueueFamilyProperties[] families = FamiliesOf(api, card);
        int alone = Array.FindIndex(families, family => (family.QueueFlags & (QueueFlags.ComputeBit | QueueFlags.GraphicsBit)) == QueueFlags.ComputeBit);
        Family = (uint)(alone >= 0 ? alone : Array.FindIndex(families, CanCompute));

        float priority = 1;
        var queue = new DeviceQueueCreateInfo { SType = StructureType.DeviceQueueCreateInfo, QueueFamilyIndex = Family, QueueCount = 1, PQueuePriorities = &priority };
        var rays = new PhysicalDeviceRayQueryFeaturesKHR { SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr, RayQuery = true };
        var structures = new PhysicalDeviceAccelerationStructureFeaturesKHR { SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr, PNext = &rays, AccelerationStructure = true };
        var addresses = new PhysicalDeviceVulkan12Features { SType = StructureType.PhysicalDeviceVulkan12Features, PNext = &structures, BufferDeviceAddress = true, ScalarBlockLayout = true };
        nint extensions = SilkMarshal.StringArrayToPtr(Extensions);
        var create = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo,
            PNext = &addresses,
            QueueCreateInfoCount = 1,
            PQueueCreateInfos = &queue,
            EnabledExtensionCount = (uint)Extensions.Length,
            PpEnabledExtensionNames = (byte**)extensions,
        };
        Check(api.CreateDevice(card, &create, null, out Device), "open");
        SilkMarshal.Free(extensions);
        api.GetDeviceQueue(Device, Family, 0, out _queue);
        Structures = Extension<KhrAccelerationStructure>();
        Descriptors = Extension<KhrPushDescriptor>();
    }

    /// <summary>Opens the best card of the machine, or returns null when it has none that traces rays, or no Vulkan.</summary>
    internal static VulkanCard? Open()
    {
        Vk api;
        try { api = Vk.GetApi(); }
        catch (FileNotFoundException) { return null; }

        var application = new ApplicationInfo { SType = StructureType.ApplicationInfo, ApiVersion = Vk.Version12 };
        var create = new InstanceCreateInfo { SType = StructureType.InstanceCreateInfo, PApplicationInfo = &application };
        Result created = api.CreateInstance(&create, null, out Instance instance);
        // How Vulkan says that no driver is installed.
        if (created == Result.ErrorIncompatibleDriver)
        {
            api.Dispose();
            return null;
        }

        Check(created, "start Vulkan");
        uint count = 0;
        Check(api.EnumeratePhysicalDevices(instance, &count, null), "list the cards");
        var cards = new PhysicalDevice[count];
        fixed (PhysicalDevice* first = cards) Check(api.EnumeratePhysicalDevices(instance, &count, first), "list the cards");
        int best = CardChoice.Best(Array.ConvertAll(cards, card => FactsOf(api, card)));
        if (best >= 0) return new VulkanCard(api, instance, cards[best]);

        api.DestroyInstance(instance, null);
        api.Dispose();
        return null;
    }

    private static CardFacts FactsOf(Vk api, PhysicalDevice card)
    {
        api.GetPhysicalDeviceProperties(card, out PhysicalDeviceProperties about);
        uint count = 0;
        Check(api.EnumerateDeviceExtensionProperties(card, (byte*)null, &count, null), "list what a card can do");
        var extensions = new ExtensionProperties[count];
        fixed (ExtensionProperties* first = extensions) Check(api.EnumerateDeviceExtensionProperties(card, (byte*)null, &count, first), "list what a card can do");
        HashSet<string> names = [];
        foreach (ExtensionProperties extension in extensions) names.Add(SilkMarshal.PtrToString((nint)extension.ExtensionName)!);

        api.GetPhysicalDeviceMemoryProperties(card, out PhysicalDeviceMemoryProperties memory);
        ulong own = 0;
        for (int heap = 0; heap < memory.MemoryHeapCount; heap++)
            if ((memory.MemoryHeaps[heap].Flags & MemoryHeapFlags.DeviceLocalBit) != 0) own += memory.MemoryHeaps[heap].Size;

        // A driver may offer the processor itself as a card, which would be slower than not using one.
        bool usable = about.DeviceType != PhysicalDeviceType.Cpu && about.ApiVersion >= Vk.Version12 && Extensions.All(names.Contains) && Array.Exists(FamiliesOf(api, card), CanCompute)
            && LaysBuffersOutAsWeDo(api, card);
        return new CardFacts(usable, about.DeviceType == PhysicalDeviceType.DiscreteGpu, own);
    }

    /// <summary>Whether shaders can read structs that have no padding, as those of C# do.</summary>
    private static bool LaysBuffersOutAsWeDo(Vk api, PhysicalDevice card)
    {
        var features = new PhysicalDeviceVulkan12Features { SType = StructureType.PhysicalDeviceVulkan12Features };
        var all = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &features };
        api.GetPhysicalDeviceFeatures2(card, &all);
        return features.ScalarBlockLayout;
    }

    private static QueueFamilyProperties[] FamiliesOf(Vk api, PhysicalDevice card)
    {
        uint count = 0;
        api.GetPhysicalDeviceQueueFamilyProperties(card, &count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* first = families) api.GetPhysicalDeviceQueueFamilyProperties(card, &count, first);
        return families;
    }

    private static bool CanCompute(QueueFamilyProperties family) => (family.QueueFlags & QueueFlags.ComputeBit) != 0;

    private T Extension<T>() where T : NativeExtension<Vk> =>
        Api.TryGetDeviceExtension(_instance, Device, out T extension) ? extension : throw new InvalidOperationException($"The graphics card has {typeof(T).Name} but did not load it.");

    /// <summary>Throws when the card or its driver refused or failed to do <paramref name="what"/>.</summary>
    internal static void Check(Result result, string what)
    {
        if (result != Result.Success) throw new InvalidOperationException($"The graphics card failed to {what}: {result}.");
    }

    /// <summary>The first kind of memory out of <paramref name="allowed"/>, a bit each, that has every <paramref name="wanted"/> property.</summary>
    internal uint MemoryType(uint allowed, MemoryPropertyFlags wanted)
    {
        for (int index = 0; index < _memory.MemoryTypeCount; index++)
            if ((allowed & (1u << index)) != 0 && (_memory.MemoryTypes[index].PropertyFlags & wanted) == wanted) return (uint)index;
        throw new InvalidOperationException($"The graphics card has no memory that is {wanted}.");
    }

    /// <summary>Sends commands to the card, which sets <paramref name="done"/> once they are done. Any thread may call this.</summary>
    internal void Submit(CommandBuffer commands, Fence done)
    {
        var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &commands };
        lock (_submitting) Check(Api.QueueSubmit(_queue, 1, &submit, done), "start work");
    }

    internal void WaitUntilIdle() => Check(Api.DeviceWaitIdle(Device), "finish its work");

    public void Dispose()
    {
        Structures.Dispose();
        Descriptors.Dispose();
        Api.DestroyDevice(Device, null);
        Api.DestroyInstance(_instance, null);
        Api.Dispose();
    }
}
