namespace StarEcs.Gpu;

/// <summary>Where a <see cref="GpuBuffer{T}"/> lies, which decides who gets at it fast.</summary>
public enum GpuMemory
{
    /// <summary>The computer's memory, for the processor to write and the card to read. The processor must not read it, which is very slow.</summary>
    Upload,

    /// <summary>The card's own memory, the fastest for shaders. The processor cannot get at it.</summary>
    Card,

    /// <summary>The computer's memory, for the card to write and the processor to read.</summary>
    Download,
}

/// <summary>A <see cref="GpuBuffer{T}"/> of any element type.</summary>
public abstract class GpuBuffer : GpuResource
{
    private protected GpuBuffer(Accelerator accelerator, ulong bytes, GpuMemory memory) : base(accelerator, GpuBinding.Buffer) => (Block, Memory) = (new CardMemory(Card, bytes, memory), memory);

    internal CardMemory Block { get; }

    public GpuMemory Memory { get; }

    private protected sealed override void Free() => Block.Dispose();
}

/// <summary>
/// An array of values that the card works on. A shader sees them as they lie in memory here, so its struct needs the same fields at the same offsets. HLSL lays
/// its structs out as C# does when it is compiled with <c>-fvk-use-dx-layout</c>; without that it leaves a gap after most <c>float3</c>s.
/// </summary>
public sealed class GpuBuffer<T> : GpuBuffer where T : unmanaged
{
    internal unsafe GpuBuffer(Accelerator accelerator, int count, GpuMemory memory) : base(accelerator, (ulong)count * (ulong)sizeof(T), memory) => Count = count;

    public int Count { get; }

    /// <summary>
    /// The values, for <see cref="GpuMemory.Upload"/> and <see cref="GpuMemory.Download"/> memory; <see cref="GpuMemory.Card"/> memory throws. What is written
    /// here before <see cref="GpuWork.Start"/> is what the card reads, and what the card wrote is here after <see cref="GpuWork.Wait"/>. In between, neither
    /// may touch what the other uses.
    /// </summary>
    public unsafe Span<T> Span
    {
        get
        {
            ThrowIfDisposed();
            if (Memory == GpuMemory.Card) throw new InvalidOperationException("The processor cannot get at Card memory. Copy it to a buffer in Download memory.");
            return new Span<T>(Block.Mapped, Count);
        }
    }
}
