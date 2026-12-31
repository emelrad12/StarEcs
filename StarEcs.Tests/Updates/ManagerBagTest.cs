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
    public void Constructor_cannot_read_an_undeclared_manager_even_when_it_is_ready()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(UndeclaredLookupManager), typeof(RootManager), typeof(OtherManager)]));
    }

    [TestMethod]
    public void Missing_dependency_is_rejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(MissingDependencyManager)]));
    }

    [TestMethod]
    public void Create_RequiresManagerNamingTwo_ProvidesBoth()
    {
        using var bag = ManagerBag.Create([typeof(ListDependentManager), typeof(RootManager), typeof(OtherManager)]);

        Assert.AreSame(bag.Get<RootManager>(), bag.Get<ListDependentManager>().Root);
        Assert.AreSame(bag.Get<OtherManager>(), bag.Get<ListDependentManager>().Other);
    }

    [TestMethod]
    [DataRow(typeof(EmptyDependencyManager), DisplayName = "empty list")]
    [DataRow(typeof(NullDependencyListManager), DisplayName = "null list")]
    [DataRow(typeof(NullDependencyEntryManager), DisplayName = "null entry")]
    [DataRow(typeof(RepeatedDependencyEntryManager), DisplayName = "repeated entry")]
    public void Create_InvalidDependencyList_ThrowsNamingTheManager(Type manager)
    {
        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([manager, typeof(OtherManager)]));
        Assert.Contains(manager.Name, failure.Message);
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
    public void Manager_without_bag_constructor_is_rejected()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(NoBagConstructorManager)]));
    }

    [TestMethod]
    public void Constructor_accepting_object_does_not_count_as_bag_constructor()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(ObjectConstructorManager)]));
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
    public void Create_ManagersRequireHooks_EachGetsTheProgramsOne()
    {
        using var bag = ManagerBag.Create([typeof(ListeningManager), typeof(SecondListeningManager), typeof(OtherManager)]);

        Assert.AreSame(global::StarEcs.Ecs.Hooks, bag.Get<ListeningManager>().Hooks);
        Assert.AreSame(global::StarEcs.Ecs.Hooks, bag.Get<SecondListeningManager>().Hooks);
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
    public void Create_ManagerTakesHooksWithoutRequiringThem_Throws()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => ManagerBag.Create([typeof(UndeclaredHooksManager)]));
    }

    [TestMethod]
    public void Create_NullHooks_Throws()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => ManagerBag.Create([], null!));
    }

    private static void ClearDisposalOrder()
    {
        while (DisposalOrder.TryDequeue(out _)) { }
    }

    [IsManager]
    private sealed class OtherManager
    {
        public OtherManager(ManagerBag managers) { }
    }

    [IsManager]
    [RequiresManager(typeof(OtherManager))]
    private sealed class RootManager
    {
        public RootManager(ManagerBag managers) => managers.Get<OtherManager>();
    }

    [IsManager]
    [RequiresManager(typeof(RootManager))]
    private sealed class DependentManager
    {
        public RootManager Root { get; }

        public DependentManager(ManagerBag managers) => Root = managers.Get<RootManager>();
    }

    [IsManager]
    [RequiresManager(typeof(RootManager), typeof(OtherManager))]
    private sealed class ListDependentManager
    {
        public RootManager Root { get; }

        public OtherManager Other { get; }

        public ListDependentManager(ManagerBag managers)
        {
            Root = managers.Get<RootManager>();
            Other = managers.Get<OtherManager>();
        }
    }

    [IsManager]
    [RequiresManager]
    private sealed class EmptyDependencyManager
    {
        public EmptyDependencyManager(ManagerBag managers) { }
    }

    [IsManager]
    [RequiresManager(null!)]
    private sealed class NullDependencyListManager
    {
        public NullDependencyListManager(ManagerBag managers) { }
    }

    [IsManager]
    [RequiresManager(typeof(OtherManager), null!)]
    private sealed class NullDependencyEntryManager
    {
        public NullDependencyEntryManager(ManagerBag managers) { }
    }

    [IsManager]
    [RequiresManager(typeof(OtherManager), typeof(OtherManager))]
    private sealed class RepeatedDependencyEntryManager
    {
        public RepeatedDependencyEntryManager(ManagerBag managers) { }
    }

#pragma warning disable SECS026, SECS028 // The bag rejects these managers itself, for assemblies that were built without the analyzer.
    [IsManager]
    [RequiresManager(typeof(RootManager))]
    private sealed class UndeclaredLookupManager
    {
        public UndeclaredLookupManager(ManagerBag managers) => managers.Get<OtherManager>();
    }

    [IsManager]
    private sealed class UndeclaredHooksManager
    {
        public UndeclaredHooksManager(ManagerBag managers) => managers.Get<Hooks>();
    }

    [IsManager]
    [RequiresManager(typeof(Hooks))]
    private sealed class ListeningManager
    {
        public ListeningManager(ManagerBag managers) => Hooks = managers.Get<Hooks>();

        public Hooks Hooks { get; }
    }

    [IsManager]
    [RequiresManager(typeof(OtherManager), typeof(Hooks))]
    private sealed class SecondListeningManager
    {
        public SecondListeningManager(ManagerBag managers) => Hooks = managers.Get<Hooks>();

        public Hooks Hooks { get; }
    }

    private sealed class NotAManager;

    [IsManager]
    private sealed class NoBagConstructorManager;

    [IsManager]
    private sealed class ObjectConstructorManager
    {
        public ObjectConstructorManager(object dependency) { }
    }
#pragma warning restore SECS026, SECS028

    [IsManager]
    [RequiresManager(typeof(NotAManager))]
    private sealed class MissingDependencyManager
    {
        public MissingDependencyManager(ManagerBag managers) { }
    }

    [IsManager]
    [RequiresManager(typeof(CycleB))]
    private sealed class CycleA
    {
        public CycleA(ManagerBag managers) { }
    }

    [IsManager]
    [RequiresManager(typeof(CycleA))]
    private sealed class CycleB
    {
        public CycleB(ManagerBag managers) { }
    }

    [IsManager]
    private sealed class DisposableManager : IDisposable
    {
        public DisposableManager(ManagerBag managers) { }

        public void Dispose() => DisposalOrder.Enqueue("root");
    }

    [IsManager]
    [RequiresManager(typeof(DisposableManager))]
    private sealed class DisposableDependentManager : IDisposable
    {
        public DisposableDependentManager(ManagerBag managers) => managers.Get<DisposableManager>();

        public void Dispose() => DisposalOrder.Enqueue("dependent");
    }

    [IsManager]
    [RequiresManager(typeof(DisposableManager))]
    private sealed class ThrowingDisposalManager : IDisposable
    {
        public ThrowingDisposalManager(ManagerBag managers) => managers.Get<DisposableManager>();

        public void Dispose() => throw new InvalidOperationException("disposal failed");
    }

    [IsManager]
    [RequiresManager(typeof(DisposableManager))]
    private sealed class ThrowingConstructorManager
    {
        public ThrowingConstructorManager(ManagerBag managers) => throw new InvalidOperationException("construction failed");
    }
}
