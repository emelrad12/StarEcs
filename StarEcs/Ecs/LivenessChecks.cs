using System.Runtime.CompilerServices;

namespace StarEcs;

/// <summary>
/// The runtime check behind the liveness that the analyzer proves, for tests. The analyzer trusts what <see cref="AliveAttribute"/> states, and it does not see
/// every way in which an entity can be destroyed. A program that turns on the <see cref="SwitchName"/> runtime option checks each access through a handle and
/// throws <see cref="InvalidEntityException"/> for an entity that is gone, instead of reaching whatever took its slot.
/// </summary>
internal static class LivenessChecks
{
    /// <summary>The runtime option that turns the checks on, which a project sets with a <c>RuntimeHostConfigurationOption</c> item. It is off by default.</summary>
    internal const string SwitchName = "StarEcs.LivenessChecks";

    /// <summary>Whether each access is checked. A static readonly value, so the handles compile without the check while it is off.</summary>
    internal static readonly bool IsEnabled = AppContext.TryGetSwitch(SwitchName, out var isEnabled) && isEnabled;

    /// <summary>Throws unless the entity is alive, or its slot is reserved for it by a spawn that is not committed yet.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ThrowIfDead<TWorld>(int archetypeId, int slot, uint generation) where TWorld : struct, IWorld
    {
        EntityHandle.ThrowIfNone(generation);
        WorldState<TWorld>.ThrowIfInactive();
        var storage = WorldState<TWorld>.GetStorage(archetypeId);
        if (!storage.IsAlive(slot, generation) && !storage.IsReserved(slot, generation)) throw new InvalidEntityException();
    }
}
