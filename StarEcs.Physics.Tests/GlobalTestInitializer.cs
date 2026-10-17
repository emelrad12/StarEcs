namespace StarEcs.Physics.Tests;

[TestClass]
public sealed class GlobalTestInitializer
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly ManualResetEventSlim StartupCompleted = new(false);
    private static readonly ManualResetEventSlim ShutdownRequested = new(false);
    private static Thread? _ownerThread;
    private static Exception? _startupFailure;
    private static Exception? _shutdownFailure;

    // StarEcs must be disposed on the thread that initialized it, and MSTest may run assembly cleanup on another thread.
    [AssemblyInitialize]
    public static void AssemblyInit(TestContext _)
    {
        _ownerThread = new Thread(RunOwnerThread) { IsBackground = true, Name = "StarEcs physics test owner" };
        _ownerThread.Start();
        if (!StartupCompleted.Wait(Timeout))
        {
            throw new TimeoutException("StarEcs test initialization timed out.");
        }

        if (_startupFailure is not null)
        {
            throw new InvalidOperationException("StarEcs test initialization failed.", _startupFailure);
        }
    }

    [AssemblyCleanup]
    public static void AssemblyCleanup()
    {
        ShutdownRequested.Set();
        if (_ownerThread is null || !_ownerThread.Join(Timeout))
        {
            throw new TimeoutException("StarEcs test shutdown timed out.");
        }

        if (_shutdownFailure is not null)
        {
            throw new InvalidOperationException("StarEcs test shutdown failed.", _shutdownFailure);
        }
    }

    private static void RunOwnerThread()
    {
        try
        {
            Ecs.Initialize(new EcsSettings { Assemblies = [typeof(GlobalTestInitializer).Assembly] });
        }
        catch (Exception exception)
        {
            _startupFailure = exception;
            return;
        }
        finally
        {
            StartupCompleted.Set();
        }

        ShutdownRequested.Wait();
        try
        {
            Ecs.Dispose();
        }
        catch (Exception exception)
        {
            _shutdownFailure = exception;
        }
    }
}
