using System.Collections.Concurrent;
using System.Threading.Tasks.Sources;

namespace Gpui.Scheduler;

/// <summary>
/// A pooled, allocation-free awaitable timer. Each <see cref="ValueTask"/> it returns may be
/// awaited exactly once, as with any <see cref="ValueTask"/>.
/// </summary>
internal sealed class TimerSource : IValueTaskSource
{
    private static readonly ConcurrentQueue<TimerSource> s_pool = new();
    private static readonly Action<object?> s_fire = static state => ((TimerSource)state!).Fire();

    private ManualResetValueTaskSourceCore<bool> _core;

    private TimerSource() => _core.RunContinuationsAsynchronously = true;

    public static ValueTask Start(IDispatcher dispatcher, TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero)
        {
            // Zero-duration timers are ready without scheduling anything (gpui_scheduler's `Timer`).
            return ValueTask.CompletedTask;
        }
        if (!s_pool.TryDequeue(out TimerSource? source))
        {
            source = new TimerSource();
        }
        var task = new ValueTask(source, source._core.Version);
        dispatcher.DispatchAfter(delay, new Runnable(s_fire, source));
        return task;
    }

    private void Fire() => _core.SetResult(true);

    public void GetResult(short token)
    {
        _core.GetResult(token);
        _core.Reset();
        s_pool.Enqueue(this);
    }

    public ValueTaskSourceStatus GetStatus(short token) => _core.GetStatus(token);

    public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
        _core.OnCompleted(continuation, state, token, flags);
}
