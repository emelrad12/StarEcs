using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Updates;

[TestClass]
public sealed class ImplicitUseAnnotationTests
{
    private const string AnnotationName = "JetBrains.Annotations.MeansImplicitUseAttribute";

    [TestMethod]
    public void Manager_marker_declares_fixed_constructor_use()
    {
        CustomAttributeData? annotation = FindAnnotation(typeof(IsManagerAttribute));
        Assert.IsNotNull(annotation);
        Assert.AreEqual("InstantiatedWithFixedConstructorSignature", Enum.GetName(annotation.ConstructorArguments[0].ArgumentType, annotation.ConstructorArguments[0].Value!));
    }

    [TestMethod]
    public void Update_marker_declares_implicit_method_use() => Assert.IsNotNull(FindAnnotation(typeof(UpdatesInAttribute<>)));

    private static CustomAttributeData? FindAnnotation(Type type) =>
        type.GetCustomAttributesData().SingleOrDefault(attribute => attribute.AttributeType.FullName == AnnotationName);
}
