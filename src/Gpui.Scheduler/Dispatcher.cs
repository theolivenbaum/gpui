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

/// <summary>
/// Identifies a foreground session: the tasks of one foreground executor (one app). The test dispatcher keeps
/// each session's tasks in order and interleaves sessions (gpui_scheduler's <c>SessionId</c>).
/// </summary>
public readonly record struct SessionId(ulong Value)
{
    /// <summary>The session of main-thread work queued without one (platform callbacks).</summary>
    public static SessionId Default => default;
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

    /// <summary>
    /// Queues work for the main thread as part of <paramref name="session"/>, whose work keeps its order
    /// (gpui_scheduler's <c>schedule_local</c>). Real dispatchers have one main thread and ignore the session.
    /// </summary>
    void DispatchOnMainThread(Runnable runnable, Priority priority, SessionId session) => DispatchOnMainThread(runnable, priority);

    /// <summary>A new foreground session id (gpui_scheduler's <c>allocate_session_id</c>); real dispatchers have only one.</summary>
    SessionId AllocateSessionId() => SessionId.Default;

    /// <summary>
    /// Runs synchronous work that may block on a thread outside the background pool (gpui_scheduler's
    /// <c>schedule_blocking</c>; GPUI's separate blocking pool), so it cannot starve background tasks.
    /// </summary>
    void DispatchBlocking(Runnable runnable) =>
        Task.Factory.StartNew(static state => ((Runnable)state!).Run(), runnable, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>
    /// Starts a dedicated session's run loop <paramref name="body"/> on a fresh thread without waiting for it
    /// (gpui_scheduler's <c>spawn_dedicated_thread</c>). The default names the thread and maps
    /// <see cref="ThreadPriority.High"/> to the highest .NET thread priority (Rust's Linux dispatcher asks for SCHED_FIFO,
    /// which needs privileges either way); the other priorities keep the default, as on Linux in Rust.
    /// </summary>
    void SpawnDedicatedThread(string name, ThreadPriority priority, Action body)
    {
        var thread = new Thread(() => body())
        {
            Name = name,
            IsBackground = true,
            Priority = priority switch
            {
                ThreadPriority.High => System.Threading.ThreadPriority.Highest,
                ThreadPriority.Normal or ThreadPriority.UserInteractive or ThreadPriority.Utility => System.Threading.ThreadPriority.Normal,
            },
        };
        thread.Start();
    }
}
