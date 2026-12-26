using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// What an archetype gets from its body group, and that it can include only one: any two share a component, and StarEcs rejects an archetype that reaches a
/// component twice.
/// </summary>
[TestClass]
public class BodyGroupsTest
{
    [TestMethod]
    [DataRow(typeof(RigidBody), typeof(Particle))]
    [DataRow(typeof(RigidBody), typeof(ImmovableBody))]
    [DataRow(typeof(Particle), typeof(ImmovableBody))]
    public void BodyGroups_AnyTwo_ShareAComponent(Type first, Type second) =>
        Assert.IsNotEmpty(ComponentsOf(first).Intersect(ComponentsOf(second)), $"An archetype could include both {first.Name} and {second.Name}.");

    [TestMethod]
    [DataRow(typeof(TestShip), typeof(WrenchComponent))]
    [DataRow(typeof(TestCrate), typeof(TestCargo))]
    [DataRow(typeof(TestRock), typeof(ShapeComponent))]
    [DataRow(typeof(TestBullet), typeof(ParticleComponent))]
    [DataRow(typeof(TestShip), typeof(ShapeComponent))]
    [DataRow(typeof(TestShip), typeof(CollisionFilterComponent))]
    [DataRow(typeof(TestRock), typeof(CollisionFilterComponent))]
    [DataRow(typeof(TestBullet), typeof(CollisionFilterComponent))]
    public void GetComponents_ArchetypeWithItsGroups_HasTheGroupsComponents(Type archetype, Type component) =>
        Assert.Contains(component, Ecs.GetComponents(archetype).ToArray());

    [TestMethod]
    [DataRow(typeof(TestDrifter))]
    [DataRow(typeof(TestSpark))]
    public void GetComponents_BodyWithoutACollider_HasNothingToCollideWith(Type archetype)
    {
        Type[] components = [.. Ecs.GetComponents(archetype)];

        Assert.DoesNotContain(typeof(ShapeComponent), components);
        Assert.DoesNotContain(typeof(CollisionFilterComponent), components);
        Assert.DoesNotContain(typeof(Interceptor), Ecs.GetTags(archetype).ToArray());
    }

    [TestMethod]
    [DataRow(typeof(TestShip), DisplayName = "with a collider")]
    [DataRow(typeof(TestDrifter), DisplayName = "without one")]
    public void GetTags_RigidBody_CanBeHeld(Type archetype) => Assert.Contains(typeof(Held), Ecs.GetTags(archetype).ToArray());

    [TestMethod]
    [DataRow(typeof(TestRock), DisplayName = "an immovable body")]
    [DataRow(typeof(TestBullet), DisplayName = "a particle")]
    public void GetTags_AnyOtherBody_CannotBeHeld(Type archetype) => Assert.DoesNotContain(typeof(Held), Ecs.GetTags(archetype).ToArray());

    private static IEnumerable<Type> ComponentsOf(Type group) =>
        group.GetCustomAttributes(typeof(WithComponentAttribute), false).Cast<WithComponentAttribute>().SelectMany(attribute => attribute.Components);
}
