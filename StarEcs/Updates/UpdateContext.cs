using System.Collections.Concurrent;

namespace StarEcs;

public sealed class UpdateContext
{
    private readonly ConcurrentDictionary<Type, object> _values = new();

    public void Set<T>(T value) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        _values[typeof(T)] = value;
    }

    public T Get<T>() where T : notnull => TryGet<T>(out var value) ? value : throw new KeyNotFoundException($"No update context value of type {typeof(T)} is present.");

    public bool TryGet<T>(out T value) where T : notnull
    {
        if (_values.TryGetValue(typeof(T), out var stored))
        {
            value = (T)stored;
            return true;
        }

        value = default!;
        return false;
    }
}
