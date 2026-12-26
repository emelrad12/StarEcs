namespace StarEcs.Gpu;

/// <summary>
/// Something made by an <see cref="Accelerator"/>. Disposing it frees it. That must not happen while a <see cref="GpuWork"/> that uses it has steps to do. Whatever is not
/// disposed is freed when StarEcs is.
/// </summary>
public abstract class GpuObject : IDisposable
{
    private readonly Accelerator _accelerator;
    private volatile bool _disposed;

    private protected GpuObject(Accelerator accelerator)
    {
        accelerator.ThrowIfClosed();
        _accelerator = accelerator;
    }

    private protected VulkanCard Card => _accelerator.Card;

    /// <summary>Frees this. Disposing it again does nothing.</summary>
    public void Dispose()
    {
        if (!_accelerator.Forget(this)) return;
        _disposed = true;
        Free();
        GC.SuppressFinalize(this);
    }

    private protected abstract void Free();

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

/// <summary>Something that a shader can bind: a <see cref="GpuBuffer{T}"/> or a <see cref="RayScene"/>.</summary>
public abstract class GpuResource : GpuObject
{
    private protected GpuResource(Accelerator accelerator, GpuBinding binding) : base(accelerator) => Binding = binding;

    /// <summary>As what a shader binds it.</summary>
    public GpuBinding Binding { get; }
}

/// <summary>The kinds of things a shader binds.</summary>
public enum GpuBinding
{
    /// <summary>A <see cref="GpuBuffer{T}"/>, in HLSL a <c>StructuredBuffer</c> or <c>RWStructuredBuffer</c>.</summary>
    Buffer,

    /// <summary>A <see cref="RayScene"/>, in HLSL a <c>RaytracingAccelerationStructure</c>.</summary>
    Scene,
}
