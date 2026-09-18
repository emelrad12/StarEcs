using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace StarEcs.Tests.Ecs;

[TestClass]
public sealed class EcsTestHost
{
    private static readonly ManualResetEventSlim StartupCompleted = new(false);
    private static readonly ManualResetEventSlim ShutdownRequested = new(false);
    private static Thread? _ownerThread;
    private static Exception? _startupFailure;
    private static Exception? _shutdownFailure;
    private static EcsLifetime? _lifetime;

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
        ShutdownRequested.Set();
        if (_ownerThread is null || !_ownerThread.Join(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("StarEcs test shutdown timed out.");
        }

        StartupCompleted.Dispose();
        ShutdownRequested.Dispose();
        if (_shutdownFailure is not null)
        {
            throw new InvalidOperationException("StarEcs test shutdown failed.", _shutdownFailure);
        }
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

        ShutdownRequested.Wait();
        try
        {
            _lifetime!.Dispose();
        }
        catch (Exception exception)
        {
            _shutdownFailure = exception;
        }
    }
}
