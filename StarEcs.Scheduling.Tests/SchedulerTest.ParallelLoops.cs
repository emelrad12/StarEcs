using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Scheduling.Tests;

public partial class SchedulerTest
{
    [TestClass]
    public sealed class ParallelLoops
    {
        [TestMethod]
        public void IndexLoopsCoverEachIndexOnce()
        {
            Scheduler.Initialize();
            try
            {
                var visits = new int[4096];
                Scheduler.ParallelFor(0, visits.Length, index => Interlocked.Increment(ref visits[index]));
                Assert.AreSequenceEqual(Enumerable.Repeat(1, visits.Length).ToArray(), visits);
                var handle = Scheduler.ParallelForAsync(0, 0, _ => Assert.Fail("Empty range ran."));
                Assert.IsTrue(handle.IsCompleted);
                handle.Complete();
                Assert.IsTrue(Scheduler.ParallelForAsync(4, 2, _ => Assert.Fail("Reversed range ran.")).IsCompleted);
                Assert.IsTrue(Scheduler.ParallelForEachAsync(Array.Empty<int>(), _ => Assert.Fail("Empty array ran.")).IsCompleted);
            }
            finally { Scheduler.Dispose(); }
        }

        [TestMethod]
        public void ArraysAndLazyEnumerablesBothWork()
        {
            Scheduler.Initialize();
            try
            {
                var sum = 0;
                IEnumerable<int> array = new[] { 1, 2, 3 };
                Scheduler.ParallelForEach(array, value => Interlocked.Add(ref sum, value));
                var lazy = Enumerable.Range(4, 100).Where(static value => value % 2 == 0);
                var handle = Scheduler.ParallelForEachAsync(lazy, value => Interlocked.Add(ref sum, value));
                handle.Complete();
                Assert.AreEqual(6 + lazy.Sum(), sum);
            }
            finally { Scheduler.Dispose(); }
        }

        [TestMethod]
        public void EnumerableFailureIsReportedThroughHandle()
        {
            Scheduler.Initialize();
            try
            {
                var handle = Scheduler.ParallelForEachAsync(FailingItems(), _ => { });
                Assert.ThrowsExactly<AggregateException>(handle.Complete);
            }
            finally { Scheduler.Dispose(); }
        }

        [TestMethod]
        public void ConcurrentProducersCanSubmitLoops()
        {
            Scheduler.Initialize();
            try
            {
                var visits = new int[8_000];
                var producers = Enumerable.Range(0, 8).Select(part => Task.Run(() =>
                    Scheduler.ParallelFor(part * 1_000, (part + 1) * 1_000, index => Interlocked.Increment(ref visits[index])), TestContext.CancellationToken)).ToArray();
                Assert.IsTrue(Task.WaitAll(producers, TimeSpan.FromSeconds(10)));
                Assert.AreSequenceEqual(Enumerable.Repeat(1, visits.Length).ToArray(), visits);
            }
            finally { Scheduler.Dispose(); }
        }

        [TestMethod]
        public void SingleThreadedAsyncLoopRunsInline()
        {
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            try
            {
                var caller = Environment.CurrentManagedThreadId;
                var executed = -1;
                var handle = Scheduler.ParallelForAsync(0, 1, _ => executed = Environment.CurrentManagedThreadId);
                Assert.IsTrue(handle.IsCompleted);
                handle.Complete();
                Assert.AreEqual(caller, executed);
            }
            finally { Scheduler.Dispose(); }
        }

        [TestMethod]
        public void InvalidInputsFailBeforeScheduling()
        {
            Scheduler.Initialize(SchedulerThreadingMode.SingleThreaded);
            try
            {
                Assert.ThrowsExactly<ArgumentNullException>(() => Scheduler.ParallelForAsync(0, 1, null!));
                Assert.ThrowsExactly<ArgumentNullException>(() => Scheduler.ParallelForEachAsync<int>(null!, _ => { }));
                Assert.ThrowsExactly<ArgumentNullException>(() => Scheduler.ParallelForEachAsync([1], null!));
            }
            finally { Scheduler.Dispose(); }
        }

        [TestMethod]
        public void EnumerableDisposesItsEnumeratorAfterFailure()
        {
            Scheduler.Initialize();
            try
            {
                var source = new TrackedEnumerable();
                var handle = Scheduler.ParallelForEachAsync(source, _ => throw new InvalidOperationException("Expected callback failure."));
                Assert.ThrowsExactly<AggregateException>(handle.Complete);
                Assert.IsGreaterThan(0, Volatile.Read(ref source.DisposeCount));
            }
            finally { Scheduler.Dispose(); }
        }

        [TestMethod]
        public void EnumeratorDisposeFailureIsReportedThroughHandle()
        {
            Scheduler.Initialize();
            try
            {
                var source = new TrackedEnumerable(throwOnDispose: true);
                var handle = Scheduler.ParallelForEachAsync(source, _ => { });
                Assert.ThrowsExactly<AggregateException>(handle.Complete);
                Assert.IsGreaterThan(0, Volatile.Read(ref source.DisposeCount));
            }
            finally { Scheduler.Dispose(); }
        }

        private static IEnumerable<int> FailingItems()
        {
            yield return 1;
            throw new InvalidOperationException("Expected enumeration failure.");
        }

        private sealed class TrackedEnumerable(bool throwOnDispose = false) : IEnumerable<int>
        {
            internal int DisposeCount;

            internal bool ThrowOnDispose => throwOnDispose;

            public IEnumerator<int> GetEnumerator() => new Enumerator(this);

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

            private sealed class Enumerator(TrackedEnumerable owner) : IEnumerator<int>
            {
                private bool _moved;

                public int Current => 1;

                object System.Collections.IEnumerator.Current => Current;

                public bool MoveNext()
                {
                    if (_moved) return false;
                    _moved = true;
                    return true;
                }

                public void Reset() => throw new NotSupportedException();

                public void Dispose()
                {
                    Interlocked.Increment(ref owner.DisposeCount);
                    if (owner.ThrowOnDispose) throw new InvalidOperationException("Expected enumerator disposal failure.");
                }
            }
        }

        public TestContext TestContext { get; set; }
    }
}
