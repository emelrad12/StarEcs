using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace StarEcs.Gpu;

/// <summary>The lowest and highest corner of a box along the axes of its <see cref="BoxModel"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct BoxBounds(Vector3 Low, Vector3 High);

/// <summary>
/// Boxes that rays can meet. The card only finds which boxes a ray may touch; the shader then decides what is hit inside each, so a box can stand for any shape.
/// The card works in floats, so a box should be a little larger than its content.
/// </summary>
public sealed class BoxModel : GpuObject
{
    internal BoxModel(Accelerator accelerator, int boxes) : base(accelerator) =>
        (Boxes, Structure) = (boxes, new RayStructure(Card, AccelerationStructureTypeKHR.BottomLevelKhr, (uint)boxes));

    internal RayStructure Structure { get; }

    /// <summary>The number of boxes. A shader gets the number of the box it meets as <c>CandidatePrimitiveIndex</c>.</summary>
    public int Boxes { get; }

    /// <summary>What a shader that writes its own <see cref="RayInstance"/>s puts into them for this model.</summary>
    public ulong Address
    {
        get
        {
            ThrowIfDisposed();
            return Structure.Address;
        }
    }

    private protected override void Free() => Structure.Dispose();
}

/// <summary>
/// One placed <see cref="BoxModel"/>. A shader may write these itself. They are 64 bytes: the three rows of the matrix that turns and moves the model into the
/// scene, four floats each; the number in the low 24 bits and the mask in the high 8; 4 bytes that are zero; and the model's <see cref="BoxModel.Address"/>.
/// A default one places nothing.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct RayInstance
{
    /// <summary>The highest number that an instance can have.</summary>
    public const int MaxNumber = (1 << 24) - 1;

    private readonly Vector4 _x, _y, _z;
    private readonly uint _numberAndMask, _zero;
    private readonly ulong _model;

    /// <param name="number">What a shader gets as <c>CandidateInstanceID</c> when a ray meets this instance.</param>
    /// <param name="mask">A ray meets only instances whose mask shares a bit with its own.</param>
    public RayInstance(BoxModel model, Vector3 position, Quaternion rotation, int number = 0, byte mask = 0xFF)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentOutOfRangeException.ThrowIfNegative(number);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, MaxNumber);
        Matrix4x4 turn = Matrix4x4.CreateFromQuaternion(rotation);
        _x = new Vector4(turn.M11, turn.M21, turn.M31, position.X);
        _y = new Vector4(turn.M12, turn.M22, turn.M32, position.Y);
        _z = new Vector4(turn.M13, turn.M23, turn.M33, position.Z);
        _numberAndMask = (uint)number | (uint)mask << 24;
        _zero = 0;
        _model = model.Address;
    }
}

/// <summary>Many placed <see cref="BoxModel"/>s, which the rays of a shader search. It has to be built anew whenever one of them moves.</summary>
public sealed class RayScene : GpuResource
{
    /// <summary>The most models that any scene can have room for. Every card can do this.</summary>
    public const int MaxCapacity = (1 << 24) - 1;

    internal RayScene(Accelerator accelerator, int capacity) : base(accelerator, GpuBinding.Scene) =>
        (Capacity, Structure) = (capacity, new RayStructure(Card, AccelerationStructureTypeKHR.TopLevelKhr, (uint)capacity));

    internal RayStructure Structure { get; }

    /// <summary>Whether a list of steps builds it. Until then there is nothing in it that a shader could search.</summary>
    internal bool IsBuilt { get; set; }

    /// <summary>The most models that it can hold.</summary>
    public int Capacity { get; }

    private protected override void Free() => Structure.Dispose();
}
