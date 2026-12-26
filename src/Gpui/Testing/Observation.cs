namespace Gpui.Testing;

/// <summary>
/// A stream of items an entity produced (its notifications or events) that unsubscribes when disposed (Rust's
/// <c>gpui::Observation</c>). Items buffer until read; once the entity is released or the app quits, the buffered
/// items stay readable and the stream then ends. Read it on the foreground executor: with
/// <c>await foreach</c>, <see cref="WaitToReadAsync"/> and <see cref="TryRead"/>, or <see cref="TryRead"/> alone to
/// take what is ready now (Rust's <c>next().now_or_never()</c>).
/// </summary>
public sealed class Observation<T> : IAsyncEnumerable<T>, IDisposable
{
    private readonly Queue<T> _items = new();
    private readonly List<Subscription> _subscriptions = [];
    private TaskCompletionSource<bool>? _waiter;
    private bool _completed;

    internal Observation()
    {
    }

    /// <summary>Whether the stream has ended: no item is buffered and none will come (Rust's <c>FusedStream::is_terminated</c>).</summary>
    public bool IsTerminated => _completed && _items.Count == 0;

    internal void Own(Subscription subscription) => _subscriptions.Add(subscription);

    internal void Push(T item)
    {
        if (_completed)
        {
            return;
        }
        _items.Enqueue(item);
        Wake(true);
    }

    /// <summary>Ends the stream after the buffered items, and drops the subscriptions feeding it.</summary>
    internal void Complete()
    {
        if (_completed)
        {
            return;
        }
        _completed = true;
        DropSubscriptions();
        Wake(_items.Count > 0);
    }

    /// <summary>Takes the next buffered item, if any.</summary>
    public bool TryRead(out T item) => _items.TryDequeue(out item!);

    /// <summary>Completes with <see langword="true"/> once an item is buffered, or <see langword="false"/> once the stream ends.</summary>
    public Task<bool> WaitToReadAsync(CancellationToken cancellation = default)
    {
        if (_items.Count > 0)
        {
            return Task.FromResult(true);
        }
        if (_completed)
        {
            return Task.FromResult(false);
        }
        // Completed inline: awaits that captured the foreground context are posted back to it (in dispatcher order),
        // while combinators such as Task.WhenAny complete without a hop through the thread pool.
        _waiter ??= new TaskCompletionSource<bool>();
        return cancellation.CanBeCanceled ? _waiter.Task.WaitAsync(cancellation) : _waiter.Task;
    }

    public async IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        while (await WaitToReadAsync(cancellationToken))
        {
            while (TryRead(out T item))
            {
                yield return item;
            }
        }
    }

    /// <summary>Unsubscribes; buffered items stay readable and the stream then ends.</summary>
    public void Dispose() => Complete();

    private void Wake(bool result)
    {
        TaskCompletionSource<bool>? waiter = _waiter;
        _waiter = null;
        waiter?.TrySetResult(result);
    }

    private void DropSubscriptions()
    {
        foreach (Subscription subscription in _subscriptions)
        {
            subscription.Dispose();
        }
        _subscriptions.Clear();
    }
}
