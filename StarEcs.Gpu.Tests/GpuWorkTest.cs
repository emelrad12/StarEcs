using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Gpu.Tests;

public class GpuWorkTest
{
    private readonly record struct Scale(int Count, int Factor, int Amount);

    private static ComputeShader ScaleShader() => TestCard.Card.CreateShader(TestCard.Spirv("scale"), GpuBinding.Buffer, GpuBinding.Buffer);

    private static int Groups(int count) => (count + 63) / 64;

    [TestClass]
    public class Steps
    {
        [TestMethod]
        public void Run_ShaderThatReadsOneBufferAndWritesAnother_GivesItsResults()
        {
            Accelerator card = TestCard.Card;
            const int count = 1000;
            using ComputeShader scale = ScaleShader();
            using GpuBuffer<int> numbers = TestCard.Upload<int>([.. Enumerable.Range(0, count)]);
            using GpuBuffer<int> results = card.CreateBuffer<int>(count, GpuMemory.Card), answer = card.CreateBuffer<int>(count, GpuMemory.Download);
            using GpuWork work = card.CreateWork();

            work.Run(scale, Groups(count), new Scale(count, 3, -7), numbers, results);
            work.Copy(results, answer, count);
            work.Start();
            work.Wait();

            Assert.AreSequenceEqual(Enumerable.Range(0, count).Select(number => number * 3 - 7), answer.Span.ToArray());
        }

        [TestMethod]
        public void Run_ManyStepsThatEachNeedTheOneBefore_SeeItsResults()
        {
            Accelerator card = TestCard.Card;
            const int count = 100_000, rounds = 100;
            using ComputeShader scale = ScaleShader();
            using GpuBuffer<int> start = TestCard.Upload<int>([.. Enumerable.Range(0, count)]);
            using GpuBuffer<int> one = card.CreateBuffer<int>(count, GpuMemory.Card), other = card.CreateBuffer<int>(count, GpuMemory.Card), answer = card.CreateBuffer<int>(count, GpuMemory.Download);
            using GpuWork work = card.CreateWork();

            work.Copy(start, one, count);
            for (int round = 0; round < rounds; round++)
            {
                work.Run(scale, Groups(count), new Scale(count, 1, 1), one, other);
                work.Copy(other, one, count);
            }

            work.Copy(one, answer, count);
            work.Start();
            work.Wait();

            Assert.AreSequenceEqual(Enumerable.Range(rounds, count), answer.Span.ToArray());
        }

        [TestMethod]
        public void Start_WorkAfterOtherWorkThatStillRuns_SeesItsResults()
        {
            Accelerator card = TestCard.Card;
            const int count = 1_000_000;
            using ComputeShader scale = ScaleShader();
            using GpuBuffer<int> start = TestCard.Upload<int>([.. Enumerable.Range(0, count)]);
            using GpuBuffer<int> between = card.CreateBuffer<int>(count, GpuMemory.Card), answer = card.CreateBuffer<int>(count, GpuMemory.Download);
            using GpuWork first = card.CreateWork(), second = card.CreateWork();

            first.Run(scale, Groups(count), new Scale(count, 1, 5), start, between);
            second.Run(scale, Groups(count), new Scale(count, 2, 0), between, answer);
            first.Start();
            second.Start();
            second.Wait();
            first.Wait();

            Assert.AreSequenceEqual(Enumerable.Range(0, count).Select(number => (number + 5) * 2), answer.Span.ToArray());
        }

        [TestMethod]
        public void Wait_ListThatIsUsedAgain_StartsEmpty()
        {
            Accelerator card = TestCard.Card;
            using GpuBuffer<int> numbers = TestCard.Upload(1, 2, 3), answer = card.CreateBuffer<int>(3, GpuMemory.Download);
            using GpuWork work = card.CreateWork();
            work.Copy(numbers, answer, 3);
            work.Start();
            work.Wait();
            answer.Span.Clear();

            work.Copy(numbers, answer, 2);
            work.Start();
            work.Wait();
            Assert.AreSequenceEqual<int>([1, 2, 0], answer.Span.ToArray());

            answer.Span.Clear();
            work.Copy(numbers, answer, 0);
            work.Start();
            work.Wait();
            work.Start();
            work.Wait();
            Assert.AreSequenceEqual<int>([0, 0, 0], answer.Span.ToArray(), "a copy of nothing, and a list without a step");
        }

        [TestMethod]
        public void Start_ListsOfSeveralThreadsAtOnce_EachGetTheirOwnResults()
        {
            Accelerator card = TestCard.Card;
            using ComputeShader scale = ScaleShader();
            int wrong = 0;
            Thread[] threads = [.. Enumerable.Range(1, 6).Select(number => new Thread(() =>
            {
                const int count = 5000;
                using GpuBuffer<int> numbers = TestCard.Upload<int>([.. Enumerable.Range(0, count)]), answer = card.CreateBuffer<int>(count, GpuMemory.Download);
                using GpuWork work = card.CreateWork();
                for (int round = 0; round < 40; round++)
                {
                    work.Run(scale, Groups(count), new Scale(count, number, round), numbers, answer);
                    work.Start();
                    work.Wait();
                    if (!answer.Span.ToArray().SequenceEqual(Enumerable.Range(0, count).Select(value => value * number + round))) Interlocked.Increment(ref wrong);
                }
            }))];
            foreach (Thread thread in threads) thread.Start();
            foreach (Thread thread in threads) thread.Join();

            Assert.AreEqual(0, wrong);
        }
    }

