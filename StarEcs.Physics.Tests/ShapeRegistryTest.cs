using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Physics.Tests;

/// <summary>Shape registration (physics spec C3, criterion 3).</summary>
[TestClass]
public class ShapeRegistryTest
{
    private static readonly Quaternion Turned = Quaternion.CreateFromYawPitchRoll(0.3f, -0.7f, 1.1f);

    private static ShapeDefinition Define(params Primitive[] primitives) => new(primitives, 0.5f, 0.25f);

    [TestClass]
    public class Register
    {
        private readonly ShapeRegistry _shapes = new();

        [TestMethod]
        public void Register_FirstAndSecondShape_ReturnsOneThenTwo()
        {
            Assert.AreEqual(1, _shapes.Register(Define(Primitive.Sphere(Vector3.Zero, 1))));
            Assert.AreEqual(2, _shapes.Register(Define(Primitive.Sphere(Vector3.Zero, 2))));
            Assert.AreEqual(2, _shapes.Count);
        }

        [TestMethod]
        public void Register_EveryPrimitiveKindTogether_StoresEachPrimitive()
        {
            int id = _shapes.Register(Define(Primitive.Sphere(new Vector3(1, 0, 0), 1), Primitive.Capsule(Vector3.Zero, Turned, 2, 0.5f),
                Primitive.Capsule(new Vector3(0, 0, 0), new Vector3(0, 0, 4), 1), Primitive.Box(Vector3.One, Turned, new Vector3(1, 2, 3))));

            ShapeTable table = _shapes.Table;
            ShapeData shape = table.Shapes[id];
            CollectionAssert.AreEqual(new[] { PrimitiveKind.Sphere, PrimitiveKind.Capsule, PrimitiveKind.Capsule, PrimitiveKind.Box },
                table.PrimitivesOf(shape).ToArray().Select(primitive => primitive.Kind).ToArray());
            Assert.AreEqual(0.5f, shape.Restitution);
            Assert.AreEqual(0.25f, shape.Friction);
        }

        [TestMethod]
        public void Register_OffCentreSphere_BoundsTheShapeAroundTheBodyOrigin()
        {
            int id = _shapes.Register(Define(Primitive.Sphere(new Vector3(3, 4, 0), 1)));

            Assert.AreEqual(6f, _shapes.Table.Shapes[id].BoundRadius, 1e-5f);
        }

        [TestMethod]
        public void Register_EachKind_BoundsEachPrimitiveAroundItsCentre()
        {
            int id = _shapes.Register(Define(Primitive.Sphere(Vector3.Zero, 2), Primitive.Capsule(Vector3.Zero, Turned, 3, 1), Primitive.Box(Vector3.Zero, Turned, new Vector3(1, 2, 2))));

            float[] bounds = _shapes.Table.PrimitivesOf(_shapes.Table.Shapes[id]).ToArray().Select(primitive => primitive.BoundRadius).ToArray();
            CollectionAssert.AreEqual(new[] { 2f, 4f, 3f }, bounds);
            Assert.AreEqual(4f, _shapes.Table.Shapes[id].BoundRadius, 1e-5f);
        }

        [TestMethod]
        public void Register_CapsuleBetweenTwoPoints_RunsItsAxisFromOneToTheOther()
        {
            int id = _shapes.Register(Define(Primitive.Capsule(new Vector3(1, 0, 0), new Vector3(1, 0, 4), 0.5f)));

            PrimitiveData capsule = _shapes.Table.PrimitivesOf(_shapes.Table.Shapes[id])[0];
            Assert.AreEqual(new Vector3(1, 0, 2), capsule.Centre);
            Assert.AreEqual(2f, capsule.HalfLength, 1e-6f);
            Assert.AreEqual(0f, Vector3.Distance(Vector3.UnitZ, capsule.AxisY), 1e-6f);
        }

        [TestMethod]
        public void Register_DefinitionChangedAfterwards_KeepsTheRegisteredCopy()
        {
            Primitive[] primitives = [Primitive.Sphere(Vector3.Zero, 1)];
            int id = _shapes.Register(Define(primitives));

            primitives[0] = Primitive.Sphere(Vector3.Zero, 5);

            Assert.AreEqual(1f, _shapes.Table.PrimitivesOf(_shapes.Table.Shapes[id])[0].Radius);
        }

        [TestMethod]
        public void Register_ExistingTableHeld_LeavesThatTableUnchanged()
        {
            _shapes.Register(Define(Primitive.Sphere(Vector3.Zero, 1)));
            ShapeTable held = _shapes.Table;

            _shapes.Register(Define(Primitive.Sphere(Vector3.Zero, 2)));

            Assert.AreEqual(2, held.ShapeCount);
            Assert.IsFalse(held.Contains(2));
            Assert.IsTrue(_shapes.Table.Contains(2));
        }

