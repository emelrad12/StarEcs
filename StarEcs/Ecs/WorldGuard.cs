namespace StarEcs;

/// <summary>
/// Guards one world while its destructors, spawn hooks or a replay run: a direct reserve, commit, destroy or replay in that world, and its disposal, throw
/// until they return. Structural changes are already synchronized per world by the caller, so the flag needs no lock. Other worlds are unaffected.
/// </summary>
internal static class WorldGuard<TWorld> where TWorld : struct, IWorld
{
    private static bool _entered;

    internal static bool IsEntered => _entered;

    internal static void Enter() => _entered = true;

    internal static void Exit() => _entered = false;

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
