using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.TestSupport;

namespace StarEcs.Tests.Updates;

public class HooksTest
{
    [TestClass]
    public class Publish
    {
        private readonly Hooks _hooks = new();

        [TestMethod]
        public void Publish_HookWithData_RunsEveryListenerWithItOnTheCallingThread()
        {
            var heard = new List<(int Value, int Thread)>();
            _hooks.Subscribe<Counted>(hook => heard.Add((hook.Value, Environment.CurrentManagedThreadId)));
            _hooks.Subscribe<Counted>(hook => heard.Add((hook.Value * 10, Environment.CurrentManagedThreadId)));

            _hooks.Publish(new Counted(4));

            Assert.AreSequenceEqual([(4, Environment.CurrentManagedThreadId), (40, Environment.CurrentManagedThreadId)], heard, SequenceOrder.InAnyOrder);
        }

        [TestMethod]
        public void Publish_HookWithoutData_RunsItsListeners()
        {
            int runs = 0;
            _hooks.Subscribe<Happened>(() => runs++);

            _hooks.Publish<Happened>();
            _hooks.Publish<Happened>();

            Assert.AreEqual(2, runs);
        }

        [TestMethod]
        public void Publish_AnotherHook_RunsNothing()
        {
            int runs = 0;
            _hooks.Subscribe<Counted>(_ => runs++);
            _hooks.Subscribe<Happened>(() => runs++);

            _hooks.Publish(new Named("other"));
            _hooks.Publish<HappenedElsewhere>();

            Assert.AreEqual(0, runs);
        }

        [TestMethod]
        public void Publish_ListenerPublishes_RunsThoseListenersAtOnce()
        {
            var heard = new List<string>();
            _hooks.Subscribe<Happened>(() =>
            {
                _hooks.Publish(new Named("inner"));
                heard.Add("outer");
            });
            _hooks.Subscribe<Named>(hook => heard.Add(hook.Name));

            _hooks.Publish<Happened>();

            Assert.AreSequenceEqual(["inner", "outer"], heard);
        }

        [TestMethod]
        public void Publish_ListenerThrows_ReachesThePublisherAndSkipsTheRest()
        {
            int runs = 0;
            void Fail()
            {
                runs++;
                throw new NotSupportedException();
            }

            _hooks.Subscribe<Happened>(Fail);
            _hooks.Subscribe<Happened>(Fail);

            Assert.ThrowsExactly<NotSupportedException>(_hooks.Publish<Happened>);
            Assert.AreEqual(1, runs);
        }

        [TestMethod]
        public void Publish_MoreHookTypesThanAThousand_RunsEachHooksOwnListeners()
        {
            // Each pair of 34 types is one more hook type, 1156 in all.
            Type[] parts = [.. typeof(object).Assembly.GetExportedTypes().Where(static type => type.IsEnum).Take(34)];
            Type[] markers = [.. parts.SelectMany(first => parts.Select(second => typeof(ValueTuple<,>).MakeGenericType(first, second)))];
            MethodInfo subscribe = typeof(Publish).GetMethod(nameof(SubscribeCounter), BindingFlags.Static | BindingFlags.NonPublic)!;
            MethodInfo publish = typeof(Publish).GetMethod(nameof(PublishNumbered), BindingFlags.Static | BindingFlags.NonPublic)!;
            var runs = new int[markers.Length];

            // All are subscribed before any is published, so that the listeners of the first must last while the later ones make room for themselves.
            for (int index = 0; index < markers.Length; index++) subscribe.MakeGenericMethod(markers[index]).Invoke(null, [_hooks, runs, index]);
            foreach (Type marker in markers) publish.MakeGenericMethod(marker).Invoke(null, [_hooks]);

            Assert.HasCount(1156, markers);
            Assert.IsTrue(runs.All(static count => count == 1));
        }

        [TestMethod]
        public void Publish_UsedHooks_AllocatesNothing()
        {
            _hooks.Subscribe<Counted>(static _ => { });
            _hooks.Subscribe<Happened>(static () => { });
            _hooks.Subscribe<Changed>(static () => { });
            void PublishAll()
            {
                _hooks.Publish(new Counted(1));
                _hooks.Publish(new Named("nobody listens"));
                _hooks.Publish<Happened>();
                _hooks.Publish<Changed>();
                _hooks.TriggerOneShot<Changed>();
            }

            PublishAll();

            Assert.AreEqual(0, Allocations.LeastOf(PublishAll));
        }

