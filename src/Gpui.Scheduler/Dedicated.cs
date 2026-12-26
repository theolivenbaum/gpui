namespace Gpui.Scheduler;

/// <summary>
/// OS scheduling policy for a dedicated thread (gpui_scheduler's <c>ThreadPriority</c>), ignored by the test dispatcher and
/// by platforms that don't support the requested policy.
/// </summary>
public enum ThreadPriority : byte
{
    /// <summary>The platform default.</summary>
    Normal,
    /// <summary>Realtime scheduling for latency-sensitive audio processing.</summary>
    High,
    /// <summary>Work that directly affects input or rendering latency.</summary>
    UserInteractive,
    /// <summary>Long-lived work that can yield to interactive tasks.</summary>
    Utility,
}

public static class ThreadPriorityExtensions
{
    /// <summary>The thread priority for a queue priority (Rust's <c>impl From&lt;Priority&gt; for ThreadPriority</c>).</summary>
    public static ThreadPriority ToThreadPriority(this Priority priority) => priority switch
    {
        Priority.High => ThreadPriority.UserInteractive,
        Priority.Medium => ThreadPriority.Normal,
        Priority.Low => ThreadPriority.Utility,
    };
}

/// <summary>Options for dedicated work, set through <see cref="DedicatedBuilder"/> (gpui_scheduler's <c>DedicatedOptions</c>).</summary>
/// <param name="Name">The name of the thread the work runs on; without one the thread is named after its session.</param>
/// <param name="Priority">The scheduling priority of the dedicated thread.</param>
public readonly record struct DedicatedOptions(string? Name, ThreadPriority Priority);

/// <summary>
/// Configures dedicated work before spawning it (gpui_scheduler's <c>DedicatedBuilder</c>), from
/// <see cref="BackgroundExecutor.Dedicated"/> or <see cref="ForegroundExecutor.Dedicated"/>. Nothing starts until
/// <see cref="Spawn{T}(Func{ForegroundExecutor, Task{T}})"/> or <see cref="Executor"/> is called.
/// </summary>
public readonly record struct DedicatedBuilder
{
    private readonly IDispatcher _dispatcher;

    internal DedicatedBuilder(IDispatcher dispatcher) => _dispatcher = dispatcher;

    public DedicatedOptions Options { get; init; }

    /// <summary>Names the thread the work runs on (debuggers, profilers, crash reports). The test dispatcher ignores it.</summary>
    public DedicatedBuilder Name(string name) => this with { Options = Options with { Name = name } };

    /// <summary>Sets the scheduling priority of the dedicated thread.</summary>
    public DedicatedBuilder Priority(ThreadPriority priority) => this with { Options = Options with { Priority = priority } };

    /// <summary>Sets the thread priority for a queue priority (<see cref="ThreadPriorityExtensions.ToThreadPriority"/>).</summary>
    public DedicatedBuilder Priority(Priority priority) => Priority(priority.ToThreadPriority());

    /// <summary>
    /// Runs <paramref name="work"/> on a fresh session pinned to its own executor, which it receives: on a new OS thread
    /// on real dispatchers (shared only with work spawned on that executor, so blocking calls there disturb nothing
    /// else), or on the deterministic loop of the test dispatcher. The thread exits once every task spawned on the
    /// executor has completed. Awaiting the result yields the work's result.
    /// </summary>
    public Task<T> Spawn<T>(Func<ForegroundExecutor, Task<T>> work)
    {
        ForegroundExecutor executor = DedicatedSession.Start(_dispatcher, Options);
        return executor.Spawn(() => work(executor));
    }

    /// <inheritdoc cref="Spawn{T}(Func{ForegroundExecutor, Task{T}})"/>
    public Task Spawn(Func<ForegroundExecutor, Task> work)
    {
        ForegroundExecutor executor = DedicatedSession.Start(_dispatcher, Options);
        return executor.Spawn(() => work(executor));
    }

    /// <summary>Starts a long-lived <see cref="Gpui.Scheduler.DedicatedExecutor"/> with these options.</summary>
    public DedicatedExecutor Executor() => new(DedicatedSession.Start(_dispatcher, Options));
}

/// <summary>
/// A long-lived handle to one dedicated session (gpui_scheduler's <c>DedicatedExecutor</c>): everything spawned on it runs
/// on that session's single thread, never on the background pool. Use it when tasks rely on thread-local state across
/// spawns, or when per-thread setup is costly enough to pay once. Disposing it (or losing every reference to it) ends
/// the session: queued and later spawns complete as cancelled, and the thread exits once running work is done.
/// </summary>
public sealed class DedicatedExecutor : IDisposable
{
    private readonly ForegroundExecutor _executor;
    private int _disposed;

