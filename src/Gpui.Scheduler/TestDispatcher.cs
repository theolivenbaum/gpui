using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Gpui.Scheduler;

/// <summary>
/// A deterministic dispatcher for tests (port of gpui_scheduler's <c>TestScheduler</c>). All work, foreground
/// and background, runs on the test thread, in an order chosen by a seeded RNG, against a virtual clock.
/// Reproduce a failing interleaving with the <c>SEED</c> environment variable.
/// </summary>
/// <remarks>
/// <para>Ordering: every foreground executor is a session (<see cref="AllocateSessionId"/>) whose tasks run in
/// the order they were queued; sessions and background tasks interleave. Each step picks among the first task
/// of every session that isn't blocked (see <see cref="ForegroundExecutor.BlockOn(Task)"/>) and every background
/// task, weighted by priority (<see cref="PriorityExtensions.Weight"/>). A new task lands at a random position
/// (after its session's last task), as in Rust.</para>
/// <para>Determinism checks: queuing work from a thread other than the test thread (an outside system waking a
/// task) is recorded and reported by <see cref="EndTest"/> ("Your test is not deterministic"), unless parking
/// was allowed at some point or the thread is a blocking worker (<see cref="AllowBlockingThreads"/>).</para>
/// <para>Pending traces: with <c>PENDING_TRACES=1</c> (or <see cref="CapturePendingTraces"/>) the executors record
/// where each task was spawned, and "Parking forbidden" lists the tasks still pending.</para>
/// </remarks>
public sealed class TestDispatcher : IDispatcher
{
    private const string PendingTracesVarName = "PENDING_TRACES";

    private readonly Lock _lock = new();
    private readonly List<ScheduledRunnable> _runnables = [];
    private readonly List<SessionId> _blockedSessions = [];
    private readonly PriorityQueue<Runnable, (TimeSpan Due, long Sequence)> _delayed = new();
    private readonly Dictionary<int, PendingTrace> _pendingTraces = [];
    private readonly HashSet<int> _blockingWorkers = [];
    private readonly List<int> _candidates = [];
    private readonly Random _random;
    private readonly ManualResetEventSlim _wake = new(false);
    private long _sequence;
    // The simulated time, in ticks. Written only under _lock; Now reads it without the lock (the window profiler reads the
    // clock twice per view phase, and taking the lock there was a visible share of a frame of cached views).
    private long _nowTicks;
    private readonly int _runningThread;
    private bool _allowParking;
    private bool _parkingAllowedOnce;
    private bool _isMainThread = true;
    private ulong _nextSessionId;
    private bool _blockingEnabled;
    private int _blockingPending;
    private bool _blockingCompletedSincePoll;
    private (string Message, StackTrace Trace)? _nonDeterminismError;
    private bool _finished;
    private (int Min, int Max) _timeoutTicks = (1, 1000);

    /// <summary>How long <see cref="RunUntil(Task)"/> may park waiting for outside work before it fails.</summary>
    public static TimeSpan ParkingTimeout { get; set; } = TimeSpan.FromSeconds(15);

    public TestDispatcher(ulong seed)
    {
        Seed = seed;
        _random = new Random(unchecked((int)seed ^ (int)(seed >> 32)));
        _runningThread = Environment.CurrentManagedThreadId;
        string? traces = Environment.GetEnvironmentVariable(PendingTracesVarName);
        CapturePendingTraces = traces is "1" or "true";
    }

