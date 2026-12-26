namespace Gpui.Scheduler;

/// <summary>
/// A <see cref="SynchronizationContext"/> that routes <c>await</c> continuations back through a
/// dispatcher, so async code resumes on the executor it started on.
/// </summary>
public sealed class DispatcherSynchronizationContext : SynchronizationContext
{
    private static readonly Action<object?> s_invoke = static state =>
    {
        var (callback, callbackState, context) = ((SendOrPostCallback, object?, DispatcherSynchronizationContext))state!;
        context.RunInline(callback, callbackState);
    };

    private readonly IDispatcher _dispatcher;
    private readonly ExecutorKind _kind;
    private readonly Priority _priority;
    private readonly SessionId _session;
    private readonly DedicatedThread? _thread;

    internal DispatcherSynchronizationContext(IDispatcher dispatcher, ExecutorKind kind, Priority priority, SessionId session, DedicatedThread? thread)
    {
        _dispatcher = dispatcher;
        _kind = kind;
        _priority = priority;
        _session = session;
        _thread = thread;
    }

    public override void Post(SendOrPostCallback d, object? state) => Queue(new Runnable(s_invoke, (d, state, this)));

    internal void Queue(Runnable runnable)
    {
        switch (_kind)
        {
            case ExecutorKind.Foreground:
                _dispatcher.DispatchOnMainThread(runnable, _priority, _session);
                break;
            case ExecutorKind.Background:
                _dispatcher.Dispatch(runnable, _priority);
                break;
            case ExecutorKind.Dedicated:
                _thread!.Post(runnable);
                break;
        }
    }

    public override void Send(SendOrPostCallback d, object? state) =>
        throw new NotSupportedException("GPUI executors never block on another thread.");

    public override SynchronizationContext CreateCopy() => this;

