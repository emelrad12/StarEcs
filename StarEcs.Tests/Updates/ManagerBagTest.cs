using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Updates;

[TestClass]
[DoNotParallelize]
public sealed class ManagerBagTest
{
    private static readonly ConcurrentQueue<string> DisposalOrder = new();

    [TestMethod]
    public void Declared_dependencies_are_ready_and_each_manager_has_one_instance()
    {
        using var bag = ManagerBag.Create([typeof(DependentManager), typeof(RootManager), typeof(OtherManager)]);

        Assert.AreSame(bag.Get<RootManager>(), bag.Get<DependentManager>().Root);
        Assert.AreSame(bag.Get<RootManager>(), bag.Get<RootManager>());
    }

    [TestMethod]
    public void Missing_dependency_is_rejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(MissingDependencyManager)]));
    }

    [TestMethod]
    public void Create_ConstructorTakesTwoManagers_ProvidesBoth()
    {
        using var bag = ManagerBag.Create([typeof(TwoDependenciesManager), typeof(RootManager), typeof(OtherManager)]);

        Assert.AreSame(bag.Get<RootManager>(), bag.Get<TwoDependenciesManager>().Root);
        Assert.AreSame(bag.Get<OtherManager>(), bag.Get<TwoDependenciesManager>().Other);
    }

    [TestMethod]
    public void Create_AnotherConstructorTakesSomethingElse_UsesTheOneThatTakesManagers()
    {
        using var bag = ManagerBag.Create([typeof(TwoConstructorsManager), typeof(OtherManager)]);

        Assert.AreEqual("managers", bag.Get<TwoConstructorsManager>().MadeFrom);
    }

    [TestMethod]
    public void Dependency_cycle_is_rejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(CycleA), typeof(CycleB)]));
    }

    [TestMethod]
    public void Duplicate_manager_types_are_rejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(OtherManager), typeof(OtherManager)]));
    }

    [TestMethod]
    public void Unmarked_manager_type_is_rejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(NotAManager)]));
    }

    [TestMethod]
    [DataRow(typeof(ObjectConstructorManager), DisplayName = "takes an object")]
    [DataRow(typeof(BagConstructorManager), DisplayName = "takes the bag")]
    [DataRow(typeof(ReferenceConstructorManager), DisplayName = "takes a manager by reference")]
    [DataRow(typeof(AmbiguousManager), DisplayName = "two constructors that take managers")]
    public void Create_NotOneConstructorThatTakesOnlyManagers_ThrowsNamingTheManager(Type manager)
    {
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([manager, typeof(OtherManager)]));
        Assert.Contains(manager.Name, failure.Message);
    }

    [TestMethod]
    public void Disposal_reverses_dependency_construction_order()
    {
        ClearDisposalOrder();
        var bag = ManagerBag.Create([typeof(DisposableDependentManager), typeof(DisposableManager)]);
        bag.Dispose();

        Assert.AreSequenceEqual(["dependent", "root"], DisposalOrder.ToArray());
    }

    [TestMethod]
    public void Dispose_Twice_ThrowsNamingTheBagAndDisposesEachManagerOnce()
    {
        ClearDisposalOrder();
        var bag = ManagerBag.Create([typeof(DisposableManager)]);
        bag.Dispose();

        var failure = Assert.ThrowsExactly<ObjectDisposedException>(bag.Dispose);

        Assert.AreEqual(typeof(ManagerBag).FullName, failure.ObjectName);
        Assert.AreSequenceEqual(["root"], DisposalOrder.ToArray());
    }

    [TestMethod]
    public void Failed_constructor_propagates_without_disposing_completed_managers()
    {
        ClearDisposalOrder();
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(ThrowingConstructorManager), typeof(DisposableManager)]));
        Assert.IsEmpty(DisposalOrder);
    }

    [TestMethod]
    public void Dispose_ManagerThrows_PropagatesTheFirstFailureAndDisposesNoFurtherManagers()
    {
        ClearDisposalOrder();
        var bag = ManagerBag.Create([typeof(ThrowingDisposalManager), typeof(DisposableManager)]);

        var failure = Assert.ThrowsExactly<InvalidOperationException>(bag.Dispose);

        Assert.AreEqual("disposal failed", failure.Message);
        Assert.IsEmpty(DisposalOrder);
    }

    [TestMethod]
    public void Create_ManagersTakeHooks_EachGetsTheProgramsOne()
    {
        using var bag = ManagerBag.Create([typeof(ListeningManager), typeof(SecondListeningManager), typeof(OtherManager)]);

        Assert.AreSame(global::StarEcs.Ecs.Hooks, bag.Get<ListeningManager>().Hooks);
        Assert.AreSame(global::StarEcs.Ecs.Hooks, bag.Get<SecondListeningManager>().Hooks);
        Assert.AreSame(global::StarEcs.Ecs.Hooks, bag.Get<Hooks>());
    }

    [TestMethod]
    public void Create_WithHooks_EachGetsThatOne()
    {
        var hooks = new Hooks();

        using var bag = ManagerBag.Create([typeof(ListeningManager), typeof(SecondListeningManager), typeof(OtherManager)], hooks);

        Assert.AreSame(hooks, bag.Get<ListeningManager>().Hooks);
        Assert.AreSame(hooks, bag.Get<SecondListeningManager>().Hooks);
        Assert.AreSame(hooks, bag.Get<Hooks>());
    }

    [TestMethod]
    public void Create_ManagerFromTheHost_IsHandedToTheOthersAndNotDisposed()
    {
        ClearDisposalOrder();
        var fromHost = new HostManager("made by the host");

        var bag = ManagerBag.Create([typeof(HostDependentManager), typeof(HostManager)], fromHost);

        Assert.AreSame(fromHost, bag.Get<HostManager>());
        Assert.AreSame(fromHost, bag.Get<HostDependentManager>().Host);
        bag.Dispose();
        Assert.IsEmpty(DisposalOrder);
    }

    [TestMethod]
    public void Create_HostHandsOverAManagerThatTheBagCouldBuild_BuildsNoOther()
    {
        var fromHost = new OtherManager();

        using var bag = ManagerBag.Create([typeof(RootManager), typeof(OtherManager)], fromHost);

        Assert.AreSame(fromHost, bag.Get<RootManager>().Other);
    }

    [TestMethod]
    public void Create_HostForgotItsManager_ThrowsNamingIt()
    {
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(HostManager)]));
        Assert.Contains(nameof(HostManager), failure.Message);
    }

    [TestMethod]
    public void Create_HostHandsOverWhatIsNoManager_Throws()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([], new NotAManager()));
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([], [null!]));
    }

    [TestMethod]
    public void Create_HostHandsOverATypeTwice_Throws()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([], new OtherManager(), new OtherManager()));
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([], new Hooks(), new Hooks()));
    }

    private static void ClearDisposalOrder()
    {
        while (DisposalOrder.TryDequeue(out _)) { }
    }

    [IsManager]
    private sealed class OtherManager;

    [IsManager]
    private sealed class RootManager(OtherManager other)
    {
        public OtherManager Other { get; } = other;
    }

    [IsManager]
    private sealed class DependentManager(RootManager root)
    {
        public RootManager Root { get; } = root;
    }

    [IsManager]
    private sealed class TwoDependenciesManager(RootManager root, OtherManager other)
    {
        public RootManager Root { get; } = root;

        public OtherManager Other { get; } = other;
    }

    [IsManager]
    private sealed class TwoConstructorsManager
    {
        public TwoConstructorsManager(OtherManager other) : this(other, "managers") { }

        public TwoConstructorsManager(OtherManager other, string madeFrom) => MadeFrom = madeFrom;

        public string MadeFrom { get; }
    }

    [IsManager]
    private sealed class ListeningManager(Hooks hooks)
    {
        public Hooks Hooks { get; } = hooks;
    }

    [IsManager]
    private sealed class SecondListeningManager(OtherManager other, Hooks hooks)
    {
        public OtherManager Other { get; } = other;

        public Hooks Hooks { get; } = hooks;
    }

    [IsManager(FromHost = true)]
    private sealed class HostManager(string name) : IDisposable
    {
        public void Dispose() => DisposalOrder.Enqueue(name);
    }

    [IsManager]
    private sealed class HostDependentManager(HostManager host)
    {
        public HostManager Host { get; } = host;
    }

    private sealed class NotAManager;

