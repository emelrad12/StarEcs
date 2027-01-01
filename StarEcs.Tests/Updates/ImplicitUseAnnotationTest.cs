using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Updates;

[TestClass]
public sealed class ImplicitUseAnnotationTest
{
    private const string AnnotationName = "JetBrains.Annotations.MeansImplicitUseAttribute";

    [TestMethod]
    public void Manager_declares_fixed_constructor_use()
    {
        CustomAttributeData? annotation = typeof(Manager).GetCustomAttributesData().SingleOrDefault(attribute => attribute.AttributeType.FullName == "JetBrains.Annotations.UsedImplicitlyAttribute");
        Assert.IsNotNull(annotation);
        Assert.AreEqual("InstantiatedWithFixedConstructorSignature", Enum.GetName(annotation.ConstructorArguments[0].ArgumentType, annotation.ConstructorArguments[0].Value!));
    }

    [TestMethod]
    public void Update_marker_declares_implicit_method_use() => Assert.IsNotNull(FindAnnotation(typeof(UpdatesInAttribute)));

    [TestMethod]
    public void Stage_markers_declare_implicit_access()
    {
        foreach (Type marker in new[] { typeof(IsStageAttribute), typeof(IsStageThatUpdatesBeforeAttribute), typeof(IsStageThatUpdatesInAttribute), typeof(IsStageThatUpdatesAfterAttribute) })
        {
            AssertImplicitAccess(marker);
        }
    }

    [TestMethod]
    public void Schema_markers_declare_implicit_access()
    {
        foreach (Type marker in new[] { typeof(PartOfAttribute), typeof(QueryAttribute) })
        {
            AssertImplicitAccess(marker);
        }
    }

    [TestMethod]
    public void IArchetype_Annotation_DeclaresImplicitAccessForInheritors()
    {
        CustomAttributeData? annotation = typeof(IArchetype).GetCustomAttributesData()
            .SingleOrDefault(attribute => attribute.AttributeType.FullName == "JetBrains.Annotations.UsedImplicitlyAttribute");
        Assert.IsNotNull(annotation, "IArchetype lacks an implicit-use annotation.");
        Assert.AreEqual("Access", Enum.GetName(annotation.ConstructorArguments[0].ArgumentType, annotation.ConstructorArguments[0].Value!));
        Assert.AreEqual("WithInheritors", Enum.GetName(annotation.ConstructorArguments[1].ArgumentType, annotation.ConstructorArguments[1].Value!));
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
