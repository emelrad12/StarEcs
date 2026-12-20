using System.Reflection;

namespace StarEcs.TestSupport;

/// <summary>
/// The APIs that run work on threads other than StarEcs scheduler threads, for the guards of worker-only threading spec C8: the .NET thread pool,
/// <see cref="Parallel"/>, starting tasks, timers, and constructing threads.
/// </summary>
public static class ThreadUseRules
{
    private static readonly Type[] BannedTypes = [typeof(ThreadPool), typeof(Parallel), typeof(Timer), typeof(TaskFactory), typeof(TaskFactory<>)];

    private static readonly string[] BannedTaskMembers = [nameof(Task.Run), nameof(Task.Delay), "get_Factory"];

    public static bool IsBanned(ILUse use) => use.Owner switch
    {
        var owner when BannedTypes.Contains(owner) => true,
        var owner when owner == typeof(Task) || owner == typeof(Task<>) => use.Member is { } member && BannedTaskMembers.Contains(member.Name),
        var owner when owner == typeof(TimeProvider) => use.Member?.Name == nameof(TimeProvider.CreateTimer),
        var owner when owner == typeof(Thread) => use.Member is ConstructorInfo,
        _ => false,
    };
}
