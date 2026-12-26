using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Scheduling;

namespace StarEcs.Gpu.Tests;

public class AcceleratorTest
{
    [TestClass]
    public class Made
    {
        [TestMethod]
        public void Name_OpenCard_IsTheDriversName() => Assert.AreNotEqual("", TestCard.Card.Name);

        [TestMethod]
        public void Create_NothingOrSomethingUnknown_Throws()
        {
            Accelerator card = TestCard.Card;
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => card.CreateBuffer<int>(0, GpuMemory.Card));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => card.CreateBuffer<int>(1, (GpuMemory)9));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => card.CreateRayScene(0));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => card.CreateRayScene(RayScene.MaxCapacity + 1));
            Assert.ThrowsExactly<ArgumentException>(() => card.CreateBoxModel([]));
            Assert.ThrowsExactly<ArgumentException>(() => card.CreateShader("not a shader"u8));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => card.CreateShader(TestCard.Spirv("scale"), GpuBinding.Buffer, (GpuBinding)9));
            GpuBinding[] tooMany = new GpuBinding[ComputeShader.MaxBindings + 1];
            Assert.Contains($"at most {ComputeShader.MaxBindings}", Assert.ThrowsExactly<ArgumentException>(() => card.CreateShader(TestCard.Spirv("scale"), tooMany)).Message);
        }

        [TestMethod]
        public void CreateShader_AsManyBindingsAsAllowed_Works()
        {
            using ComputeShader shader = TestCard.Card.CreateShader(TestCard.Spirv("scale"), new GpuBinding[ComputeShader.MaxBindings]);
            Assert.HasCount(ComputeShader.MaxBindings, shader.Bindings);
        }

        [TestMethod]
        public void Dispose_EachKindOfObject_ThrowsWhenUsedAgain()
        {
            Accelerator card = TestCard.Card;
            GpuBuffer<int> buffer = TestCard.Upload(1);
            BoxModel model = card.CreateBoxModel([new BoxBounds(-Vector3.One, Vector3.One)]);
            GpuWork work = card.CreateWork();
            buffer.Dispose();
            buffer.Dispose();
            model.Dispose();
            work.Dispose();

            Assert.ThrowsExactly<ObjectDisposedException>(() => _ = buffer.Span);
            Assert.ThrowsExactly<ObjectDisposedException>(() => new RayInstance(model, default, Quaternion.Identity));
            Assert.ThrowsExactly<ObjectDisposedException>(work.Start);
        }
    }

    /// <summary>Starting and disposing StarEcs, which no other test here does.</summary>
    [TestClass]
    [DoNotParallelize]
    public class OfTheProgram
    {
        [TestMethod]
        public void Accelerator_SwitchedOnAgainAndAgain_IsThereUntilDisposeAndFreesWhatWasMade()
        {
            _ = TestCard.Card;
            for (int round = 0; round < 5; round++)
            {
                Ecs.Initialize(new EcsSettings { Assemblies = [], UseAccelerator = true });
                Accelerator? card = Ecs.Accelerator;
                Assert.IsNotNull(card);
                Assert.AreSame(card, Ecs.Accelerator);
                GpuBuffer<int> left = card.CreateBuffer<int>(1000, GpuMemory.Upload);
                left.Span.Fill(round);
                GpuWork running = card.CreateWork();
                running.Start();
                Ecs.Dispose();

                Assert.ThrowsExactly<ObjectDisposedException>(() => _ = left.Span);
                Assert.ThrowsExactly<InvalidOperationException>(() => _ = Ecs.Accelerator);
            }
        }

        [TestMethod]
        public void Create_AfterStarEcsWasDisposed_Throws()
        {
            _ = TestCard.Card;
            byte[] spirv = TestCard.Spirv("scale");
            Ecs.Initialize(new EcsSettings { Assemblies = [], UseAccelerator = true });
            Accelerator card = Ecs.Accelerator!;
            // Used once before, so that the driver's functions are known.
            _ = card.CreateBoxModel([new BoxBounds(-Vector3.One, Vector3.One)]);
            _ = card.CreateRayScene(1);
            Ecs.Dispose();

            Assert.ThrowsExactly<ObjectDisposedException>(() => card.CreateBuffer<int>(1, GpuMemory.Card));
            Assert.ThrowsExactly<ObjectDisposedException>(() => card.CreateShader(spirv, GpuBinding.Buffer, GpuBinding.Buffer));
            Assert.ThrowsExactly<ObjectDisposedException>(() => card.CreateBoxModel([new BoxBounds(-Vector3.One, Vector3.One)]));
            Assert.ThrowsExactly<ObjectDisposedException>(() => card.CreateRayScene(1));
            Assert.ThrowsExactly<ObjectDisposedException>(card.CreateWork);
            Assert.AreNotEqual("", card.Name);
        }

        [TestMethod]
        public void Accelerator_SwitchedOn_IsNullOnlyWhenTheMachineHasNoUsableCard()
        {
            Ecs.Initialize(new EcsSettings { Assemblies = [], UseAccelerator = true });
            Assert.AreEqual(TestCard.Exists, Ecs.Accelerator is not null);
            Ecs.Dispose();
        }

        [TestMethod]
        public void Accelerator_NotSwitchedOn_IsNull()
        {
            Ecs.Initialize(new EcsSettings { Assemblies = [] });
            Assert.IsNull(Ecs.Accelerator);
            Ecs.Dispose();
        }

        [TestMethod]
        public void Initialize_AcceleratorWithTheSingleThreadedMode_ThrowsBeforeAnythingStarts()
        {
            string message = Assert.ThrowsExactly<ArgumentException>(() =>
                Ecs.Initialize(new EcsSettings { Assemblies = [], UseAccelerator = true }, SchedulerThreadingMode.SingleThreaded)).Message;
            Assert.Contains("UseAccelerator", message);

            // Nothing was started, so starting works.
            Ecs.Initialize(new EcsSettings { Assemblies = [] }, SchedulerThreadingMode.SingleThreaded);
            Ecs.Dispose();
        }
    }
}