        private static void SubscribeCounter<TMarker>(Hooks hooks, int[] runs, int index) => hooks.Subscribe<Numbered<TMarker>>(() => runs[index]++);

        private static void PublishNumbered<TMarker>(Hooks hooks) => hooks.Publish<Numbered<TMarker>>();
    }

    [TestClass]
    public class Subscribe
    {
        private readonly Hooks _hooks = new();

        public TestContext TestContext { get; set; } = null!;

        [TestMethod]
        public void Subscribe_SameListenerTwice_RunsItTwice()
        {
            int runs = 0;
            void Count() => runs++;
            _hooks.Subscribe<Happened>(Count);
            _hooks.Subscribe<Happened>(Count);

            _hooks.Publish<Happened>();

            Assert.AreEqual(2, runs);
        }

        [TestMethod]
        public void Subscribe_WhilePublishing_RunsFromTheNextPublishOn()
        {
            int late = 0;
            void Late() => late++;
            _hooks.Subscribe<Happened>(() => _hooks.Subscribe<Happened>(Late));

            _hooks.Publish<Happened>();
            int duringFirst = late;
            _hooks.Publish<Happened>();

            Assert.AreEqual(0, duringFirst);
            Assert.AreEqual(1, late);
        }

        [TestMethod]
        public void Subscribe_FromManyThreads_KeepsEverySubscription()
        {
            const int threads = 8, each = 200;
            int runs = 0;
            using var start = new Barrier(threads);
            CancellationToken cancellation = TestContext.CancellationToken;
            var subscribers = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
            {
                start.SignalAndWait(cancellation);
                for (int index = 0; index < each; index++)
                {
                    _hooks.Subscribe<Happened>(() => Interlocked.Increment(ref runs));
                    _hooks.Publish<Happened>();
                }
            })).ToArray();
            foreach (Thread thread in subscribers) thread.Start();
            foreach (Thread thread in subscribers) thread.Join();
            runs = 0;

            _hooks.Publish<Happened>();