        [TestMethod]
        public void Register_Null_Throws() => Assert.ThrowsExactly<ArgumentNullException>(() => _shapes.Register(null!));
    }

    [TestClass]
    public class RegisterInvalid
    {
        private readonly ShapeRegistry _shapes = new();

        [TestMethod]
        [DataRow("no primitives", "no primitives")]
        [DataRow("non-finite centre", "centre that is not finite")]
        [DataRow("zero sphere radius", "radius of 0")]
        [DataRow("negative sphere radius", "radius of -1")]
        [DataRow("infinite sphere radius", "radius of Infinity")]
        [DataRow("zero capsule half length", "half length of 0")]
        [DataRow("zero capsule radius", "radius of 0")]
        [DataRow("zero box extent", "half extent Y of 0")]
        [DataRow("non-unit capsule rotation", "not a unit quaternion")]
        [DataRow("non-unit box rotation", "not a unit quaternion")]
        [DataRow("restitution below zero", "restitution -0.1")]
        [DataRow("restitution above one", "restitution 1.1")]
        [DataRow("restitution not a number", "restitution NaN")]
        [DataRow("negative friction", "friction -1")]
        [DataRow("infinite friction", "friction Infinity")]
        [DataRow("unknown kind", "unknown kind 7")]
        [DataRow("infinite box bound", "bound radius")]
        [DataRow("infinite capsule bound", "bound radius")]
        [DataRow("infinite shape bound", "bound radius")]
        public void Register_InvalidDefinition_ThrowsNamingTheProblem(string problem, string expected)
        {
            int before = _shapes.Count;

            ArgumentException failure = Assert.ThrowsExactly<ArgumentException>(() => _shapes.Register(Invalid(problem)));

            StringAssert.Contains(failure.Message, expected);
            Assert.AreEqual(before, _shapes.Count);
        }

        [TestMethod]
        public void Register_SeveralProblems_ListsEveryProblemInOneException()
        {
            var definition = new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 0), Primitive.Box(Vector3.Zero, new Quaternion(0, 0, 0, 2), Vector3.One) }, 2, -1);

            ArgumentException failure = Assert.ThrowsExactly<ArgumentException>(() => _shapes.Register(definition));

            StringAssert.Contains(failure.Message, "restitution 2");
            StringAssert.Contains(failure.Message, "friction -1");
            StringAssert.Contains(failure.Message, "primitive 0 has a radius of 0");
            StringAssert.Contains(failure.Message, "primitive 1 has a rotation that is not a unit quaternion");
        }

        private static ShapeDefinition Invalid(string problem) => problem switch
        {
            "no primitives" => new ShapeDefinition(Array.Empty<Primitive>(), 0, 0),
            "non-finite centre" => Define(Primitive.Sphere(new Vector3(float.NaN, 0, 0), 1)),
            "zero sphere radius" => Define(Primitive.Sphere(Vector3.Zero, 0)),
            "negative sphere radius" => Define(Primitive.Sphere(Vector3.Zero, -1)),
            "infinite sphere radius" => Define(Primitive.Sphere(Vector3.Zero, float.PositiveInfinity)),
            "zero capsule half length" => Define(Primitive.Capsule(Vector3.Zero, Quaternion.Identity, 0, 1)),
            "zero capsule radius" => Define(Primitive.Capsule(Vector3.Zero, Quaternion.Identity, 1, 0)),
            "zero box extent" => Define(Primitive.Box(Vector3.Zero, Quaternion.Identity, new Vector3(1, 0, 1))),
            "non-unit capsule rotation" => Define(Primitive.Capsule(Vector3.Zero, new Quaternion(0, 0, 0, 0.5f), 1, 1)),
            "non-unit box rotation" => Define(Primitive.Box(Vector3.Zero, new Quaternion(1, 1, 0, 0), Vector3.One)),
            "restitution below zero" => new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 1) }, -0.1f, 0),
            "restitution above one" => new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 1) }, 1.1f, 0),
            "restitution not a number" => new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 1) }, float.NaN, 0),
            "negative friction" => new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 1) }, 0, -1),
            "infinite friction" => new ShapeDefinition(new[] { Primitive.Sphere(Vector3.Zero, 1) }, 0, float.PositiveInfinity),
            "unknown kind" => Define(new Primitive((PrimitiveKind)7, Vector3.Zero, Quaternion.Identity, 1, 1, Vector3.One)),
            "infinite box bound" => Define(Primitive.Box(Vector3.Zero, Quaternion.Identity, new Vector3(2.5e38f))),
            "infinite capsule bound" => Define(Primitive.Capsule(Vector3.Zero, Quaternion.Identity, 2e38f, 2e38f)),
            "infinite shape bound" => Define(Primitive.Sphere(new Vector3(3e38f, 0, 0), 1e38f)),
            _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, null),
        };
    }
}
