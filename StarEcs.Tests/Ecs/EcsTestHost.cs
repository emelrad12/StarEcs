using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Concurrent;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class EcsTestHost
{
    private static readonly BlockingCollection<Action> OwnerActions = [];
    private static readonly ManualResetEventSlim StartupCompleted = new(false);
    private static Thread? _ownerThread;
    private static Exception? _startupFailure;
    private static Exception? _shutdownFailure;
    private static EcsLifetime? _lifetime;
    private static int _cleanupStarted;

    [AssemblyInitialize]
    public static void Initialize(TestContext _)
    {
        _ownerThread = new Thread(RunOwnerThread)
        {
            IsBackground = true,
            Name = "StarEcs test owner",
        };
        _ownerThread.Start();

        if (!StartupCompleted.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("StarEcs test initialization timed out.");
        }

        if (_startupFailure is not null)
        {
            throw new InvalidOperationException("StarEcs test initialization failed.", _startupFailure);
        }
    }

    [AssemblyCleanup]
    public static void Cleanup()
    {
        if (Interlocked.Exchange(ref _cleanupStarted, 1) != 0)
        {
            return;
        }

        OwnerActions.CompleteAdding();
        if (_ownerThread is null || !_ownerThread.Join(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("StarEcs test shutdown timed out.");
        }

        StartupCompleted.Dispose();
        OwnerActions.Dispose();
        if (_shutdownFailure is not null)
        {
            throw new InvalidOperationException("StarEcs test shutdown failed.", _shutdownFailure);
        }
    }

    internal static T RunOnOwner<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        OwnerActions.Add(() =>
        {
            try
            {
                completion.SetResult(action());
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        });
        return completion.Task.GetAwaiter().GetResult();
    }

    private static void RunOwnerThread()
    {
        try
        {
            _lifetime = global::StarEcs.Ecs.Initialize();
        }
        catch (Exception exception)
        {
            _startupFailure = exception;
        }
        finally
        {
            StartupCompleted.Set();
        }

        if (_startupFailure is not null)
        {
            return;
        }

        try
        {
            foreach (var action in OwnerActions.GetConsumingEnumerable())
            {
                action();
            }

            _lifetime!.Dispose();
        }
        catch (Exception exception)
        {
            _shutdownFailure = exception;
        }
    }
}
