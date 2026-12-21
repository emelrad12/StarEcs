using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

/// <summary>
/// An archetype outside the schema satisfies the <see cref="IArchetype"/> constraint, but no world has storage for it, so every operation that resolves its
/// runtime id throws (D30). The archetype comes from an assembly the test host does not list, so the generic APIs are reached by reflection.
/// </summary>
[TestClass]
public class ArchetypeIdTest
{
    private static readonly Type Stray = SchemaAssemblies.Load("public struct Stray : IArchetype;")[0].GetType("Stray", throwOnError: true)!;

    [TestClass]
    public class Get
    {
        [TestMethod]
        public void Get_ArchetypeInTheSchema_ReturnsItsRuntimeId() =>
            Assert.AreEqual(ProgramState.Schema.GetId(typeof(Storage.StorageArchetype)), ArchetypeId<Storage.StorageArchetype>.Get());

        [TestMethod]
        public void Spawn_ArchetypeOutsideTheSchema_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SpawnWorld>();

            AssertOutsideSchema(() => InvokeHelper(nameof(SpawnAndCommit), [typeof(SpawnWorld), Stray]));
        }

        [TestMethod]
        public void Destroy_ArchetypeOutsideTheSchema_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DestroyWorld>();

            AssertOutsideSchema(() => InvokeEcs(nameof(global::StarEcs.Ecs.Destroy), [typeof(Entity<,>).MakeGenericType(typeof(DestroyWorld), Stray)], DefaultEntity(typeof(DestroyWorld))));
        }

        [TestMethod]
        public void SpawnBuffered_ArchetypeOutsideTheSchema_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<SpawnBufferedWorld>();

            AssertOutsideSchema(() => InvokeHelper(nameof(SpawnBufferedAndCommit), [typeof(SpawnBufferedWorld), Stray]));
        }

        [TestMethod]
        public void DestroyBuffered_ArchetypeOutsideTheSchema_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<DestroyBufferedWorld>();

            AssertOutsideSchema(() => InvokeEcs(nameof(global::StarEcs.Ecs.DestroyBuffered), [typeof(Entity<,>).MakeGenericType(typeof(DestroyBufferedWorld), Stray)], DefaultEntity(typeof(DestroyBufferedWorld))));
        }

        [TestMethod]
        public void IsAlive_ArchetypeOutsideTheSchema_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<IsAliveWorld>();
            object entity = DefaultEntity(typeof(IsAliveWorld));

            AssertOutsideSchema(() => entity.GetType().GetProperty(nameof(Entity<IsAliveWorld, Storage.StorageArchetype>.IsAlive))!.GetValue(entity));
        }

        [TestMethod]
        public void ValidateWorld_ArchetypeOutsideTheSchema_ThrowsNamingIt()
        {
            using var world = global::StarEcs.Ecs.CreateWorld<QueryWorld>();
            MethodInfo validate = typeof(global::StarEcs.GeneratedQuery).GetMethod(nameof(global::StarEcs.GeneratedQuery.ValidateWorld))!.MakeGenericMethod(typeof(QueryWorld), Stray);

            AssertOutsideSchema(() => validate.Invoke(null, null));
        }

        private readonly struct SpawnWorld : IWorld;

        private readonly struct DestroyWorld : IWorld;

        private readonly struct SpawnBufferedWorld : IWorld;

        private readonly struct DestroyBufferedWorld : IWorld;

        private readonly struct IsAliveWorld : IWorld;

        private readonly struct QueryWorld : IWorld;
    }

    private static object DefaultEntity(Type world) => Activator.CreateInstance(typeof(Entity<,>).MakeGenericType(world, Stray))!;

    // Reflection cannot invoke a method that returns a ref struct, so the spawns are reached through these generic helpers.
    private static void SpawnAndCommit<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        global::StarEcs.Ecs.Spawn<TWorld, TArchetype>().Commit();

    private static void SpawnBufferedAndCommit<TWorld, TArchetype>() where TWorld : struct, IWorld where TArchetype : struct, IArchetype =>
        global::StarEcs.Ecs.SpawnBuffered<TWorld, TArchetype>().Commit();

    private static void InvokeHelper(string name, Type[] typeArguments) =>
        typeof(ArchetypeIdTest).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(typeArguments).Invoke(null, null);

    /// <summary>Invokes the overload of the named <see cref="global::StarEcs.Ecs"/> method that has one type parameter per <paramref name="typeArguments"/> entry and takes <paramref name="arguments"/>.</summary>
    private static void InvokeEcs(string name, Type[] typeArguments, params object[] arguments)
    {
        MethodInfo method = typeof(global::StarEcs.Ecs).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(candidate => candidate.Name == name && candidate.GetGenericArguments().Length == typeArguments.Length && candidate.GetParameters().Length == arguments.Length &&
                candidate.GetParameters().All(parameter => !parameter.IsOut));
        method.MakeGenericMethod(typeArguments).Invoke(null, arguments);
    }

    private static void AssertOutsideSchema(Action operation)
    {
        var failure = Assert.ThrowsExactly<TargetInvocationException>(operation);
        Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
        StringAssert.Contains(failure.InnerException!.Message, "Stray");
        StringAssert.Contains(failure.InnerException.Message, "not in the StarEcs schema");
    }
}
