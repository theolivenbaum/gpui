using System.Collections.Concurrent;

namespace Gpui.Util.Pooling;

/// <summary>Objects that can be reset to a pristine state before reuse.</summary>
public interface IResettable
{
    void Reset();
}

/// <summary>
/// A bounded, thread-safe object pool. The first slot is checked lock-free before
/// falling back to a concurrent bag, which keeps the common single-threaded case fast.
/// </summary>
public sealed class ObjectPool<T>(Func<T> factory, int maxRetained = 64) where T : class
{
    private T? _fast;
    private readonly ConcurrentBag<T> _items = [];
    private int _count;

    public T Rent()
    {
        T? item = Interlocked.Exchange(ref _fast, null);
        if (item is not null)
        {
            return item;
        }
        if (_items.TryTake(out item))
        {
            Interlocked.Decrement(ref _count);
            return item;
        }
        return factory();
    }

    public void Return(T item)
    {
        if (item is IResettable resettable)
        {
            resettable.Reset();
        }
        if (Interlocked.CompareExchange(ref _fast, item, null) is null)
        {
            return;
        }
        if (Interlocked.Increment(ref _count) <= maxRetained)
        {
            _items.Add(item);
        }
        else
        {
            Interlocked.Decrement(ref _count);
        }
    }

    /// <summary>Rents an object and returns it when the lease is disposed.</summary>
    public Lease RentScoped() => new(this, Rent());

    public readonly struct Lease(ObjectPool<T> pool, T value) : IDisposable
    {
        public T Value { get; } = value;

        public void Dispose() => pool.Return(Value);
    }
}

/// <summary>Shared pools for common collection types.</summary>
public static class Pools
{
    public static ObjectPool<List<T>> ListPool<T>() => ListPools<T>.Instance;

    private static class ListPools<T>
    {
        public static readonly ObjectPool<List<T>> Instance = new(() => new List<T>(16));
    }
}
