using System.Globalization;

namespace Gpui.Scheduler;

/// <summary>
/// A deterministic dispatcher for tests. All work, foreground and background, runs on the
/// test thread, in an order chosen by a seeded RNG, against a virtual clock. Reproduce a
/// failing interleaving with the <c>SEED</c> environment variable.
/// </summary>
public sealed class TestDispatcher : IDispatcher
{
    private readonly Lock _lock = new();
    private readonly List<Runnable> _foreground = [];
    private readonly List<(Runnable Runnable, Priority Priority)> _background = [];
    private readonly PriorityQueue<Runnable, (TimeSpan Due, long Sequence)> _delayed = new();
    private readonly Random _random;
    private readonly ManualResetEventSlim _wake = new(false);
    private long _sequence;
    private TimeSpan _now;
    private int _runningThread;
    private bool _allowParking;

    /// <summary>How long <see cref="RunUntil(Task)"/> may park waiting for outside work before it fails.</summary>
    public static TimeSpan ParkingTimeout { get; set; } = TimeSpan.FromSeconds(15);

    public TestDispatcher(ulong seed)
    {
        Seed = seed;
        _random = new Random(unchecked((int)seed ^ (int)(seed >> 32)));
        _runningThread = Environment.CurrentManagedThreadId;
    }

