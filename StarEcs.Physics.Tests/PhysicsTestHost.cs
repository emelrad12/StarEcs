using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StarEcs.Physics.SchemaFixtures;

namespace StarEcs.Physics.Tests;

/// <summary>
/// Initializes StarEcs once for the assembly, on an owner thread that also disposes it. Before that, it initializes StarEcs once with the schema fixtures,
/// whose archetypes include two body groups each, and keeps the failure for <see cref="BodyGroupsTest"/>: StarEcs is initialized once per process, so a
/// schema that must fail can only be tried before the real one.
/// </summary>
[TestClass]
public sealed class PhysicsTestHost
{
    private static readonly BlockingCollection<Action> OwnerActions = [];
    private static readonly ManualResetEventSlim StartupCompleted = new(false);
    private static Thread? _ownerThread;
    private static Exception? _startupFailure;
    private static Exception? _shutdownFailure;
    private static int _cleanupStarted;

    /// <summary>What initializing StarEcs with the schema fixtures threw, or null if it did not throw.</summary>
    internal static Exception? TwoBodyGroupsFailure { get; private set; }

    /// <summary>The settings StarEcs is initialized with for the tests.</summary>
    internal static EcsSettings Settings => new() { Assemblies = [typeof(PhysicsSpace).Assembly, typeof(PhysicsTestHost).Assembly] };

    /// <summary>
    /// Runs <paramref name="action"/> on the thread that initialized StarEcs, which alone may dispose and initialize it again, and waits for it. Only a
    /// <see cref="DoNotParallelizeAttribute"/> test may use it to reinitialize StarEcs, and it must leave StarEcs initialized as it found it.
    /// </summary>
    internal static void RunOnOwner(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        OwnerActions.Add(() =>
        {
            try
            {
                action();
                completion.SetResult();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        });
        completion.Task.GetAwaiter().GetResult();
    }

    [AssemblyInitialize]
    public static void Initialize(TestContext _)
    {
        _ownerThread = new Thread(RunOwnerThread) { IsBackground = true, Name = "StarEcs physics test owner" };
        _ownerThread.Start();
        if (!StartupCompleted.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("StarEcs physics test initialization timed out.");
        if (_startupFailure is not null) throw new InvalidOperationException("StarEcs physics test initialization failed.", _startupFailure);
    }

    [AssemblyCleanup]
    public static void Cleanup()
    {
        if (Interlocked.Exchange(ref _cleanupStarted, 1) != 0) return;
        OwnerActions.CompleteAdding();
        if (_ownerThread is null || !_ownerThread.Join(TimeSpan.FromSeconds(30))) throw new TimeoutException("StarEcs physics test shutdown timed out.");
        StartupCompleted.Dispose();
        OwnerActions.Dispose();
        if (_shutdownFailure is not null) throw new InvalidOperationException("StarEcs physics test shutdown failed.", _shutdownFailure);
    }

    private static void RunOwnerThread()
    {
        try
        {
            TwoBodyGroupsFailure = TryInitialize(typeof(PhysicsSpace).Assembly, typeof(RigidParticle).Assembly);
            Ecs.Initialize(Settings);
        }
        catch (Exception exception)
        {
            _startupFailure = exception;
        }
        finally
        {
            StartupCompleted.Set();
        }

        if (_startupFailure is not null) return;
        try
        {
            foreach (Action action in OwnerActions.GetConsumingEnumerable()) action();
            Ecs.Dispose();
        }
        catch (Exception exception)
        {
            _shutdownFailure = exception;
        }
    }

    private static Exception? TryInitialize(params System.Reflection.Assembly[] assemblies)
    {
        try
        {
            Ecs.Initialize(new EcsSettings { Assemblies = assemblies });
        }
        catch (Exception exception)
        {
            return exception;
        }

        Ecs.Dispose();
        return null;
    }
}
