using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Updates;

[TestClass]
public sealed class UpdateDeclarationsTest
{
    [TestMethod]
    public void Relation_attributes_are_repeatable_only_on_classes()
    {
        Type[] relationAttributes =
        [
            typeof(IsStageThatUpdatesBeforeAttribute),
            typeof(IsStageThatUpdatesInAttribute),
            typeof(IsStageThatUpdatesAfterAttribute),
        ];

        foreach (Type attributeType in relationAttributes)
        {
            var usage = attributeType.GetCustomAttribute<AttributeUsageAttribute>();
            Assert.IsNotNull(usage);
            Assert.AreEqual(AttributeTargets.Class, usage.ValidOn);
            Assert.IsTrue(usage.AllowMultiple);
        }

        var updatesInUsage = typeof(UpdatesInAttribute).GetCustomAttribute<AttributeUsageAttribute>();
        Assert.IsNotNull(updatesInUsage);
        Assert.AreEqual(AttributeTargets.Method, updatesInUsage.ValidOn);
        Assert.IsFalse(updatesInUsage.AllowMultiple);
    }
}
