using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>
/// That an archetype can include only one body group: any two share a component, and StarEcs rejects an archetype that reaches a component twice.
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

    private static IEnumerable<Type> ComponentsOf(Type group) =>
        group.GetCustomAttributes(typeof(WithComponentAttribute), false).Cast<WithComponentAttribute>().SelectMany(attribute => attribute.Components);
}
