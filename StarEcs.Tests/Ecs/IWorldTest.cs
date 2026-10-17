using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

[TestClass]
public class IWorldTest
{
    private const BindingFlags DeclaredMembers = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    [TestMethod]
    public void WorldTypeParameters_InStarEcs_AreConstrainedToStructAndIWorld()
    {
        Type[] parameters = ReadWorldTypeParameters(typeof(IWorld).Assembly);

        Assert.IsNotEmpty(parameters);
        foreach (var parameter in parameters)
        {
            var owner = parameter.DeclaringMethod is { } method ? method.DeclaringType!.FullName + "." + method.Name : parameter.DeclaringType!.FullName;
            Assert.IsTrue(parameter.GenericParameterAttributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint), $"TWorld on {owner} is not constrained to struct.");
            CollectionAssert.AreEqual(new[] { typeof(IWorld) }, parameter.GetGenericParameterConstraints().Where(static type => type != typeof(ValueType)).ToArray(),
                $"TWorld on {owner} must have IWorld as its only type constraint.");
        }
    }

    private static Type[] ReadWorldTypeParameters(Assembly assembly) =>
    [
        .. assembly.GetTypes().SelectMany(static type => type.GetMethods(DeclaredMembers).SelectMany(static method => method.GetGenericArguments()).Concat(type.GetGenericArguments()))
            .Where(static argument => argument.IsGenericParameter && argument.Name == "TWorld"),
    ];
}
