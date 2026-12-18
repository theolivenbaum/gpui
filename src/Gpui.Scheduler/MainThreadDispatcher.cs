using System.Collections.Concurrent;
using System.Diagnostics;

namespace Gpui.Scheduler;

/// <summary>
/// A real-time dispatcher whose main thread is the thread that constructs it. Background work
/// runs on the .NET thread pool. Platform event loops drain the main-thread queue with
/// <see cref="DrainMainThreadQueue"/>, and receive <see cref="Wake"/> when work arrives so they
/// can leave a blocking OS wait (eventfd, PostMessage, CFRunLoopWakeUp).
/// </summary>
public class MainThreadDispatcher : IDispatcher
{
    private readonly ConcurrentQueue<Runnable>[] _mainQueues = [new(), new(), new()];
    private readonly int _mainThreadId = Environment.CurrentManagedThreadId;
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly AutoResetEvent _signal = new(false);

    /// <summary>Raised from any thread when main-thread work is queued.</summary>
    public event Action? Wake;

    public bool IsMainThread => Environment.CurrentManagedThreadId == _mainThreadId;

    public bool IsTest => false;

    public TimeSpan Now => Stopwatch.GetElapsedTime(_start);

    public void Dispatch(Runnable runnable, Priority priority) =>
        ThreadPool.UnsafeQueueUserWorkItem(static r => r.Run(), runnable, preferLocal: false);

    public void DispatchOnMainThread(Runnable runnable, Priority priority)
    {
        _mainQueues[(int)priority].Enqueue(runnable);
        _signal.Set();
        Wake?.Invoke();
    }

    public void DispatchAfter(TimeSpan delay, Runnable runnable)
    {
        if (delay <= TimeSpan.Zero)
        {
            Dispatch(runnable, Priority.Medium);
            return;
        }
        var timer = new DelayedRunnable(runnable);
        timer.Start(delay);
    }

    public bool HasMainThreadWork => !_mainQueues[0].IsEmpty || !_mainQueues[1].IsEmpty || !_mainQueues[2].IsEmpty;

    /// <summary>Runs queued main-thread work, highest priority first, up to a time budget.</summary>
    public int DrainMainThreadQueue(TimeSpan budget)
    {
        Debug.Assert(IsMainThread, "Main thread queue drained off the main thread.");
        long start = Stopwatch.GetTimestamp();
        int ran = 0;
        while (true)
        {
            if (!TryDequeueMain(out Runnable runnable))
            {
                return ran;
            }
            runnable.Run();
            ran++;
            if (Stopwatch.GetElapsedTime(start) >= budget)
            {
                return ran;
            }
        }
    }

    /// <summary>Blocks until main-thread work arrives or the timeout elapses. For headless loops.</summary>
    public bool WaitForWork(TimeSpan timeout) => HasMainThreadWork || _signal.WaitOne(timeout);

    /// <summary>Pumps the main-thread queue until <paramref name="task"/> completes. Headless use only.</summary>
    public void RunUntil(Task task)
    {
        while (!task.IsCompleted)
        {
            DrainMainThreadQueue(TimeSpan.FromMilliseconds(16));
            if (!task.IsCompleted)
            {
                WaitForWork(TimeSpan.FromMilliseconds(50));
            }
        }
        task.GetAwaiter().GetResult();
    }

    private bool TryDequeueMain(out Runnable runnable)
    {
        foreach (ConcurrentQueue<Runnable> queue in _mainQueues)
        {
            if (queue.TryDequeue(out runnable))
            {
                return true;
            }
        }
        runnable = default;
        return false;
    }

    private sealed class DelayedRunnable(Runnable runnable)
    {
        private Timer? _timer;

        public void Start(TimeSpan delay)
        {
            _timer = new Timer(static s => ((DelayedRunnable)s!).Fire(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }

        private void Fire()
        {
            _timer?.Dispose();
            runnable.Run();
        }
    }
}
