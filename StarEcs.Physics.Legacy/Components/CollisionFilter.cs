namespace StarEcs.Physics.Legacy;

/// <summary>
/// Two filters interact unless either ignores one of the other's categories, so the default filter interacts with everything.
/// </summary>
public struct CollisionFilter
{
    public ulong Categories;
    public ulong IgnoreMask;

    public static bool CanInteract(CollisionFilter first, CollisionFilter second) =>
        (first.Categories & second.IgnoreMask) == 0 && (second.Categories & first.IgnoreMask) == 0;
}