    internal void RunInline(SendOrPostCallback callback, object? state)
    {
        SynchronizationContext? previous = Current;
        SetSynchronizationContext(this);
        try
        {
            callback(state);
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    internal void RunInline(Action<object?> callback, object? state)
    {
        SynchronizationContext? previous = Current;
        SetSynchronizationContext(this);
        try
        {
            callback(state);
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }
}

internal enum ExecutorKind : byte
{
    Foreground,
    Background,
    /// <summary>A dedicated session's own thread (<see cref="DedicatedThread"/>).</summary>
    Dedicated,
}

/// <summary>Schedules <see cref="Task"/>s onto a dispatcher with the matching synchronization context.</summary>
internal sealed class DispatcherTaskScheduler : TaskScheduler
{
    private readonly DispatcherSynchronizationContext _context;
    private readonly Action<object?> _execute;
    private readonly Action<object?> _tryExecute;

    public DispatcherTaskScheduler(IDispatcher dispatcher, ExecutorKind kind, Priority priority, SessionId session = default, DedicatedThread? thread = null)
    {
        _context = new DispatcherSynchronizationContext(dispatcher, kind, priority, session, thread);
        _tryExecute = state => TryExecuteTask((Task)state!);
        _execute = state => _context.RunInline(_tryExecute, state);
    }

    public DispatcherSynchronizationContext Context => _context;

    protected override void QueueTask(Task task) => _context.Queue(new Runnable(_execute, task));

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

    protected override IEnumerable<Task> GetScheduledTasks() => [];
}

/// <summary>
/// Runs async work on the main (UI) thread. Continuations of awaited tasks resume on the
/// main thread. Work is always queued, never run synchronously from <see cref="Spawn(Func{Task})"/>.
/// Each executor is a foreground session (<see cref="Session"/>): its work runs in order.
/// </summary>
public sealed class ForegroundExecutor
{
    private readonly DispatcherTaskScheduler _scheduler;
    private readonly TaskFactory _factory;

    public ForegroundExecutor(IDispatcher dispatcher)
        : this(dispatcher, dispatcher.AllocateSessionId())
    {
    }

    /// <summary>An executor for an existing session (gpui_scheduler's <c>LocalExecutor::for_session</c>).</summary>
    public ForegroundExecutor(IDispatcher dispatcher, SessionId session)
    {
        Dispatcher = dispatcher;
        Session = session;
        _scheduler = new DispatcherTaskScheduler(dispatcher, ExecutorKind.Foreground, Priority.Medium, session);
        _factory = new TaskFactory(CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskContinuationOptions.None, _scheduler);
    }

    /// <summary>The executor of a dedicated session on a real dispatcher: its work runs on <paramref name="thread"/>.</summary>
    internal ForegroundExecutor(IDispatcher dispatcher, DedicatedThread thread)
    {
        Dispatcher = dispatcher;
        Session = dispatcher.AllocateSessionId();
        DedicatedThread = thread;
        _scheduler = new DispatcherTaskScheduler(dispatcher, ExecutorKind.Dedicated, Priority.Medium, Session, thread);
        _factory = new TaskFactory(CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskContinuationOptions.None, _scheduler);
    }

    /// <summary>The thread of a dedicated session (<see cref="BackgroundExecutor.SpawnDedicated{T}"/>), null otherwise.</summary>
    internal DedicatedThread? DedicatedThread { get; }

    public IDispatcher Dispatcher { get; }

    /// <summary>The foreground session this executor queues work in.</summary>
    public SessionId Session { get; }

    public bool IsTest => Dispatcher.IsTest;

    public SynchronizationContext SynchronizationContext => _scheduler.Context;

    public TaskScheduler TaskScheduler => _scheduler;

    public Task Spawn(Func<Task> work) => PendingTraces.Track(Dispatcher, DedicatedThread is null ? _factory.StartNew(work).Unwrap() : SpawnOnDedicatedThread(work));

    public Task<T> Spawn<T>(Func<Task<T>> work) => PendingTraces.Track(Dispatcher, DedicatedThread is null ? _factory.StartNew(work).Unwrap() : SpawnOnDedicatedThread(work));

    // A dedicated thread stays until every task spawned on it has completed (detached children included). The count is
    // taken before the work is queued, so the thread can't run out of work and exit before it is counted.
    private Task SpawnOnDedicatedThread(Func<Task> work)
    {
        DedicatedThread!.BeginWork();
        return ReleaseDedicatedThreadWhenDone(_factory.StartNew(work).Unwrap());
    }

    private Task<T> SpawnOnDedicatedThread<T>(Func<Task<T>> work)
    {
        DedicatedThread!.BeginWork();
        return ReleaseDedicatedThreadWhenDone(_factory.StartNew(work).Unwrap());
    }

    private TTask ReleaseDedicatedThreadWhenDone<TTask>(TTask task) where TTask : Task
    {
        task.ContinueWith(static (_, state) => ((DedicatedThread)state!).EndWork(), DedicatedThread, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    /// <summary>Configures work on a dedicated thread, or a fresh session in tests (gpui_scheduler's <c>LocalExecutor::dedicated</c>).</summary>
    public DedicatedBuilder Dedicated() => new(Dispatcher);

    /// <inheritdoc cref="DedicatedBuilder.Spawn{T}(Func{ForegroundExecutor, Task{T}})"/>
    public Task<T> SpawnDedicated<T>(Func<ForegroundExecutor, Task<T>> work) => Dedicated().Spawn(work);

    /// <inheritdoc cref="DedicatedBuilder.Spawn(Func{ForegroundExecutor, Task})"/>
    public Task SpawnDedicated(Func<ForegroundExecutor, Task> work) => Dedicated().Spawn(work);

    private TestDispatcher TestDispatcher =>
        Dispatcher as TestDispatcher ?? throw new InvalidOperationException("This method can only be called on a test executor.");

    /// <summary>
    /// Test executors only: drives the dispatcher until <paramref name="task"/> completes, without running this
    /// session's other tasks meanwhile (gpui_scheduler's <c>block_on</c>). Other sessions and background tasks run.
    /// </summary>
    public void BlockOn(Task task)
    {
        TestDispatcher.BlockUntil(task, Session, null);
        task.GetAwaiter().GetResult();
    }

    /// <inheritdoc cref="BlockOn(Task)"/>
    public T BlockOn<T>(Task<T> task)
    {
        BlockOn((Task)task);
        return task.Result;
    }

    /// <summary>
    /// Test executors only: runs <paramref name="body"/> as the blocked future (its awaits resume on the test
    /// thread in a session of its own, like a future polled inline) while this session's other tasks wait.
    /// </summary>
    public void BlockOn(Func<Task> body) => BlockOn(BlockedFutureFactory().StartNew(body).Unwrap());

    /// <inheritdoc cref="BlockOn(Func{Task})"/>
    public T BlockOn<T>(Func<Task<T>> body) => BlockOn(BlockedFutureFactory().StartNew(body).Unwrap());

    /// <summary>
    /// Test executors only: like <see cref="BlockOn(Task)"/>, but gives up after a random number of scheduler
    /// ticks (<see cref="TestDispatcher.SetTimeoutTicks"/>) or once <paramref name="timeout"/> of real time has
    /// passed while parked (gpui_scheduler's <c>block_with_timeout</c>). Returns whether the task completed; a
    /// task that timed out is not cancelled and can still be driven to completion.
    /// </summary>
    public bool BlockWithTimeout(TimeSpan timeout, Task task)
    {
        bool completed = TestDispatcher.BlockUntil(task, Session, timeout);
        if (completed)
        {
            task.GetAwaiter().GetResult();
        }
        return completed;
    }

    private TaskFactory BlockedFutureFactory()
    {
        TestDispatcher dispatcher = TestDispatcher;
        var scheduler = new DispatcherTaskScheduler(dispatcher, ExecutorKind.Foreground, Priority.Medium, dispatcher.AllocateSessionId());
        return new TaskFactory(CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskContinuationOptions.None, scheduler);
    }

    /// <summary>Queues a synchronous callback on the main thread.</summary>
    public void Post(Action<object?> callback, object? state)
    {
        if (DedicatedThread is null)
        {
            Dispatcher.DispatchOnMainThread(new Runnable(s => _scheduler.Context.RunInline(callback, s), state), Priority.Medium);
        }
        else
        {
            _scheduler.Context.Queue(new Runnable(s => _scheduler.Context.RunInline(callback, s), state));
        }
    }

    /// <summary>Completes after <paramref name="delay"/> of dispatcher time (virtual in tests).</summary>
    public ValueTask Timer(TimeSpan delay) => TimerSource.Start(Dispatcher, delay);

    public TimeSpan Now => Dispatcher.Now;
}

/// <summary>
/// Runs async work off the main thread. In tests it runs deterministically on the test thread.
/// </summary>
public sealed class BackgroundExecutor
{
    private readonly DispatcherTaskScheduler[] _schedulers;
    private readonly TaskFactory[] _factories;

    public BackgroundExecutor(IDispatcher dispatcher)
    {
        Dispatcher = dispatcher;
        _schedulers =
        [
            new DispatcherTaskScheduler(dispatcher, ExecutorKind.Background, Priority.High),
            new DispatcherTaskScheduler(dispatcher, ExecutorKind.Background, Priority.Medium),
            new DispatcherTaskScheduler(dispatcher, ExecutorKind.Background, Priority.Low),
        ];
        _factories = Array.ConvertAll(_schedulers, s => new TaskFactory(CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskContinuationOptions.None, s));
    }

    public IDispatcher Dispatcher { get; }

    public bool IsTest => Dispatcher.IsTest;

    public Task Spawn(Func<Task> work, Priority priority = Priority.Medium) =>
        PendingTraces.Track(Dispatcher, _factories[(int)priority].StartNew(work).Unwrap());

    public Task<T> Spawn<T>(Func<Task<T>> work, Priority priority = Priority.Medium) =>
        PendingTraces.Track(Dispatcher, _factories[(int)priority].StartNew(work).Unwrap());

    /// <summary>Configures work on a dedicated thread, or a fresh session in tests (gpui's <c>BackgroundExecutor::dedicated</c>).</summary>
    public DedicatedBuilder Dedicated() => new(Dispatcher);

    /// <inheritdoc cref="DedicatedBuilder.Spawn{T}(Func{ForegroundExecutor, Task{T}})"/>
    public Task<T> SpawnDedicated<T>(Func<ForegroundExecutor, Task<T>> work) => Dedicated().Spawn(work);

    /// <inheritdoc cref="DedicatedBuilder.Spawn(Func{ForegroundExecutor, Task})"/>
    public Task SpawnDedicated(Func<ForegroundExecutor, Task> work) => Dedicated().Spawn(work);

    /// <summary>Like <see cref="SpawnDedicated{T}"/>, requesting an OS scheduling priority (Rust's <c>spawn_dedicated_with_priority</c>).</summary>
    public Task<T> SpawnDedicatedWithPriority<T>(ThreadPriority priority, Func<ForegroundExecutor, Task<T>> work) =>
        Dedicated().Priority(priority).Spawn(work);

    /// <inheritdoc cref="SpawnDedicatedWithPriority{T}"/>
    public Task SpawnDedicatedWithPriority(ThreadPriority priority, Func<ForegroundExecutor, Task> work) =>
        Dedicated().Priority(priority).Spawn(work);

    /// <summary>
    /// Starts a dedicated session shared by everything spawned on the returned executor (gpui's
    /// <c>dedicated_executor</c>). For a single task or a named thread, use <see cref="Dedicated"/>.
    /// </summary>
    public DedicatedExecutor DedicatedExecutor() => Dedicated().Executor();

    /// <summary>Runs CPU-bound synchronous work in the background.</summary>
    public Task<T> Run<T>(Func<T> work, Priority priority = Priority.Medium) =>
        PendingTraces.Track(Dispatcher, _factories[(int)priority].StartNew(work));

    /// <summary>
    /// Runs synchronous work that may block, outside the background pool (gpui_scheduler's <c>spawn_blocking</c>).
    /// Cancelling <paramref name="cancellation"/> before the work starts skips it (the task is cancelled); work
    /// that has started runs to completion. The result is delivered back through the dispatcher, so awaiting
    /// it resumes on the awaiting executor. In tests the work runs on the test thread, queued like a background
    /// task, unless <see cref="AllowBlockingThreads"/> was called: a synchronous wait inside it for another task
    /// on the same dispatcher would then deadlock, so await dependencies first.
    /// </summary>
    public Task<T> SpawnBlocking<T>(Func<T> work, CancellationToken cancellation = default)
    {
        var job = new BlockingJob<T>(Dispatcher, work, cancellation);
        Dispatcher.DispatchBlocking(new Runnable(BlockingJob<T>.RunCallback, job));
        return PendingTraces.Track(Dispatcher, job.Completion.Task);
    }

    /// <summary>Test executors only: runs later <see cref="SpawnBlocking{T}"/> work on real threads (GPUI's <c>allow_blocking_threads</c>).</summary>
    public void AllowBlockingThreads() => TestDispatcher.AllowBlockingThreads();

    /// <summary>Test executors only: queues later <see cref="SpawnBlocking{T}"/> work on the test thread again (GPUI's <c>forbid_blocking_threads</c>).</summary>
    public void ForbidBlockingThreads() => TestDispatcher.ForbidBlockingThreads();

    /// <summary>True on the main thread (GPUI's <c>is_main_thread</c>); false inside background and blocking work, in tests too.</summary>
    public bool IsMainThread => Dispatcher.IsMainThread;

    public ValueTask Timer(TimeSpan delay) => TimerSource.Start(Dispatcher, delay);

    public TimeSpan Now => Dispatcher.Now;

    private TestDispatcher TestDispatcher =>
        Dispatcher as TestDispatcher ?? throw new InvalidOperationException("This method can only be called on a test executor.");

    /// <summary>Test executors only: lets blocking on a task park, waiting for outside work (GPUI's <c>allow_parking</c>).</summary>
    public void AllowParking() => TestDispatcher.AllowParking();

    /// <summary>Test executors only: makes parking fail again (GPUI's <c>forbid_parking</c>).</summary>
    public void ForbidParking() => TestDispatcher.ForbidParking();

    /// <summary>Test executors only: runs queued work until none is runnable (GPUI's <c>run_until_parked</c>).</summary>
    [Obsolete("Deprecated upstream (gpui 2769a90): an executor can reach any thread, but this only works on the test's own; use cx.RunUntilParked() on the test context.")]
    public void RunUntilParked() => TestDispatcher.RunUntilParked();

    /// <summary>Test executors only: advances the virtual clock, firing due timers (GPUI's <c>advance_clock</c>).</summary>
    [Obsolete("Deprecated upstream (gpui 2769a90): use cx.AdvanceClock(duration) on the test context.")]
    public void AdvanceClock(TimeSpan duration) => TestDispatcher.AdvanceClock(duration);
}

/// <summary>One <see cref="BackgroundExecutor.SpawnBlocking{T}"/> call: runs the work, then completes the task from a background runnable.</summary>
internal sealed class BlockingJob<T>(IDispatcher dispatcher, Func<T> work, CancellationToken cancellation)
{
    public static readonly Action<object?> RunCallback = static state => ((BlockingJob<T>)state!).Run();

    private static readonly Action<object?> s_complete = static state => ((BlockingJob<T>)state!).Complete();

    private T? _result;
    private Exception? _error;
    private bool _cancelled;

    public TaskCompletionSource<T> Completion { get; } = new();

    private void Run()
    {
        if (cancellation.IsCancellationRequested)
        {
            _cancelled = true;
        }
        else
        {
            try
            {
                _result = work();
            }
            catch (Exception error)
            {
                _error = error;
            }
        }
        // Hand the outcome back through the dispatcher, so continuations run where awaiting code expects them
        // (and, in tests, on the test thread in dispatcher order).
        dispatcher.Dispatch(new Runnable(s_complete, this), Priority.High);
    }

    private void Complete()
    {
        if (_cancelled)
        {
            Completion.TrySetCanceled(cancellation);
        }
        else if (_error is { } error)
        {
            Completion.TrySetException(error);
        }
        else
        {
            Completion.TrySetResult(_result!);
        }
    }
}

/// <summary>Records where tasks were spawned on test dispatchers that capture pending traces.</summary>
internal static class PendingTraces
{
    public static TTask Track<TTask>(IDispatcher dispatcher, TTask task) where TTask : Task
    {
        if (dispatcher is TestDispatcher { CapturePendingTraces: true } test && !task.IsCompleted)
        {
            test.TrackPending(task, new System.Diagnostics.StackTrace(2, true));
        }
        return task;
    }
}
