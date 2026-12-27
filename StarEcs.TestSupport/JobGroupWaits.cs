using StarEcs.Scheduling;

namespace StarEcs.TestSupport;

public static class JobGroupWaits
{
    /// <summary>Returns once <paramref name="group"/> takes no more jobs, which is when a thread that closes it begins to wait for the jobs it has.</summary>
    public static void WaitUntilClosed(this JobGroup group)
    {
        try
        {
            while (true)
            {
                group.ThrowIfClosed();
                Thread.Yield();
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
