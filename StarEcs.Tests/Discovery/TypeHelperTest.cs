using System.Reflection;
using System.Runtime.Loader;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Discovery;

public class TypeHelperTest
{
    private static readonly Assembly[] TestAssembly = [typeof(TypeHelperTest).Assembly];

    [TestClass]
    public class GetAllTypes
    {
        [TestMethod]
        public void GetAllTypes_Assemblies_ReturnsTheTypesOfEachAndNoOthers()
        {
            List<Type> types = TypeHelper.GetAllTypes([typeof(TypeHelperTest).Assembly, typeof(TypeHelper).Assembly]);

            Assert.Contains(typeof(Square), types);
            Assert.Contains(typeof(TypeHelper), types);
            Assert.DoesNotContain(type => type.Assembly != typeof(TypeHelperTest).Assembly && type.Assembly != typeof(TypeHelper).Assembly, types);
        }
    }

    [TestClass]
    public class GetAllTypesWithAttribute
    {
        [TestMethod]
        public void GetAllTypesWithAttribute_MarkedTypes_ReturnsEveryMarkedTypeIncludingRepeatedDerivedAndInheritedMarks()
        {
            List<Type> types = TypeHelper.GetAllTypesWithAttribute<MarkAttribute>(TestAssembly);

            Assert.AreSequenceEqual(new[] { typeof(MarkedClass), typeof(MarkedStruct), typeof(TwiceMarked), typeof(DerivedMarked), typeof(MarkedBase), typeof(InheritsMark) }, types,
                SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void GetAllTypesWithAttribute_UnloadableAssembly_ThrowsNamingTheAssembly()
        {
            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => TypeHelper.GetAllTypesWithAttribute<MarkAttribute>([new UnloadableAssembly()]));

            Assert.Contains(UnloadableAssembly.Name, failure.Message);
        }

        [TestMethod]
        public void GetAllTypesWithAttribute_StarEcsNotInitialized_Throws()
        {
            // A fresh load of StarEcs has its own, never-initialized program state.
            var context = new AssemblyLoadContext(nameof(TypeHelperTest), isCollectible: true);
            try
            {
                Type helper = context.LoadFromAssemblyPath(typeof(TypeHelper).Assembly.Location).GetType(typeof(TypeHelper).FullName!, throwOnError: true)!;
                MethodInfo scan = helper.GetMethod(nameof(TypeHelper.GetAllTypesWithAttribute), Type.EmptyTypes)!.MakeGenericMethod(typeof(ObsoleteAttribute));

                var failure = Assert.ThrowsExactly<TargetInvocationException>(() => scan.Invoke(null, null));
                Assert.IsInstanceOfType<InvalidOperationException>(failure.InnerException);
            }
            finally
            {
                context.Unload();
            }
        }
    }

    [TestClass]
    public class GetAllTypesImplementing
    {
        [TestMethod]
        public void GetAllTypesImplementing_Implementers_ReturnsClassesAndStructsButNotAbstractTypes()
        {
            List<Type> types = TypeHelper.GetAllTypesImplementing<IShape>(TestAssembly);

            Assert.AreSequenceEqual(new[] { typeof(Square), typeof(Dot) }, types, SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void GetAllTypesImplementing_AssemblyWithOpenGenericClass_ExcludesUninstantiableOpenGenericType()
        {
            List<IDummyPlugin> instances = TypeHelper.InstantiateAllTypes<IDummyPlugin>(TypeHelper.GetAllTypesImplementing<IDummyPlugin>([typeof(TypeHelperTest).Assembly]));

            Assert.IsEmpty(instances);
        }
    }

    [TestClass]
    public class GetFirstGenericArgument
    {
        [TestMethod]
        [DataRow(typeof(IntBox), typeof(int), DisplayName = "generic base type")]
        [DataRow(typeof(Box<char>), typeof(char), DisplayName = "generic type itself")]
        [DataRow(typeof(SingleGenericInterface), typeof(long), DisplayName = "only generic interface")]
        public void GetFirstGenericArgument_UnambiguousType_ReturnsTheArgument(Type type, Type expected) => Assert.AreEqual(expected, TypeHelper.GetFirstGenericArgument(type));

        [TestMethod]
        [DataRow(typeof(Square), DisplayName = "no generic argument")]
        [DataRow(typeof(TwoGenericInterfaces), DisplayName = "several generic interfaces")]
        public void GetFirstGenericArgument_NoUnambiguousArgument_ThrowsNamingTheType(Type type)
        {
            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => TypeHelper.GetFirstGenericArgument(type));

            Assert.Contains(type.Name, failure.Message);
        }
    }

