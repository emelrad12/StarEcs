namespace StarEcs;

/// <summary>
/// Guards one world while its destructors, spawn hooks or a replay run: a direct reserve, commit, destroy or replay in that world, and its disposal, throw
/// until they return. Structural changes are already synchronized per world by the caller, so the flag needs no lock. Other worlds are unaffected.
/// </summary>
internal static class WorldGuard<TWorld> where TWorld : struct, IWorld
{
    private static bool _entered;

    /// <summary>Raises the guard and returns whether it was already up, for <see cref="Restore"/>.</summary>
    internal static bool Enter()
    {
        var wasEntered = _entered;
        _entered = true;
        return wasEntered;
    }

    internal static void Exit() => _entered = false;

    /// <summary>Ends a step that may run inside a guarded operation: lifts the guard only if the matching <see cref="Enter"/> raised it.</summary>
    internal static void Restore(bool wasEntered) => _entered = wasEntered;

    internal static void ThrowIfEntered()
    {
        if (_entered)
        {
            throw new InvalidOperationException(
                $"A destructor or spawn hook cannot spawn, commit, destroy or replay directly in world {typeof(TWorld)}, or dispose it. Queue destroys through its " +
                "DestroyContext, or record into a mutation buffer.");
        }
    }
}