    /// <summary>Creates a dispatcher seeded from <c>SEED</c>, or 0.</summary>
    public static TestDispatcher FromEnvironment() =>
        new(ulong.TryParse(Environment.GetEnvironmentVariable("SEED"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong seed) ? seed : 0);

    public ulong Seed { get; }

    public bool IsMainThread => Environment.CurrentManagedThreadId == _runningThread;

    public bool IsTest => true;

    public TimeSpan Now
    {
        get
        {
            lock (_lock)
            {
                return _now;
            }
        }
    }

    /// <summary>When true, the next runnable is chosen at random rather than FIFO.</summary>
    public bool Randomize { get; set; } = true;

    public void Dispatch(Runnable runnable, Priority priority)
    {
        lock (_lock)
        {
            _background.Add((runnable, priority));
        }
        WakeIfParking();
    }

    public void DispatchOnMainThread(Runnable runnable, Priority priority)
    {
        lock (_lock)
        {
            _foreground.Add(runnable);
        }
        WakeIfParking();
    }

    public void DispatchAfter(TimeSpan delay, Runnable runnable)
    {
        lock (_lock)
        {
            _delayed.Enqueue(runnable, (_now + delay, _sequence++));
        }
        WakeIfParking();
    }

    private void WakeIfParking()
    {
        if (Volatile.Read(ref _allowParking))
        {
            _wake.Set();
        }
    }

    /// <summary>
    /// Lets <see cref="RunUntil(Task)"/> park the test thread, waiting for work from outside the
    /// dispatcher (another thread, real I/O) instead of failing when nothing is runnable (GPUI's
    /// <c>allow_parking</c>). While parked the virtual clock advances by the real time waited.
    /// </summary>
    public void AllowParking() => Volatile.Write(ref _allowParking, true);

    /// <summary>Makes parking fail again (GPUI's <c>forbid_parking</c>), the default.</summary>
    public void ForbidParking() => Volatile.Write(ref _allowParking, false);

    /// <summary>Whether <see cref="RunUntil(Task)"/> may park (see <see cref="AllowParking"/>).</summary>
    public bool ParkingAllowed => Volatile.Read(ref _allowParking);

    /// <summary>Drops every queued runnable and timer without running them (GPUI's <c>drain_tasks</c>, at the end of a test).</summary>
    public void DrainTasks()
    {
        lock (_lock)
        {
            _foreground.Clear();
            _background.Clear();
            _delayed.Clear();
        }
    }

    public bool HasPendingWork
    {
        get
        {
            lock (_lock)
            {
                return _foreground.Count > 0 || _background.Count > 0;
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

    /// <summary>Runs one queued runnable. Returns false when nothing is runnable.</summary>
    public bool Tick()
    {
        Runnable next;
        lock (_lock)
        {
            int total = _foreground.Count + _background.Count;
            if (total == 0)
            {
                return false;
            }
            int index = Randomize ? _random.Next(total) : 0;
            if (index < _foreground.Count)
            {
                // Foreground work keeps FIFO order, as on a real main thread.
                next = _foreground[0];
                _foreground.RemoveAt(0);
            }
            else
            {
                index -= _foreground.Count;
                next = _background[index].Runnable;
                _background.RemoveAt(index);
            }
        }
        next.Run();
        return true;
    }

    /// <summary>Runs until no work is runnable without advancing the clock.</summary>
    public void RunUntilParked()
    {
        while (Tick())
        {
        }
    }

    /// <summary>Advances the virtual clock, firing due timers in order and running resulting work.</summary>
    public void AdvanceClock(TimeSpan duration)
    {
        TimeSpan target;
        lock (_lock)
        {
            target = _now + duration;
        }
        while (true)
        {
            RunUntilParked();
            Runnable timer;
            lock (_lock)
            {
                if (!_delayed.TryPeek(out timer, out var key) || key.Due > target)
                {
                    _now = target;
                    break;
                }
                _delayed.Dequeue();
                _now = key.Due;
            }
            timer.Run();
        }
        RunUntilParked();
    }

    /// <summary>Fires every pending timer, advancing the clock as far as needed.</summary>
    public void RunTimersToCompletion()
    {
        while (true)
        {
            RunUntilParked();
            Runnable timer;
            lock (_lock)
            {
                if (!_delayed.TryDequeue(out timer, out var key))
                {
                    return;
                }
                if (key.Due > _now)
                {
                    _now = key.Due;
                }
            }
            timer.Run();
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
        while (!task.IsCompleted)
        {
            if (Tick() || RunDueTimer())
            {
                continue;
            }
            if (ParkingAllowed)
            {
                Park();
                continue;
            }
            Runnable timer;
            lock (_lock)
            {
                if (!_delayed.TryDequeue(out timer, out var key))
                {
                    throw new InvalidOperationException(
                        $"Parking forbidden (SEED={Seed}): a pending task is waiting on something that never happens. " +
                        "Mock the outside system, or call AllowParking() if the test really waits on another thread.");
                }
                if (key.Due > _now)
                {
                    _now = key.Due;
                }
            }
            timer.Run();
        }
        task.GetAwaiter().GetResult();
    }

    /// <summary>Runs one timer that is already due, without advancing the clock.</summary>
    private bool RunDueTimer()
    {
        Runnable timer;
        lock (_lock)
        {
            if (!_delayed.TryPeek(out timer, out var key) || key.Due > _now)
            {
                return false;
            }
            _delayed.Dequeue();
        }
        timer.Run();
        return true;
    }

    /// <summary>
    /// Blocks until another thread queues work or a timer comes due, advancing the virtual clock by the real
    /// time waited (GPUI's <c>TestScheduler::park</c>). Fails after <see cref="ParkingTimeout"/>.
    /// </summary>
    private void Park()
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        TimeSpan interval = TimeSpan.FromMilliseconds(100);
        while (true)
        {
            long before = System.Diagnostics.Stopwatch.GetTimestamp();
            bool woken = _wake.Wait(interval);
            _wake.Reset();
            TimeSpan elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(before);
            lock (_lock)
            {
                _now += elapsed;
                if (woken || _foreground.Count > 0 || _background.Count > 0 || (_delayed.TryPeek(out _, out var key) && key.Due <= _now))
                {
                    return;
                }
            }
            if (System.Diagnostics.Stopwatch.GetElapsedTime(start) >= ParkingTimeout)
            {
                throw new TimeoutException($"Test timed out after {ParkingTimeout.TotalSeconds:0} seconds while parking (SEED={Seed}). This may indicate a deadlock or missing wakeup.");
            }
        }
    }
}
