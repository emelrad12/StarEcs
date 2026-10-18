namespace StarEcs.Generators.Tests;

/// <summary>Sources shared by the generator and analyzer tests.</summary>
internal static class TestSources
{
    /// <summary>
    /// A query with an invalid shape (SECS006), a query whose archetype lacks its component (SECS008) and a <c>Get</c> whose archetype lacks the component
    /// (SECS005).
    /// </summary>
    internal const string InvalidDeclarations = """
        using StarEcs;
        namespace Game;
        [Component] public struct Position;
        [Component] public struct Fuel;
        [WithComponent(typeof(Position))] public struct Ship : IArchetype;
        public static partial class QuerySystem
        {
            [Query(typeof(Ship))] private static int Count<TWorld>() where TWorld : struct, IWorld => 0;
            [Query(typeof(Ship))] private static void Refuel<TWorld>(ref Fuel fuel) where TWorld : struct, IWorld { }
            public static ref Fuel Read<TWorld>(ref Entity<TWorld, Ship> ship) where TWorld : struct, IWorld => ref ship.Get<Fuel>();
        }
        """;
}
