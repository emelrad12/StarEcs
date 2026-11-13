using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// Worlds are discovered with the archetypes at <see cref="global::StarEcs.Ecs.Initialize(EcsSettings)"/> and get dense runtime ids (unified entity handles
/// spec U7, P5). A world outside the schema satisfies the <see cref="IWorld"/> constraint but cannot be created, so it is reached by reflection, as
/// <see cref="ArchetypeIdTest"/> reaches a stray archetype.
/// </summary>
[TestClass]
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
            CollectionAssert.AreEqual(Enumerable.Range(0, worlds.Length).ToArray(), ids);
        }

        [TestMethod]
        public void CreateWorld_WorldOutsideTheSchema_ThrowsNamingIt()
        {
            MethodInfo create = typeof(global::StarEcs.Ecs).GetMethod(nameof(global::StarEcs.Ecs.CreateWorld))!.MakeGenericMethod(Stray);

            var failure = Assert.ThrowsExactly<TargetInvocationException>(() => ((IDisposable)create.Invoke(null, null)!).Dispose());
            Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
            StringAssert.Contains(failure.InnerException!.Message, "Stray");
            StringAssert.Contains(failure.InnerException.Message, "not in the StarEcs schema");
        }

        private readonly struct IdWorld : IWorld;
    }
}