            Assert.AreEqual(threads * each, runs);
        }

        [TestMethod]
        public void Subscribe_NullListener_Throws()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => _hooks.Subscribe<Counted>(null!));
            Assert.ThrowsExactly<ArgumentNullException>(() => _hooks.Subscribe<Happened>(null!));
        }
    }

    [TestClass]
    public class Unsubscribe
    {
        private readonly Hooks _hooks = new();

        [TestMethod]
        public void Unsubscribe_Listener_LeavesTheOthers()
        {
            var heard = new List<string>();
            void First(Counted hook) => heard.Add("first");
            void Second(Counted hook) => heard.Add("second");
            _hooks.Subscribe<Counted>(First);
            _hooks.Subscribe<Counted>(Second);

            _hooks.Unsubscribe<Counted>(First);
            _hooks.Publish(new Counted(0));

            Assert.AreSequenceEqual(["second"], heard);
        }

        [TestMethod]
        public void Unsubscribe_SubscribedTwice_LeavesOne()
        {
            int runs = 0;
            void Count() => runs++;
            _hooks.Subscribe<Happened>(Count);
            _hooks.Subscribe<Happened>(Count);

            _hooks.Unsubscribe<Happened>(Count);
            _hooks.Publish<Happened>();

            Assert.AreEqual(1, runs);
        }

        [TestMethod]
        public void Unsubscribe_TheOnlyListener_PublishingRunsNothing()
        {
            int runs = 0;
            void Count() => runs++;
            _hooks.Subscribe<Happened>(Count);

            _hooks.Unsubscribe<Happened>(Count);
            _hooks.Publish<Happened>();

            Assert.AreEqual(0, runs);
        }

        [TestMethod]
        public void Unsubscribe_NotSubscribed_DoesNothing()
        {
            int runs = 0;
            _hooks.Unsubscribe<Happened>(static () => { });
            _hooks.Subscribe<Happened>(() => runs++);

            _hooks.Unsubscribe<Happened>(static () => { });
            _hooks.Publish<Happened>();

            Assert.AreEqual(1, runs);
        }
    }

    [TestClass]
    public class TriggerOneShot
    {
        private readonly Hooks _hooks = new();
        private int _runs;

        [TestMethod]
        public void TriggerOneShot_PublishedOften_RunsTheListenersOnce()
        {
            _hooks.Subscribe<Changed>(() => _runs++);

            _hooks.Publish<Changed>();
            _hooks.Publish<Changed>();
            int beforeTrigger = _runs;
            _hooks.TriggerOneShot<Changed>();
            _hooks.TriggerOneShot<Changed>();

            Assert.AreEqual(0, beforeTrigger);
            Assert.AreEqual(1, _runs);
        }

        [TestMethod]
        public void TriggerOneShot_NotPublished_RunsNothing()
        {
            _hooks.Subscribe<Changed>(() => _runs++);

            _hooks.TriggerOneShot<Changed>();

            Assert.AreEqual(0, _runs);
        }

        [TestMethod]
        public void TriggerOneShot_PublishedBeforeAnyoneListened_RunsTheListener()
        {
            _hooks.Publish<Changed>();
            _hooks.Subscribe<Changed>(() => _runs++);

            _hooks.TriggerOneShot<Changed>();

            Assert.AreEqual(1, _runs);
        }

        [TestMethod]
        public void TriggerOneShot_ListenerPublishesAgain_RunsAtTheNextTrigger()
        {
            _hooks.Subscribe<Changed>(() =>
            {
                if (_runs++ == 0) _hooks.Publish<Changed>();
            });
            _hooks.Publish<Changed>();

            _hooks.TriggerOneShot<Changed>();
            int afterFirst = _runs;
            _hooks.TriggerOneShot<Changed>();

            Assert.AreEqual(1, afterFirst);
            Assert.AreEqual(2, _runs);
        }

        // A publish that no trigger takes, or whose listener does not see what was written before it, leaves its publisher waiting, so the test does not end.
        [TestMethod]
        [DataRow(1)]
        [DataRow(4)]
        public void TriggerOneShot_WhileOtherThreadsPublish_LosesNoPublish(int threads)
        {
            const int each = 10_000;
            int written = 0, seen = 0, publishing = threads;
            _hooks.Subscribe<Changed>(() => Volatile.Write(ref seen, Volatile.Read(ref written)));
            var publishers = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
            {
                for (int index = 0; index < each; index++)
                {
                    int mine = Interlocked.Increment(ref written);
                    _hooks.Publish<Changed>();
                    var wait = new SpinWait();
                    while (Volatile.Read(ref seen) < mine) wait.SpinOnce(sleep1Threshold: -1);
                }

                Interlocked.Decrement(ref publishing);
            })).ToArray();
            foreach (Thread thread in publishers) thread.Start();

            while (Volatile.Read(ref publishing) != 0) _hooks.TriggerOneShot<Changed>();
            foreach (Thread thread in publishers) thread.Join();

            Assert.AreEqual(threads * each, seen);
        }

        [TestMethod]
        public void TriggerOneShot_PublishedOnOtherThreads_RunsOnTheTriggeringThread()
        {
            var ran = new ConcurrentQueue<int>();
            _hooks.Subscribe<Changed>(() => ran.Enqueue(Environment.CurrentManagedThreadId));
            var publisher = new Thread(_hooks.Publish<Changed>);
            publisher.Start();
            publisher.Join();

            _hooks.TriggerOneShot<Changed>();

            Assert.AreSequenceEqual([Environment.CurrentManagedThreadId], ran);
        }
    }

    private readonly record struct Counted(int Value) : IHookWithData;

    private readonly record struct Named(string Name) : IHookWithData;

    private readonly record struct Happened : IHookWithoutData;

    private readonly record struct HappenedElsewhere : IHookWithoutData;

    private readonly record struct Changed : IOneShotEventHook;

    private readonly record struct Numbered<TMarker> : IHookWithoutData;
}