    [TestClass]
    public class InstantiateAllTypes
    {
        [TestMethod]
        public void InstantiateAllTypes_Classes_ReturnsOneInstanceEachInListOrder()
        {
            List<IWidget> widgets = TypeHelper.InstantiateAllTypes<IWidget>([typeof(SecondWidget), typeof(FirstWidget)]);

            Assert.AreSequenceEqual(new[] { typeof(SecondWidget), typeof(FirstWidget) }, widgets.Select(widget => widget.GetType()).ToArray());
        }

        [TestMethod]
        public void InstantiateAllTypes_Arguments_PassesThemToEachConstructor()
        {
            List<LabelledWidget> widgets = TypeHelper.InstantiateAllTypes<LabelledWidget>([typeof(LabelledWidget)], "label");

            Assert.AreEqual("label", widgets.Single().Label);
        }

        [TestMethod]
        public void InstantiateAllTypes_Struct_ThrowsNamingIt()
        {
            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => TypeHelper.InstantiateAllTypes<IShape>([typeof(Square), typeof(Dot)]));

            Assert.Contains(nameof(Dot), failure.Message);
        }

        [TestMethod]
        public void InstantiateAllTypes_TypeNotImplementingTarget_ThrowsNamingIt()
        {
            var failure = Assert.ThrowsExactly<InvalidOperationException>(() => TypeHelper.InstantiateAllTypes<IWidget>([typeof(Square)]));

            Assert.Contains(nameof(Square), failure.Message);
        }
    }

    [TestClass]
    public class InstantiateAllTypesAndGiveIds
    {
        [TestMethod]
        public void InstantiateAllTypesAndGiveIds_Implementers_NumbersThemByPosition()
        {
            List<INumbered> numbered = TypeHelper.InstantiateAllTypesAndGiveIdsIn<INumbered>(TestAssembly, null);

            Assert.HasCount(2, numbered);
            Assert.AreSequenceEqual([0, 1], numbered.Select(instance => instance.Id).ToArray());
        }

        [TestMethod]
        public void InstantiateAllTypesAndGiveIds_StructImplementer_Throws()
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => TypeHelper.InstantiateAllTypesAndGiveIdsIn<IStructNumbered>(TestAssembly, null));
        }
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = true, Inherited = true)]
    private class MarkAttribute : Attribute;

    private sealed class DerivedMarkAttribute : MarkAttribute;

    [Mark] private sealed class MarkedClass;

    [Mark] private struct MarkedStruct;

    [Mark, Mark] private sealed class TwiceMarked;

    [DerivedMark] private sealed class DerivedMarked;

    [Mark] private class MarkedBase;

    private sealed class InheritsMark : MarkedBase;

    private interface IShape;

    private interface IRoundShape : IShape;

    private sealed class Square : IShape;

    private struct Dot : IShape;

    private abstract class AbstractShape : IShape;

    private class Box<T>;

    private sealed class IntBox : Box<int>;

    private sealed class SingleGenericInterface : IComparable<long>
    {
        public int CompareTo(long other) => 0;
    }

    private sealed class TwoGenericInterfaces : IComparable<long>, IEquatable<string>
    {
        public int CompareTo(long other) => 0;

        public bool Equals(string? other) => false;
    }

    private interface IWidget;

    private sealed class FirstWidget : IWidget;

    private sealed class SecondWidget : IWidget;

    private sealed class LabelledWidget(string label)
    {
        public string Label { get; } = label;
    }

    private interface INumbered : IHasId;

    private sealed class FirstNumbered : INumbered
    {
        public int Id { get; set; } = -1;
    }

    private sealed class SecondNumbered : INumbered
    {
        public int Id { get; set; } = -1;
    }

    private interface IStructNumbered : IHasId;

    private struct StructNumbered : IStructNumbered
    {
        public int Id { get; set; }
    }

    /// <summary>An assembly whose types cannot be loaded.</summary>
    private sealed class UnloadableAssembly : Assembly
    {
        public const string Name = "Unloadable, Version=1.0.0.0";

        public override string FullName => Name;

        public override Type[] GetTypes() => throw new ReflectionTypeLoadException([], []);
    }

    public interface IDummyPlugin;

    public sealed class OpenGenericPlugin<T> : IDummyPlugin;
}