    [TestClass]
    [DoNotParallelize]
    public class WithoutOtherTests
    {
        [TestMethod]
        public void Start_ListThatIsUsedAgain_AllocatesNothing()
        {
            Accelerator card = TestCard.Card;
            using ComputeShader scale = ScaleShader();
            using BoxModel model = card.CreateBoxModel([new BoxBounds(-System.Numerics.Vector3.One, System.Numerics.Vector3.One)]);
            using GpuBuffer<RayInstance> instances = TestCard.Upload(new RayInstance(model, default, System.Numerics.Quaternion.Identity));
            using RayScene scene = card.CreateRayScene(1);
            using GpuBuffer<int> numbers = TestCard.Upload(1, 2, 3), results = card.CreateBuffer<int>(3, GpuMemory.Card), answer = card.CreateBuffer<int>(3, GpuMemory.Download);
            using GpuWork work = card.CreateWork();

            // Several rounds, because the first compiles the methods, and the counter may also rise when another thread collects garbage.
            long allocated = long.MaxValue;
            for (int round = 0; round < 20 && allocated != 0; round++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                work.Build(scene, instances, 1);
                work.Run(scale, 1, new Scale(3, round, 0), numbers, results);
                work.Copy(results, answer, 3);
                work.Start();
                work.Wait();
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }

            Assert.AreEqual(0, allocated);
        }
    }

    [TestClass]
    public class Misuse
    {
        [TestMethod]
        public void Run_WhatDoesNotFitTheShaderOrTheCard_Throws()
        {
            Accelerator card = TestCard.Card;
            using ComputeShader scale = ScaleShader();
            using GpuBuffer<int> numbers = TestCard.Upload(1, 2, 3);
            using RayScene scene = card.CreateRayScene(1);
            using GpuWork work = card.CreateWork();
            Scale values = new(3, 1, 0);

            Assert.Contains("binds 2", Assert.ThrowsExactly<ArgumentException>(() => work.Run(scale, 1, values, numbers)).Message);
            Assert.Contains("Binding 1", Assert.ThrowsExactly<ArgumentException>(() => work.Run(scale, 1, values, numbers, scene)).Message);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => work.Run(scale, GpuWork.MaxGroups + 1, values, numbers, numbers));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => work.Run(scale, -1, values, numbers, numbers));
            Assert.ThrowsExactly<ArgumentException>(() => work.Run(scale, 1, (byte)1, numbers, numbers));
            Assert.ThrowsExactly<ArgumentException>(() => work.Run(scale, 1, default(Large), numbers, numbers));
        }

        [TestMethod]
        public void CopyAndBuild_MoreThanThereIsRoomFor_Throws()
        {
            Accelerator card = TestCard.Card;
            using GpuBuffer<int> three = TestCard.Upload(1, 2, 3), two = card.CreateBuffer<int>(2, GpuMemory.Card);
            using GpuBuffer<RayInstance> instances = card.CreateBuffer<RayInstance>(5, GpuMemory.Upload);
            using RayScene scene = card.CreateRayScene(4);
            using GpuWork work = card.CreateWork();

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => work.Copy(three, two, 3));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => work.Copy(three, two, -1));
            Assert.ThrowsExactly<ArgumentException>(() => work.Copy(three, three, 1));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => work.Build(scene, instances, 5));
        }

        [TestMethod]
        public void StartAndWait_OutOfOrder_Throws()
        {
            Accelerator card = TestCard.Card;
            using GpuBuffer<int> numbers = TestCard.Upload(1), answer = card.CreateBuffer<int>(1, GpuMemory.Download);
            using GpuWork work = card.CreateWork();
            Assert.ThrowsExactly<InvalidOperationException>(work.Wait);

            work.Start();
            Assert.ThrowsExactly<InvalidOperationException>(work.Start);
            Assert.ThrowsExactly<InvalidOperationException>(() => work.Copy(numbers, answer, 1));
            work.Wait();
            Assert.ThrowsExactly<InvalidOperationException>(work.Wait);
        }

        [TestMethod]
        public void Span_CardMemory_Throws()
        {
            using GpuBuffer<int> buffer = TestCard.Card.CreateBuffer<int>(1, GpuMemory.Card);
            Assert.ThrowsExactly<InvalidOperationException>(() => _ = buffer.Span);
        }

        [System.Runtime.CompilerServices.InlineArray(33)]
        private struct Large
        {
            private int _first;
        }
    }
}
