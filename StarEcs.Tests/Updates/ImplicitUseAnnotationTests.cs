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

    [TestMethod]
    public void Stage_markers_declare_implicit_access()
    {
        foreach (Type marker in new[] { typeof(IsStageAttribute), typeof(IsStageThatUpdatesBeforeAttribute<>), typeof(IsStageThatUpdatesInAttribute<>), typeof(IsStageThatUpdatesAfterAttribute<>) })
        {
            AssertImplicitAccess(marker);
        }
    }

    [TestMethod]
    public void Schema_markers_declare_implicit_access()
    {
        foreach (Type marker in new[] { typeof(ArchetypeAttribute), typeof(ComponentOfAttribute<>), typeof(QueryAttribute<>) })
        {
            AssertImplicitAccess(marker);
        }
    }

    private static void AssertImplicitAccess(Type marker)
    {
        CustomAttributeData? annotation = FindAnnotation(marker);
        Assert.IsNotNull(annotation, $"{marker.Name} lacks an implicit-use annotation.");
        Assert.AreEqual("Access", Enum.GetName(annotation.ConstructorArguments[0].ArgumentType, annotation.ConstructorArguments[0].Value!));
    }

    private static CustomAttributeData? FindAnnotation(Type type) =>
        type.GetCustomAttributesData().SingleOrDefault(attribute => attribute.AttributeType.FullName == AnnotationName);
}