    internal DedicatedExecutor(ForegroundExecutor executor)
    {
        _executor = executor;
        // The handle keeps the thread alive between spawns, as the session's receive loop does in Rust.
        executor.DedicatedThread?.BeginWork();
    }

    ~DedicatedExecutor() => End();

    /// <summary>Starts a dedicated session on <paramref name="executor"/>'s dispatcher (Rust's <c>DedicatedExecutor::new</c>).</summary>
    public static DedicatedExecutor Create(BackgroundExecutor executor) => executor.Dedicated().Executor();

    /// <summary>Spawns work onto the dedicated session's thread.</summary>
    public Task Spawn(Func<Task> work) =>
        IsDisposed ? Task.FromCanceled(new CancellationToken(true)) : _executor.Spawn(() => IsDisposed ? Task.FromCanceled(new CancellationToken(true)) : work());

    /// <inheritdoc cref="Spawn(Func{Task})"/>
    public Task<T> Spawn<T>(Func<Task<T>> work) =>
        IsDisposed ? Task.FromCanceled<T>(new CancellationToken(true)) : _executor.Spawn(() => IsDisposed ? Task.FromCanceled<T>(new CancellationToken(true)) : work());

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Dispose()
    {
        End();
        GC.SuppressFinalize(this);
    }

    private void End()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _executor.DedicatedThread?.EndWork();
        }
    }
}

/// <summary>Creates the executor of a dedicated session (gpui_scheduler's <c>spawn_dedicated_thread_with</c>).</summary>
internal static class DedicatedSession
{
    private static long s_nextThreadSession;

    public static ForegroundExecutor Start(IDispatcher dispatcher, DedicatedOptions options)
    {
        if (dispatcher.IsTest)
        {
            // TestScheduler::spawn_dedicated: a fresh local session driven by the test loop alongside everything else,
            // so runs stay deterministic. Thread options are ignored.
            return new ForegroundExecutor(dispatcher);
        }
        long session = Interlocked.Increment(ref s_nextThreadSession);
        string name = options.Name ?? $"spawn_dedicated session {session}";
        return new ForegroundExecutor(dispatcher, new DedicatedThread(name, options.Priority, SpawnThread));
    }

    /// <summary>
    /// Starts a dedicated session's run loop <paramref name="body"/> on a fresh thread without waiting for it, the spawner
    /// the session is started with (upstream 818683e: thread spawning is no longer a dispatcher method, so the test
    /// dispatcher doesn't implement it by throwing). <see cref="ThreadPriority.High"/> maps to the highest .NET thread
    /// priority (Rust's Linux dispatcher asks for SCHED_FIFO, which needs privileges either way); the others keep the
    /// default, as on Linux in Rust.
    /// </summary>
    internal static void SpawnThread(string name, ThreadPriority priority, Action body)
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

/// <summary>
/// The run loop of a dedicated session on real dispatchers: a queue drained by one thread
/// (started through the spawner it's given, <see cref="DedicatedSession.SpawnThread"/>). The thread starts with the first queued work and exits when the
/// queue is empty and no task spawned on the session's executor is still running (Rust's loop ends once the last
/// runnable sender is dropped); work queued after that starts a new thread.
/// </summary>
internal sealed class DedicatedThread(string name, ThreadPriority priority, Action<string, ThreadPriority, Action> spawnThread)
{
    private readonly Queue<Runnable> _queue = new();
    private readonly object _lock = new();
    private int _outstanding;
    private bool _running;

    /// <summary>Called before a task is spawned on the session: the thread stays until <see cref="EndWork"/>.</summary>
    public void BeginWork()
    {
        lock (_lock)
        {
            _outstanding++;
        }
    }

    public void EndWork()
    {
        lock (_lock)
        {
            _outstanding--;
            Monitor.PulseAll(_lock);
        }
    }

    public void Post(Runnable runnable)
    {
        bool start;
        lock (_lock)
        {
            _queue.Enqueue(runnable);
            start = !_running;
            _running = true;
            Monitor.PulseAll(_lock);
        }
        if (start)
        {
            spawnThread(name, priority, Run);
        }
    }

    private void Run()
    {
        while (true)
        {
            Runnable next;
            lock (_lock)
            {
                while (_queue.Count == 0)
                {
                    if (_outstanding <= 0)
                    {
                        _running = false;
                        return;
                    }
                    Monitor.Wait(_lock);
                }
                next = _queue.Dequeue();
            }
            next.Run();
        }
    }
}
