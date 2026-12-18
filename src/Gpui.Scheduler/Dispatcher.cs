namespace Gpui.Scheduler;

/// <summary>Queue priority for background work. Higher priorities are picked more often.</summary>
public enum Priority : byte
{
    High,
    Medium,
    Low,
}

public static class PriorityExtensions
{
    /// <summary>Relative selection weight, matching the Rust scheduler.</summary>
    public static int Weight(this Priority priority) => priority switch
    {
        Priority.High => 60,
        Priority.Medium => 30,
        Priority.Low => 10,
    };
}

/// <summary>A unit of work. Uses a state object instead of a closure so callers can avoid allocations.</summary>
public readonly record struct Runnable(Action<object?> Callback, object? State)
{
    public void Run() => Callback(State);
}

/// <summary>
/// Native dispatch primitives that GPUI's executors are built on. Each platform provides
/// one; tests use <see cref="TestDispatcher"/>. All members are thread-safe.
/// </summary>
public interface IDispatcher
{
    /// <summary>True when called on the thread that owns the app (the UI thread).</summary>
    bool IsMainThread { get; }

    /// <summary>True for the deterministic test dispatcher.</summary>
    bool IsTest { get; }

    /// <summary>Monotonic time since the dispatcher was created. Virtual in tests.</summary>
    TimeSpan Now { get; }

    /// <summary>Runs work off the main thread.</summary>
    void Dispatch(Runnable runnable, Priority priority);

    /// <summary>Queues work for the main thread. Never runs it synchronously.</summary>
    void DispatchOnMainThread(Runnable runnable, Priority priority);

    /// <summary>Runs work on a background thread after <paramref name="delay"/>.</summary>
    void DispatchAfter(TimeSpan delay, Runnable runnable);
}
