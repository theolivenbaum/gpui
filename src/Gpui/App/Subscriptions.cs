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
        public bool Pending;
    }

    /// <summary>
    /// Adds a callback. If <paramref name="deferActivation"/> is given, the callback stays inactive
    /// until the deferred action it receives runs.
    /// </summary>
    public Subscription Insert(TKey key, TCallback callback, Action<Action<App>>? deferActivation = null)
    {
        ulong id = _nextId++;
        if (!_byKey.TryGetValue(key, out List<Entry>? list))
        {
            list = [];
            _byKey.Add(key, list);
        }
        var entry = new Entry(id, callback);
        list.Add(entry);
        if (deferActivation is not null)
        {
            entry.Active = false;
            entry.Pending = true;
            deferActivation(_ =>
            {
                if (entry.Pending)
                {
                    entry.Pending = false;
                    entry.Active = true;
                }
            });
        }
        // Weak, so a live subscription (e.g. a test's Observation stream) doesn't keep the registry, and with it the
        // app's callbacks, alive (Rust's weak keyed-subscriber handle).
        var registry = new WeakReference<SubscriberSet<TKey, TCallback>>(this);
        return new Subscription(() =>
        {
            entry.Active = false;
            entry.Pending = false;
            if (registry.TryGetTarget(out SubscriberSet<TKey, TCallback>? set) && set._byKey.TryGetValue(key, out List<Entry>? entries))
            {
                entries.Remove(entry);
                if (entries.Count == 0)
                {
                    set._byKey.Remove(key);
                }
            }
        });
    }

    public void RemoveKey(TKey key) => _byKey.Remove(key);

    public bool HasKey(TKey key) => _byKey.ContainsKey(key);

    /// <summary>How many callbacks are registered for <paramref name="key"/>, active or pending (for tests).</summary>
    public int Count(TKey key) => _byKey.TryGetValue(key, out List<Entry>? list) ? list.Count : 0;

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
                if (!entry.Pending)
                {
                    list.Remove(entry);
                }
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