#pragma warning disable SECS026 // The bag rejects these managers itself, for assemblies that were built without the analyzer.
    [IsManager]
    private sealed class ObjectConstructorManager(object dependency)
    {
        public object Dependency { get; } = dependency;
    }

    [IsManager]
    private sealed class BagConstructorManager(ManagerBag managers)
    {
        public ManagerBag Managers { get; } = managers;
    }

    [IsManager]
    private sealed class ReferenceConstructorManager
    {
        public ReferenceConstructorManager(in OtherManager other) => Other = other;

        public OtherManager Other { get; }
    }

    [IsManager]
    private sealed class AmbiguousManager
    {
        public AmbiguousManager() { }

        public AmbiguousManager(OtherManager other) => Other = other;

        public OtherManager? Other { get; }
    }
#pragma warning restore SECS026

    [IsManager]
    private sealed class MissingDependencyManager(OtherManager other)
    {
        public OtherManager Other { get; } = other;
    }

    [IsManager]
    private sealed class CycleA(CycleB other)
    {
        public CycleB Other { get; } = other;
    }

    [IsManager]
    private sealed class CycleB(CycleA other)
    {
        public CycleA Other { get; } = other;
    }

    [IsManager]
    private sealed class DisposableManager : IDisposable
    {
        public void Dispose() => DisposalOrder.Enqueue("root");
    }

    [IsManager]
    private sealed class DisposableDependentManager(DisposableManager root) : IDisposable
    {
        public DisposableManager Root { get; } = root;

        public void Dispose() => DisposalOrder.Enqueue("dependent");
    }

    [IsManager]
    private sealed class ThrowingDisposalManager(DisposableManager root) : IDisposable
    {
        public DisposableManager Root { get; } = root;

        public void Dispose() => throw new InvalidOperationException("disposal failed");
    }

    [IsManager]
    private sealed class ThrowingConstructorManager
    {
        public ThrowingConstructorManager(DisposableManager root) => throw new InvalidOperationException($"construction with {root} failed");
    }
}