    /// <summary>Creates a dispatcher seeded from <c>SEED</c>, or 0.</summary>
    public static TestDispatcher FromEnvironment() =>
        new(ulong.TryParse(Environment.GetEnvironmentVariable("SEED"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong seed) ? seed : 0);

    public ulong Seed { get; }

    /// <summary>
    /// True on the test thread, except while a background task runs there (gpui_scheduler's
    /// <c>is_main_thread</c>), so code checking for the main thread behaves as it would in production.
    /// </summary>
    public bool IsMainThread
    {
        get
        {
            if (Environment.CurrentManagedThreadId != _runningThread)
            {
                return false;
            }
            lock (_lock)
            {
                return _isMainThread;
            }
        }
    }

    public bool IsTest => true;

    public TimeSpan Now => new(Volatile.Read(ref _nowTicks));

    /// <summary>The simulated time; set only under <c>_lock</c>.</summary>
    private TimeSpan CurrentTime
    {
        get => new(_nowTicks);
        set => Volatile.Write(ref _nowTicks, value.Ticks);
    }

    /// <summary>When true (the default), the next runnable is chosen at random rather than in queue order (Rust's <c>randomize_order</c>).</summary>
    public bool Randomize { get; set; } = true;

    /// <summary>
    /// Whether the executors record where pending tasks were spawned, for the "Parking forbidden" report
    /// (Rust's <c>capture_pending_traces</c>; defaults to <c>PENDING_TRACES=1</c>).
    /// </summary>
    public bool CapturePendingTraces { get; set; }

    /// <summary>
    /// How many scheduler ticks <see cref="ForegroundExecutor.BlockWithTimeout(TimeSpan, Task)"/> may take before it
    /// gives up, chosen at random in this inclusive range (Rust's <c>timeout_ticks</c>, default 1..=1000).
    /// </summary>
    public void SetTimeoutTicks(int min, int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(min);
        ArgumentOutOfRangeException.ThrowIfLessThan(max, min);
        lock (_lock)
        {
            _timeoutTicks = (min, max);
        }
    }

    public SessionId AllocateSessionId()
    {
        lock (_lock)
        {
            return new SessionId(++_nextSessionId);
        }
    }

    public void Dispatch(Runnable runnable, Priority priority)
    {
        if (IsShutDown)
        {
            return;
        }
        AssertCorrectThread();
        lock (_lock)
        {
            int index = Randomize ? _random.Next(_runnables.Count + 1) : _runnables.Count;
            _runnables.Insert(index, new ScheduledRunnable(runnable, null, priority));
        }
        Unpark();
    }

    public void DispatchOnMainThread(Runnable runnable, Priority priority) =>
        DispatchOnMainThread(runnable, priority, SessionId.Default);

    public void DispatchOnMainThread(Runnable runnable, Priority priority, SessionId session)
    {
        if (IsShutDown)
        {
            return;
        }
        AssertCorrectThread();
        lock (_lock)
        {
            int index = _runnables.Count;
            if (Randomize)
            {
                int start = 0;
                for (int i = _runnables.Count - 1; i >= 0; i--)
                {
                    if (_runnables[i].Session == session)
                    {
                        start = i + 1;
                        break;
                    }
                }
                index = _random.Next(start, _runnables.Count + 1);
            }
            // Local runnables get the default priority, as in Rust.
            _runnables.Insert(index, new ScheduledRunnable(runnable, session, Priority.Medium));
        }
        Unpark();
    }

    public void DispatchAfter(TimeSpan delay, Runnable runnable)
    {
        if (IsShutDown)
        {
            return;
        }
        lock (_lock)
        {
            _delayed.Enqueue(runnable, (CurrentTime + delay, _sequence++));
        }
        Unpark();
    }

    /// <summary>
    /// Runs blocking work (Rust's <c>schedule_blocking</c>): as a background task on the test thread by default,
    /// or on a real worker thread after <see cref="AllowBlockingThreads"/>, in which case the dispatcher may park
    /// waiting for it and the worker may queue work without tripping the determinism check.
    /// </summary>
    public void DispatchBlocking(Runnable runnable)
    {
        bool threaded;
        lock (_lock)
        {
            threaded = _blockingEnabled;
            if (threaded)
            {
                _blockingPending++;
            }
        }
        if (!threaded)
        {
            Dispatch(runnable, Priority.Medium);
            return;
        }
        // A dedicated worker thread, like GPUI's native blocking pool.
        Task.Factory.StartNew(static state =>
        {
            var (self, work) = ((TestDispatcher, Runnable))state!;
            int id = Environment.CurrentManagedThreadId;
            lock (self._lock)
            {
                self._blockingWorkers.Add(id);
            }
            try
            {
                work.Run();
            }
            finally
            {
                lock (self._lock)
                {
                    self._blockingWorkers.Remove(id);
                    self._blockingPending--;
                    self._blockingCompletedSincePoll = true;
                }
                self._wake.Set();
            }
        }, (this, runnable), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Runs later blocking work (<see cref="BackgroundExecutor.SpawnBlocking{T}"/>) on real worker threads (Rust's <c>allow_blocking_threads</c>).</summary>
    public void AllowBlockingThreads()
    {
        lock (_lock)
        {
            _blockingEnabled = true;
        }
    }

    /// <summary>Returns later blocking work to the test queue; work already on a worker is unaffected (Rust's <c>forbid_blocking_threads</c>).</summary>
    public void ForbidBlockingThreads()
    {
        lock (_lock)
        {
            _blockingEnabled = false;
        }
    }

    private void Unpark() => _wake.Set();

    private void AssertCorrectThread()
    {
        int current = Environment.CurrentManagedThreadId;
        if (current == _runningThread)
        {
            return;
        }
        string message;
        lock (_lock)
        {
            if (_parkingAllowedOnce || _blockingWorkers.Contains(current))
            {
                return;
            }
            message = $"Detected activity on thread {Thread.CurrentThread.Name ?? "<unnamed>"} {current}, but test scheduler is running on thread {_runningThread}. Your test is not deterministic.";
            if (!_finished)
            {
                _nonDeterminismError = (message, new StackTrace(1, true));
                return;
            }
        }
        throw new InvalidOperationException(message);
    }

    /// <summary>
    /// Ends the test (Rust's <c>end_test</c>, called by <c>GpuiTest</c> after a passing body): throws the first
    /// non-determinism detected, and from now on throws as soon as another thread queues work.
    /// </summary>
    [Obsolete("Removed upstream (gpui_scheduler d36fde6): call TestRuntime.Finish().")]
    public void EndTest() => CheckDeterminism();

    /// <summary>Throws the first non-determinism detected, and from now on throws as soon as another thread queues work.</summary>
    internal void CheckDeterminism()
    {
        lock (_lock)
        {
            if (_nonDeterminismError is { } error)
            {
                throw new InvalidOperationException($"{error.Message}\n{error.Trace}");
            }
            _finished = true;
        }
    }

    /// <summary>
    /// Lets <see cref="RunUntil(Task)"/> park the test thread, waiting for work from outside the
    /// dispatcher (another thread, real I/O) instead of failing when nothing is runnable (GPUI's
    /// <c>allow_parking</c>). While parked the virtual clock advances by the real time waited. Once parking has
    /// been allowed, work queued from other threads no longer counts as non-determinism.
    /// </summary>
    public void AllowParking()
    {
        lock (_lock)
        {
            _allowParking = true;
            _parkingAllowedOnce = true;
        }
    }

    /// <summary>Makes parking fail again (GPUI's <c>forbid_parking</c>), the default.</summary>
    public void ForbidParking()
    {
        lock (_lock)
        {
            _allowParking = false;
        }
    }

    /// <summary>Whether <see cref="RunUntil(Task)"/> may park (see <see cref="AllowParking"/>).</summary>
    public bool ParkingAllowed
    {
        get
        {
            lock (_lock)
            {
                return _allowParking;
            }
        }
    }

    private volatile bool _shutDown;

    /// <summary>Whether the owning <see cref="TestRuntime"/> ended: queued work was dropped and later work is dropped unrun.</summary>
    public bool IsShutDown => _shutDown;

    /// <summary>
    /// Drops every queued runnable and timer without running them, and from now on drops whatever is queued, from any
    /// thread, without running it (Rust's <c>TestRuntime</c> drop): a task parked on an outside wake source that wakes
    /// after the test can't run its continuation inside the waker's call or on the wrong thread.
    /// </summary>
    internal void Shutdown()
    {
        _shutDown = true;
        lock (_lock)
        {
            _runnables.Clear();
            _delayed.Clear();
            _pendingTraces.Clear();
        }
    }

    /// <summary>Drops every queued runnable and timer without running them (GPUI's <c>drain_tasks</c>, at the end of a test).</summary>
    [Obsolete("Removed upstream (gpui_scheduler d36fde6): own the scheduler with a TestRuntime and dispose it.")]
    public void DrainTasks()
    {
        lock (_lock)
        {
            _runnables.Clear();
            _delayed.Clear();
            _pendingTraces.Clear();
        }
    }

    public bool HasPendingWork
    {
        get
        {
            lock (_lock)
            {
                return _runnables.Count > 0;
            }
        }
    }

    public bool HasPendingTimers
    {
        get
        {
            lock (_lock)
            {
                return _delayed.Count > 0;
            }
        }
    }

    /// <summary>Queued tasks, timers, or blocking work still running (Rust's <c>has_pending_tasks</c>).</summary>
    public bool HasPendingTasks
    {
        get
        {
            lock (_lock)
            {
                return _runnables.Count > 0 || _delayed.Count > 0 || _blockingPending > 0;
            }
        }
    }

    /// <summary>Queued foreground (session) and background tasks (Rust's <c>pending_task_counts</c>).</summary>
    public (int Foreground, int Background) PendingTaskCounts
    {
        get
        {
            lock (_lock)
            {
                int foreground = 0;
                foreach (ScheduledRunnable runnable in _runnables)
                {
                    if (runnable.Session is not null)
                    {
                        foreground++;
                    }
                }
                return (foreground, _runnables.Count - foreground);
            }
        }
    }

    /// <summary>
    /// Runs one step: fires every timer that is due, or else runs one queued runnable (Rust's <c>tick</c>).
    /// Returns false when nothing could run.
    /// </summary>
    public bool Tick() => Step(StepFilter.All);

    /// <summary>Like <see cref="Tick"/>, but never runs foreground (session) tasks (Rust's <c>tick_background_only</c>).</summary>
    public bool TickBackgroundOnly() => Step(StepFilter.BackgroundOnly);

    private bool Step(StepFilter filter)
    {
        if (FireDueTimers())
        {
            return true;
        }
        ScheduledRunnable next;
        lock (_lock)
        {
            _candidates.Clear();
            for (int i = 0; i < _runnables.Count; i++)
            {
                ScheduledRunnable runnable = _runnables[i];
                if (runnable.Session is { } session)
                {
                    if (filter == StepFilter.BackgroundOnly || _blockedSessions.Contains(session) || HasEarlierTask(i, session))
                    {
                        continue;
                    }
                }
                _candidates.Add(i);
            }
            if (_candidates.Count == 0)
            {
                return false;
            }
            int chosen = _candidates[0];
            if (Randomize)
            {
                int total = 0;
                foreach (int i in _candidates)
                {
                    total += _runnables[i].Priority.Weight();
                }
                int target = _random.Next(total);
                foreach (int i in _candidates)
                {
                    int weight = _runnables[i].Priority.Weight();
                    if (target < weight)
                    {
                        chosen = i;
                        break;
                    }
                    target -= weight;
                }
            }
            next = _runnables[chosen];
            _runnables.RemoveAt(chosen);
        }
        bool wasMainThread;
        lock (_lock)
        {
            wasMainThread = _isMainThread;
            _isMainThread = next.Session is not null;
        }
        try
        {
            next.Runnable.Run();
        }
        finally
        {
            lock (_lock)
            {
                _isMainThread = wasMainThread;
            }
        }
        return true;
    }

    private bool HasEarlierTask(int index, SessionId session)
    {
        for (int i = 0; i < index; i++)
        {
            if (_runnables[i].Session == session)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Fires every timer due at the current time, in deadline order, without advancing the clock.</summary>
    private bool FireDueTimers()
    {
        bool fired = false;
        while (true)
        {
            Runnable timer;
            lock (_lock)
            {
                if (!_delayed.TryPeek(out timer, out var key) || key.Due > CurrentTime)
                {
                    return fired;
                }
                _delayed.Dequeue();
            }
            timer.Run();
            fired = true;
        }
    }

    /// <summary>Runs until no work is runnable without advancing the clock (Rust's <c>run</c>).</summary>
    public void RunUntilParked()
    {
        while (Tick())
        {
        }
    }

    /// <summary>Runs until no work is runnable and no timer is pending, advancing the clock to each timer (Rust's <c>run_with_clock_advancement</c>).</summary>
    public void RunWithClockAdvancement()
    {
        while (Tick() || AdvanceClockToNextTimer())
        {
        }
    }

    /// <summary>Moves the clock to the next timer's deadline, if there is one (Rust's <c>advance_clock_to_next_timer</c>). Doesn't fire it.</summary>
    public bool AdvanceClockToNextTimer()
    {
        lock (_lock)
        {
            if (!_delayed.TryPeek(out _, out var key))
            {
                return false;
            }
            if (key.Due > CurrentTime)
            {
                CurrentTime = key.Due;
            }
            return true;
        }
    }

    /// <summary>Advances the virtual clock, firing due timers in order and running resulting work.</summary>
    public void AdvanceClock(TimeSpan duration)
    {
        TimeSpan target;
        lock (_lock)
        {
            target = CurrentTime + duration;
        }
        while (true)
        {
            RunUntilParked();
            lock (_lock)
            {
                if (!_delayed.TryPeek(out _, out var key) || key.Due > target)
                {
                    CurrentTime = target;
                    break;
                }
                if (key.Due > CurrentTime)
                {
                    CurrentTime = key.Due;
                }
            }
        }
        RunUntilParked();
    }

    /// <summary>Fires every pending timer, advancing the clock as far as needed.</summary>
    public void RunTimersToCompletion() => RunWithClockAdvancement();

    /// <summary>A future that yields to the scheduler a random number of times (Rust's <c>yield_random</c>).</summary>
    public async Task YieldRandom()
    {
        int count;
        lock (_lock)
        {
            count = _random.NextDouble() < 0.1 ? _random.Next(10, 20) : _random.Next(0, 2);
        }
        for (int i = 0; i < count; i++)
        {
            await Task.Yield();
        }
    }

    /// <summary>A random integer in <c>[min, max)</c> from the dispatcher's seeded RNG (Rust's <c>rng().random_range</c>).</summary>
    public int NextRandom(int min, int max)
    {
        lock (_lock)
        {
            return _random.Next(min, max);
        }
    }

    /// <summary>
    /// Drives the scheduler until <paramref name="task"/> completes. Throws if every queue is
    /// empty while the task is still pending (the test would hang).
    /// </summary>
    public T RunUntil<T>(Task<T> task)
    {
        RunUntil((Task)task);
        return task.Result;
    }

    public void RunUntil(Task task)
    {
        BlockUntil(task, null, null);
        task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Rust's <c>block_until</c>: runs random numbers of steps between checks of <paramref name="task"/>, never
    /// running tasks of <paramref name="blockedSession"/>, and parks (or fails) when nothing can run. With a
    /// timeout, gives up after a random number of ticks or when parking reaches the deadline.
    /// </summary>
    internal bool BlockUntil(Task task, SessionId? blockedSession, TimeSpan? timeout)
    {
        if (blockedSession is { } blocked)
        {
            lock (_lock)
            {
                _blockedSessions.Add(blocked);
            }
        }
        try
        {
            long? deadline = timeout is { } t ? Stopwatch.GetTimestamp() + (long)(t.TotalSeconds * Stopwatch.Frequency) : null;
            long maxTicks = long.MaxValue;
            if (timeout is not null)
            {
                lock (_lock)
                {
                    maxTicks = _random.Next(_timeoutTicks.Min, _timeoutTicks.Max + 1);
                }
            }
            for (long tick = 0; tick < maxTicks; tick++)
            {
                if (task.IsCompleted)
                {
                    return true;
                }
                bool? stepped = null;
                while (NextBool())
                {
                    stepped ??= false;
                    if (Tick())
                    {
                        stepped = true;
                    }
                    else
                    {
                        break;
                    }
                }
                if (stepped == false && !Park(deadline))
                {
                    break;
                }
            }
            return task.IsCompleted;
        }
        finally
        {
            if (blockedSession is not null)
            {
                lock (_lock)
                {
                    _blockedSessions.RemoveAt(_blockedSessions.Count - 1);
                }
            }
        }
    }

    private bool NextBool()
    {
        lock (_lock)
        {
            return _random.Next(2) == 0;
        }
    }

    /// <summary>
    /// Rust's <c>park</c>: with parking allowed (or blocking work outstanding) waits for another thread to queue
    /// work or a timer to come due, advancing the virtual clock by the real time waited; otherwise jumps the clock
    /// to the next timer, gives up at a deadline, or fails with "Parking forbidden".
    /// </summary>
    private bool Park(long? deadline)
    {
        bool parkingAllowed;
        lock (_lock)
        {
            if (_blockingCompletedSincePoll)
            {
                _blockingCompletedSincePoll = false;
                return true;
            }
            parkingAllowed = _allowParking || _blockingPending > 0;
        }
        if (parkingAllowed)
        {
            long start = Stopwatch.GetTimestamp();
            long hardDeadline = start + (long)(ParkingTimeout.TotalSeconds * Stopwatch.Frequency);
            long effectiveDeadline = deadline is { } d ? Math.Min(d, hardDeadline) : hardDeadline;
            long interval = Stopwatch.Frequency / 10;
            while (true)
            {
                long now = Stopwatch.GetTimestamp();
                if (now >= effectiveDeadline)
                {
                    if (now >= hardDeadline)
                    {
                        throw new TimeoutException($"Test timed out after {ParkingTimeout.TotalSeconds:0} seconds while parking (SEED={Seed}). This may indicate a deadlock or missing wakeup.");
                    }
                    return false;
                }
                long wait = Math.Min(effectiveDeadline - now, interval);
                bool woken = _wake.Wait(TimeSpan.FromSeconds((double)wait / Stopwatch.Frequency));
                _wake.Reset();
                TimeSpan elapsed = Stopwatch.GetElapsedTime(now);
                lock (_lock)
                {
                    CurrentTime += elapsed;
                    if (_delayed.TryPeek(out _, out var key) && key.Due <= CurrentTime)
                    {
                        return true;
                    }
                    if (woken || _runnables.Count > 0 || _blockingCompletedSincePoll)
                    {
                        _blockingCompletedSincePoll = false;
                        return true;
                    }
                }
            }
        }
        if (AdvanceClockToNextTimer())
        {
            return true;
        }
        if (deadline is not null)
        {
            return false;
        }
        throw new InvalidOperationException(ParkingForbiddenMessage());
    }

    private string ParkingForbiddenMessage()
    {
        var message = new StringBuilder();
        message.Append(CultureInfo.InvariantCulture, $"Parking forbidden (SEED={Seed}): a pending task is waiting on something that never happens. ");
        message.Append("Mock the outside system, or call AllowParking() if the test really waits on another thread.");
        if (!CapturePendingTraces)
        {
            message.Append(CultureInfo.InvariantCulture, $" Re-run with {PendingTracesVarName}=1 to show pending traces");
            return message.ToString();
        }
        message.Append(" Pending traces:\n");
        lock (_lock)
        {
            foreach (PendingTrace trace in _pendingTraces.Values.OrderBy(t => t.Sequence))
            {
                if (!trace.Task.IsCompleted)
                {
                    message.Append(CultureInfo.InvariantCulture, $"task {trace.Task.Id} spawned at:\n{trace.Trace}\n");
                }
            }
            _pendingTraces.Clear();
        }
        return message.ToString();
    }

    /// <summary>Records where <paramref name="task"/> was spawned until it completes (pending traces).</summary>
    internal void TrackPending(Task task, StackTrace trace)
    {
        lock (_lock)
        {
            _pendingTraces[task.Id] = new PendingTrace(task, trace, _sequence++);
        }
        task.ContinueWith(
            static (completed, state) =>
            {
                var self = (TestDispatcher)state!;
                lock (self._lock)
                {
                    self._pendingTraces.Remove(completed.Id);
                }
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Stack traces of spawned tasks still pending (empty unless <see cref="CapturePendingTraces"/>).</summary>
    public IReadOnlyList<string> PendingTraces
    {
        get
        {
            lock (_lock)
            {
                return [.. _pendingTraces.Values.Where(t => !t.Task.IsCompleted).OrderBy(t => t.Sequence).Select(t => t.Trace.ToString())];
            }
        }
    }

    private readonly record struct ScheduledRunnable(Runnable Runnable, SessionId? Session, Priority Priority);

    private readonly record struct PendingTrace(Task Task, StackTrace Trace, long Sequence);

    private enum StepFilter : byte
    {
        All,
        BackgroundOnly,
    }
}
