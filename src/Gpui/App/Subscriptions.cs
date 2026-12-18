namespace Gpui;

/// <summary>
/// Keeps an observer or event listener registered. Dispose to unregister. Listeners are also
/// removed when the entities they involve are released.
/// </summary>
public sealed class Subscription : IDisposable
{
    private Action? _unsubscribe;

    internal Subscription(Action unsubscribe) => _unsubscribe = unsubscribe;

    public static Subscription Empty { get; } = new(() => { });

    public void Dispose()
    {
        Action? unsubscribe = Interlocked.Exchange(ref _unsubscribe, null);
        unsubscribe?.Invoke();
    }

    /// <summary>Keeps the subscription for the lifetime of the entities involved.</summary>
    public void Detach() => _unsubscribe = null;
}

/// <summary>
/// Callbacks keyed by emitter. A callback returning false is removed. Safe against
/// mutation during iteration: callbacks added while notifying run from the next notification.
/// </summary>
internal sealed class SubscriberSet<TKey, TCallback> where TKey : notnull
{
    private readonly Dictionary<TKey, List<Entry>> _byKey = [];
    private ulong _nextId;

    private sealed class Entry(ulong id, TCallback callback)
    {
        public ulong Id { get; } = id;
        public TCallback Callback { get; } = callback;
        public bool Active = true;
    }

    public Subscription Insert(TKey key, TCallback callback)
    {
        ulong id = _nextId++;
        if (!_byKey.TryGetValue(key, out List<Entry>? list))
        {
            list = [];
            _byKey.Add(key, list);
        }
        var entry = new Entry(id, callback);
        list.Add(entry);
        return new Subscription(() =>
        {
            entry.Active = false;
            if (_byKey.TryGetValue(key, out List<Entry>? entries))
            {
                entries.Remove(entry);
                if (entries.Count == 0)
                {
                    _byKey.Remove(key);
                }
            }
        });
    }

    public void RemoveKey(TKey key) => _byKey.Remove(key);

    public bool HasKey(TKey key) => _byKey.ContainsKey(key);

    /// <summary>Invokes callbacks for <paramref name="key"/>; removes those returning false.</summary>
    public void Retain(TKey key, Func<TCallback, bool> invoke)
    {
        if (!_byKey.TryGetValue(key, out List<Entry>? list))
        {
            return;
        }
        // Snapshot so callbacks can subscribe/unsubscribe while we iterate.
        Entry[] snapshot = [.. list];
        foreach (Entry entry in snapshot)
        {
            if (!entry.Active)
            {
                continue;
            }
            if (!invoke(entry.Callback))
            {
                entry.Active = false;
                list.Remove(entry);
            }
        }
        if (list.Count == 0)
        {
            _byKey.Remove(key);
        }
    }
}
