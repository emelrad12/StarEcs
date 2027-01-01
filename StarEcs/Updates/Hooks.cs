namespace StarEcs;

/// <summary>The base of the three kinds of hook. A hook implements one of those, never this.</summary>
public interface IHook;

/// <summary>A hook whose value says what happened. Its listeners get that value.</summary>
public interface IHookWithData : IHook;

/// <summary>A hook that says only that something happened.</summary>
public interface IHookWithoutData : IHook;

/// <summary>A hook that publishing only marks. Its listeners run once when somebody triggers it, however often it was published.</summary>
public interface IOneShotEventHook : IHookWithoutData;

/// <summary>
/// Who listens to which hook. A hook is a type, the one the compiler sees where it is published. Publishing runs its listeners on the publishing thread before
/// it returns, in no promised order, so listeners of a hook that several threads publish guard their own state. A program has one, <see cref="Ecs.Hooks"/>;
/// only a test makes its own.
/// </summary>
public sealed class Hooks : HostManager
{
    private static int _hookTypes;

    private readonly Lock _sync = new();

    // Indexed by hook type. Growing replaces the array and keeps the channels in it, so reading needs no lock.
    private Channel?[] _channels = [];

    public void Subscribe<THook>(Action<THook> handler) where THook : IHookWithData => Add(HookType<THook>.Id, handler);

    public void Subscribe<THook>(Action handler) where THook : IHookWithoutData => Add(HookType<THook>.Id, handler);

    public void Unsubscribe<THook>(Action<THook> handler) where THook : IHookWithData => Remove(HookType<THook>.Id, handler);

    public void Unsubscribe<THook>(Action handler) where THook : IHookWithoutData => Remove(HookType<THook>.Id, handler);

    /// <summary>Runs the hook's listeners with <paramref name="hook"/> before it returns.</summary>
    public void Publish<THook>(THook hook) where THook : IHookWithData
    {
        if (Find(HookType<THook>.Id) is { } channel) ((Action<THook>?)Volatile.Read(ref channel.Listeners))?.Invoke(hook);
    }

    /// <summary>Runs the hook's listeners before it returns. A <see cref="IOneShotEventHook"/> is only marked, for <see cref="TriggerOneShot{THook}"/>.</summary>
    public void Publish<THook>() where THook : IHookWithoutData
    {
        if (HookType<THook>.IsOneShot) Mark(GetOrAdd(HookType<THook>.Id));
        else if (Find(HookType<THook>.Id) is { } channel) Run(channel);
    }

    /// <summary>
    /// Runs the listeners once if the hook was published since the last trigger. They see what was written before the publishes that the trigger takes, and a
    /// publish that arrives while they run is kept for the next trigger.
    /// </summary>
    public void TriggerOneShot<THook>() where THook : IOneShotEventHook
    {
        if (Find(HookType<THook>.Id) is { } channel && Interlocked.Exchange(ref channel.Marked, 0) != 0) Run(channel);
    }

    private static void Run(Channel channel) => ((Action?)Volatile.Read(ref channel.Listeners))?.Invoke();

    // A one-shot hook may be published by every thread all the time, so one that is marked already is only read: writing it each time would move its cache line
    // from core to core. The barrier puts what this thread wrote before the publish ahead of that read. Without it, a trigger that takes the mark at this moment
    // could miss those writes, and no later trigger would see them.
    private static void Mark(Channel channel)
    {
        Interlocked.MemoryBarrier();
        if (Volatile.Read(ref channel.Marked) == 0) Volatile.Write(ref channel.Marked, 1);
    }

    private void Add(int hook, Delegate handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Channel channel = GetOrAdd(hook);
        lock (_sync) Volatile.Write(ref channel.Listeners, Delegate.Combine(channel.Listeners, handler));
    }

    private void Remove(int hook, Delegate handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (Find(hook) is not { } channel) return;
        lock (_sync) Volatile.Write(ref channel.Listeners, Delegate.Remove(channel.Listeners, handler));
    }

    private Channel? Find(int hook)
    {
        Channel?[] channels = Volatile.Read(ref _channels);
        return hook < channels.Length ? Volatile.Read(ref channels[hook]) : null;
    }

    private Channel GetOrAdd(int hook) => Find(hook) ?? Create(hook);

    private Channel Create(int hook)
    {
        lock (_sync)
        {
            if (hook >= _channels.Length)
            {
                var grown = new Channel?[Math.Max(hook + 1, _channels.Length * 2)];
                _channels.CopyTo(grown, 0);
                Volatile.Write(ref _channels, grown);
            }

            return _channels[hook] ??= new Channel();
        }
    }

    private static class HookType<THook> where THook : IHook
    {
        internal static readonly int Id = Interlocked.Increment(ref _hookTypes) - 1;
        internal static readonly bool IsOneShot = typeof(IOneShotEventHook).IsAssignableFrom(typeof(THook));
    }

    private sealed class Channel
    {
        internal Delegate? Listeners;
        internal int Marked;
    }
}
