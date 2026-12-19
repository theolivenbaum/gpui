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

    internal DispatcherSynchronizationContext(IDispatcher dispatcher, ExecutorKind kind, Priority priority)
    {
        _dispatcher = dispatcher;
        _kind = kind;
        _priority = priority;
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        var runnable = new Runnable(s_invoke, (d, state, this));
        switch (_kind)
        {
            case ExecutorKind.Foreground:
                _dispatcher.DispatchOnMainThread(runnable, _priority);
                break;
            case ExecutorKind.Background:
                _dispatcher.Dispatch(runnable, _priority);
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
}

/// <summary>Schedules <see cref="Task"/>s onto a dispatcher with the matching synchronization context.</summary>
internal sealed class DispatcherTaskScheduler : TaskScheduler
{
    private readonly IDispatcher _dispatcher;
    private readonly ExecutorKind _kind;
    private readonly Priority _priority;
    private readonly DispatcherSynchronizationContext _context;
    private readonly Action<object?> _execute;
    private readonly Action<object?> _tryExecute;

    public DispatcherTaskScheduler(IDispatcher dispatcher, ExecutorKind kind, Priority priority)
    {
        _dispatcher = dispatcher;
        _kind = kind;
        _priority = priority;
        _context = new DispatcherSynchronizationContext(dispatcher, kind, priority);
        _tryExecute = state => TryExecuteTask((Task)state!);
        _execute = state => _context.RunInline(_tryExecute, state);
    }

    public DispatcherSynchronizationContext Context => _context;

    protected override void QueueTask(Task task)
    {
        var runnable = new Runnable(_execute, task);
        switch (_kind)
        {
            case ExecutorKind.Foreground:
                _dispatcher.DispatchOnMainThread(runnable, _priority);
                break;
            case ExecutorKind.Background:
                _dispatcher.Dispatch(runnable, _priority);
                break;
        }
    }

    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

    protected override IEnumerable<Task> GetScheduledTasks() => [];
}

/// <summary>
/// Runs async work on the main (UI) thread. Continuations of awaited tasks resume on the
/// main thread. Work is always queued, never run synchronously from <see cref="Spawn(Func{Task})"/>.
/// </summary>
public sealed class ForegroundExecutor
{
    private readonly DispatcherTaskScheduler _scheduler;
    private readonly TaskFactory _factory;

    public ForegroundExecutor(IDispatcher dispatcher)
    {
        Dispatcher = dispatcher;
        _scheduler = new DispatcherTaskScheduler(dispatcher, ExecutorKind.Foreground, Priority.Medium);
        _factory = new TaskFactory(CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskContinuationOptions.None, _scheduler);
    }

    public IDispatcher Dispatcher { get; }

    public bool IsTest => Dispatcher.IsTest;

    public SynchronizationContext SynchronizationContext => _scheduler.Context;

    public TaskScheduler TaskScheduler => _scheduler;

    public Task Spawn(Func<Task> work) => _factory.StartNew(work).Unwrap();

    public Task<T> Spawn<T>(Func<Task<T>> work) => _factory.StartNew(work).Unwrap();

    /// <summary>Queues a synchronous callback on the main thread.</summary>
    public void Post(Action<object?> callback, object? state) =>
        Dispatcher.DispatchOnMainThread(new Runnable(s => _scheduler.Context.RunInline(callback, s), state), Priority.Medium);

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
        _factories[(int)priority].StartNew(work).Unwrap();

    public Task<T> Spawn<T>(Func<Task<T>> work, Priority priority = Priority.Medium) =>
        _factories[(int)priority].StartNew(work).Unwrap();

    /// <summary>Runs CPU-bound synchronous work in the background.</summary>
    public Task<T> Run<T>(Func<T> work, Priority priority = Priority.Medium) =>
        _factories[(int)priority].StartNew(work);

    public ValueTask Timer(TimeSpan delay) => TimerSource.Start(Dispatcher, delay);

    public TimeSpan Now => Dispatcher.Now;

    private TestDispatcher TestDispatcher =>
        Dispatcher as TestDispatcher ?? throw new InvalidOperationException("This method can only be called on a test executor.");

    /// <summary>Test executors only: lets blocking on a task park, waiting for outside work (GPUI's <c>allow_parking</c>).</summary>
    public void AllowParking() => TestDispatcher.AllowParking();

    /// <summary>Test executors only: makes parking fail again (GPUI's <c>forbid_parking</c>).</summary>
    public void ForbidParking() => TestDispatcher.ForbidParking();

    /// <summary>Test executors only: runs queued work until none is runnable (GPUI's <c>run_until_parked</c>).</summary>
    public void RunUntilParked() => TestDispatcher.RunUntilParked();

    /// <summary>Test executors only: advances the virtual clock, firing due timers (GPUI's <c>advance_clock</c>).</summary>
    public void AdvanceClock(TimeSpan duration) => TestDispatcher.AdvanceClock(duration);
}
