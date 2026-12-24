using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Worlds are discovered with the archetypes at <see cref="global::StarEcs.Ecs.Initialize(EcsSettings)"/> and get dense runtime ids. A world outside the
/// schema satisfies the <see cref="IWorld"/> constraint but cannot be created, so it is reached by reflection, as
/// <see cref="ArchetypeIdTest"/> reaches a stray archetype.
/// </summary>
public class WorldIdTest
{
    private static readonly Type Stray = SchemaAssemblies.Load("public struct Stray : IWorld;")[0].GetType("Stray", throwOnError: true)!;

    [TestClass]
    public class Get
    {
        [TestMethod]
        public void Get_WorldInTheSchema_ReturnsItsRuntimeId() =>
            Assert.AreEqual(ProgramState.Schema.Worlds.Single(world => world.Type == typeof(IdWorld)).Id, WorldId<IdWorld>.Get());

        [TestMethod]
        public void Get_EveryWorldOfTheListedAssemblies_GivesDenseIdsInOrdinalFullNameOrder()
        {
            Type[] worlds = [.. TypeHelper.GetAllTypesAssignableToIn<IWorld>(ProgramState.Assemblies).OrderBy(static world => world.FullName, StringComparer.Ordinal)];

            int[] ids = [.. worlds.Select(static world => (int)typeof(WorldId<>).MakeGenericType(world).GetMethod(nameof(WorldId<IdWorld>.Get), BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null)!)];

            Assert.IsNotEmpty(worlds);
            Assert.AreSequenceEqual(Enumerable.Range(0, worlds.Length).ToArray(), ids);
        }

        [TestMethod]
        public void CreateWorld_WorldOutsideTheSchema_ThrowsNamingIt()
        {
            MethodInfo create = typeof(global::StarEcs.Ecs).GetMethod(nameof(global::StarEcs.Ecs.CreateWorld))!.MakeGenericMethod(Stray);

            var failure = Assert.ThrowsExactly<TargetInvocationException>(() => ((IDisposable)create.Invoke(null, null)!).Dispose());
            Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
            Assert.Contains("Stray", failure.InnerException!.Message);
            Assert.Contains("not in the StarEcs schema", failure.InnerException.Message);
        }

        private readonly struct IdWorld : IWorld;
    }
}
