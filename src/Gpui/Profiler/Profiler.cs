using System.Numerics;

namespace Gpui;

// Port of the frame-timing part of GPUI's `profiler` feature (`profiler.rs`: `WindowProfiler`, `FrameTiming`,
// `DrawPhases`, `ViewTiming`, `PresentTiming`, `FrameEvent`, `FrameTimingCollector`, trace enabling, histogram
// buckets). Times are offsets on the app's dispatcher clock (`IDispatcher.Now`), so in tests they come from the
// deterministic virtual clock, as GPUI's come from the scheduler clock. Not ported: the per-thread task timings,
// the foreground journal's power/sleep handling and serialization, and the hang monitor.

/// <summary>How long each phase of a window draw took (GPUI's <c>DrawPhases</c>).</summary>
public readonly record struct DrawPhases(TimeSpan RequestLayout, TimeSpan Prepaint, TimeSpan Paint);

/// <summary>A phase of drawing a view (GPUI's <c>ViewPhase</c>).</summary>
public enum ViewPhase : byte
{
    /// <summary>Rendering the view and requesting its layout.</summary>
    RequestLayout,
    /// <summary>Prepainting the view's elements (cached views that render late render here).</summary>
    Prepaint,
    /// <summary>Painting the view's elements.</summary>
    Paint,
}

/// <summary>Names for <see cref="ViewPhase"/>.</summary>
public static class ViewPhaseExtensions
{
    /// <summary>The phase's name, e.g. <c>"prepaint"</c>.</summary>
    public static string AsString(this ViewPhase phase) => phase switch
    {
        ViewPhase.RequestLayout => "request_layout",
        ViewPhase.Prepaint => "prepaint",
        ViewPhase.Paint => "paint",
    };
}

/// <summary>One phase of drawing one view whose own work reached <see cref="Profiler.ViewTimingFloor"/> (GPUI's <c>ViewTiming</c>).</summary>
/// <param name="SelfDuration">The phase's duration excluding views nested inside it.</param>
public readonly record struct ViewTiming(string Name, ViewPhase Phase, TimeSpan Start, TimeSpan End, TimeSpan SelfDuration);

/// <summary>One action handler run (GPUI's <c>ActionTiming</c>).</summary>
public readonly record struct ActionTiming(string Name, TimeSpan Start, TimeSpan End);

/// <summary>One input dispatch (GPUI's journal <c>InputTiming</c>).</summary>
public readonly record struct InputTiming(string Kind, TimeSpan Start, TimeSpan End, bool CausedInvalidation);

/// <summary>Timing for a single drawn window frame (GPUI's <c>FrameTiming</c>).</summary>
/// <param name="DirtyAt">When the frame first became dirty (its first invalidation), if observed.</param>
/// <param name="Invalidations">Invalidations coalesced into this frame.</param>
/// <param name="RefreshInterval">The display's refresh interval when the frame was drawn, if known.</param>
/// <param name="SignalAt">When the platform's frame signal fired, if reported.</param>
public readonly record struct FrameTiming(
    WindowId WindowId,
    TimeSpan? DirtyAt,
    ulong Invalidations,
    TimeSpan DrawStart,
    TimeSpan DrawEnd,
    TimeSpan? RefreshInterval,
    TimeSpan? SignalAt,
    DrawPhases Phases)
{
    /// <summary>When the frame's work began: the later of its signal and its first invalidation; null without a signal.</summary>
    public TimeSpan? WorkStart => SignalAt is { } signal ? (DirtyAt is { } dirty && dirty > signal ? dirty : signal) : null;

    /// <summary>Main-thread time from <see cref="WorkStart"/> until the frame was submitted at <paramref name="submittedAt"/>.</summary>
    public TimeSpan? Work(TimeSpan submittedAt) => WorkStart is { } start ? Saturating(submittedAt - start) : null;

    /// <summary>Whether the frame's work exceeded <see cref="Budget"/>, when known.</summary>
    public bool? IsLate(TimeSpan submittedAt) => Work(submittedAt) is { } work ? work > Budget : null;

    /// <summary>One refresh interval, at least <see cref="Profiler.FrameBudgetFloor"/>; 60 Hz when unknown.</summary>
    public TimeSpan Budget => RefreshInterval is { } interval
        ? (interval > Profiler.FrameBudgetFloor ? interval : Profiler.FrameBudgetFloor)
        : Profiler.UnknownRefreshFrameBudget;

    /// <summary>How many refreshes the frame missed: zero when its work fit one refresh interval.</summary>
    public ulong? MissedRefreshes(TimeSpan submittedAt)
    {
        if (RefreshInterval is not { } interval || Work(submittedAt) is not { } work)
        {
            return null;
        }
        long refreshes = Math.Max((work.Ticks + interval.Ticks - 1) / interval.Ticks, 1);
        return (ulong)(refreshes - 1);
    }

    /// <summary>Time spent inside <see cref="Window.Draw"/>.</summary>
    public TimeSpan DrawDuration => DrawEnd - DrawStart;

    /// <summary>Time from the first invalidation to the end of the draw, if observed.</summary>
    public TimeSpan? DirtyToDrawDuration => DirtyAt is { } dirty ? DrawEnd - dirty : null;

    private static TimeSpan Saturating(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;
}

/// <summary>Work spent submitting a frame to the platform (GPUI's <c>PresentTiming</c>).</summary>
/// <param name="AnimationInterval">The interval since the previous animation frame was presented, when both belong to an animation.</param>
public readonly record struct PresentTiming(WindowId WindowId, TimeSpan PresentStart, TimeSpan PresentEnd, TimeSpan? AnimationInterval)
{
    public TimeSpan PresentDuration => PresentEnd - PresentStart;
}

/// <summary>A frame event observed by the profiler (GPUI's <c>FrameEvent</c>).</summary>
public abstract record FrameEvent(WindowId WindowId)
{
    /// <summary>A window frame was drawn.</summary>
    public sealed record Draw(FrameTiming Timing) : FrameEvent(Timing.WindowId);

    /// <summary>A newly drawn frame was presented.</summary>
    public sealed record Present(PresentTiming Timing) : FrameEvent(Timing.WindowId);
}

/// <summary>A traced foreground event: a slow view phase, an action handler or an input dispatch (GPUI's journal events).</summary>
public abstract record TraceEvent
{
    public sealed record View(ViewTiming Timing) : TraceEvent;

    public sealed record Action(ActionTiming Timing) : TraceEvent;

    public sealed record Input(InputTiming Timing) : TraceEvent;
}

/// <summary>
/// A histogram of non-negative values (nanoseconds, counts) with about three significant digits, the role
/// <c>hdrhistogram::Histogram&lt;u64&gt;</c> plays in GPUI: fixed memory per magnitude, no allocation per record.
/// </summary>
public sealed class DurationHistogram
{
    private const int SubBucketBits = 10;
    private const int SubBuckets = 1 << SubBucketBits;
    // One row of sub-buckets per power of two above the first row, allocated when first used.
    private readonly ulong[]?[] _rows = new ulong[]?[64 - SubBucketBits + 1];
    private ulong _count;
    private ulong _max;
    private ulong _min = ulong.MaxValue;

    /// <summary>Number of recorded values (hdrhistogram's <c>len</c>).</summary>
    public ulong Len => _count;

    public bool IsEmpty => _count == 0;

    /// <summary>The largest recorded value (rounded to its bucket's highest equivalent value), or 0.</summary>
    public ulong Max => _count == 0 ? 0 : _max;

    /// <summary>The smallest recorded value, or 0.</summary>
    public ulong Min => _count == 0 ? 0 : _min;

    public void Record(ulong value) => Record(value, 1);

    public void Record(TimeSpan duration) => Record(duration <= TimeSpan.Zero ? 0 : (ulong)(duration.Ticks * 100));

    private void Record(ulong value, ulong count)
    {
        (int row, int sub) = Index(value);
        (_rows[row] ??= new ulong[SubBuckets])[sub] += count;
        _count += count;
        ulong high = HighestEquivalent(row, sub);
        _max = Math.Max(_max, high);
        _min = Math.Min(_min, LowestEquivalent(row, sub));
    }

    /// <summary>How many recorded values lie in <c>[low, high]</c>, by bucket (hdrhistogram's <c>count_between</c>).</summary>
    public ulong CountBetween(ulong low, ulong high)
    {
        ulong total = 0;
        for (int row = 0; row < _rows.Length; row++)
        {
            if (_rows[row] is not { } counts)
            {
                continue;
            }
            for (int sub = 0; sub < SubBuckets; sub++)
            {
                if (counts[sub] != 0 && HighestEquivalent(row, sub) >= low && LowestEquivalent(row, sub) <= high)
                {
                    total += counts[sub];
                }
            }
        }
        return total;
    }

    /// <summary>A copy of this histogram.</summary>
    public DurationHistogram Clone()
    {
        var copy = new DurationHistogram { _count = _count, _max = _max, _min = _min };
        for (int row = 0; row < _rows.Length; row++)
        {
            copy._rows[row] = _rows[row] is { } counts ? (ulong[])counts.Clone() : null;
        }
        return copy;
    }

    /// <summary>This histogram minus <paramref name="earlier"/>, a previous copy of it (hdrhistogram's <c>subtract</c>).</summary>
    public DurationHistogram Since(DurationHistogram earlier)
    {
        var delta = new DurationHistogram();
        for (int row = 0; row < _rows.Length; row++)
        {
            if (_rows[row] is not { } counts)
            {
                continue;
            }
            ulong[]? before = earlier._rows[row];
            for (int sub = 0; sub < SubBuckets; sub++)
            {
                ulong count = counts[sub] - Math.Min(counts[sub], before?[sub] ?? 0);
                if (count != 0)
                {
                    delta.Record(LowestEquivalent(row, sub), count);
                }
            }
        }
        return delta;
    }

    // Row 0 holds 0..1023 exactly; row r >= 1 holds [2^(r+9), 2^(r+10)) in 1024 steps of 2^(r-1).
    private static (int Row, int Sub) Index(ulong value)
    {
        if (value < SubBuckets)
        {
            return (0, (int)value);
        }
        int magnitude = 63 - BitOperations.LeadingZeroCount(value);
        int row = magnitude - SubBucketBits + 1;
        return (row, (int)(value >> (row - 1)) - SubBuckets);
    }

    private static ulong LowestEquivalent(int row, int sub) => row == 0 ? (ulong)sub : (ulong)(sub + SubBuckets) << (row - 1);

    private static ulong HighestEquivalent(int row, int sub) => row == 0 ? (ulong)sub : ((ulong)(sub + SubBuckets + 1) << (row - 1)) - 1;
}

/// <summary>Frames drawn and presented while the display had one refresh interval (GPUI's <c>RefreshIntervalFrames</c>).</summary>
public sealed class RefreshIntervalFrames(TimeSpan? refreshInterval)
{
    public TimeSpan? RefreshInterval { get; } = refreshInterval;

    public ulong FramesDrawn { get; internal set; }

    public DurationHistogram DrawDuration { get; private init; } = new();

    /// <summary>Presented frames whose work fit <see cref="FrameTiming.Budget"/>.</summary>
    public ulong FramesOnTime { get; internal set; }

    public ulong FramesLate { get; internal set; }

    public ulong MissedRefreshes { get; internal set; }

    /// <summary>Presented frames without a frame signal to measure their work from.</summary>
    public ulong FramesUnmeasured { get; internal set; }

    public DurationHistogram Work { get; private init; } = new();

    public ulong InputFramesOnTime { get; internal set; }

    public ulong InputFramesLate { get; internal set; }

    public DurationHistogram InputWork { get; private init; } = new();

    internal RefreshIntervalFrames Clone() => new(RefreshInterval)
    {
        FramesDrawn = FramesDrawn,
        DrawDuration = DrawDuration.Clone(),
        FramesOnTime = FramesOnTime,
        FramesLate = FramesLate,
        MissedRefreshes = MissedRefreshes,
        FramesUnmeasured = FramesUnmeasured,
        Work = Work.Clone(),
        InputFramesOnTime = InputFramesOnTime,
        InputFramesLate = InputFramesLate,
        InputWork = InputWork.Clone(),
    };

    /// <summary>The frames recorded since <paramref name="earlier"/>, a previous snapshot of the same statistics.</summary>
    public RefreshIntervalFrames Since(RefreshIntervalFrames earlier) => new(RefreshInterval)
    {
        FramesDrawn = FramesDrawn - Math.Min(FramesDrawn, earlier.FramesDrawn),
        DrawDuration = DrawDuration.Since(earlier.DrawDuration),
        FramesOnTime = FramesOnTime - Math.Min(FramesOnTime, earlier.FramesOnTime),
        FramesLate = FramesLate - Math.Min(FramesLate, earlier.FramesLate),
        MissedRefreshes = MissedRefreshes - Math.Min(MissedRefreshes, earlier.MissedRefreshes),
        FramesUnmeasured = FramesUnmeasured - Math.Min(FramesUnmeasured, earlier.FramesUnmeasured),
        Work = Work.Since(earlier.Work),
        InputFramesOnTime = InputFramesOnTime - Math.Min(InputFramesOnTime, earlier.InputFramesOnTime),
        InputFramesLate = InputFramesLate - Math.Min(InputFramesLate, earlier.InputFramesLate),
        InputWork = InputWork.Since(earlier.InputWork),
    };

    internal void RecordPresentedFrame(in FrameTiming frame, in PresentTiming presentation, bool respondedToInput)
    {
        TimeSpan submittedAt = presentation.PresentStart;
        if (frame.Work(submittedAt) is not { } work || frame.IsLate(submittedAt) is not { } isLate)
        {
            FramesUnmeasured++;
            return;
        }
        Work.Record(work);
        if (respondedToInput)
        {
            InputWork.Record(work);
        }
        MissedRefreshes += frame.MissedRefreshes(submittedAt) ?? 0;
        if (isLate)
        {
            FramesLate++;
            InputFramesLate += respondedToInput ? 1UL : 0;
        }
        else
        {
            FramesOnTime++;
            InputFramesOnTime += respondedToInput ? 1UL : 0;
        }
    }
}

/// <summary>A snapshot of a window's frame-duration histograms (GPUI's <c>FrameDurationSnapshot</c>).</summary>
public sealed record FrameDurationSnapshot(
    DurationHistogram DirtyToPresent,
    DurationHistogram DrawDuration,
    DurationHistogram PresentInterval,
    IReadOnlyList<RefreshIntervalFrames> ByRefreshInterval);

/// <summary>A snapshot of a window's input-latency histograms (GPUI's <c>InputLatencySnapshot</c>).</summary>
public sealed record InputLatencySnapshot(DurationHistogram Latency, DurationHistogram EventsPerFrame, ulong MidDrawEventsDropped);

/// <summary>Profiler constants, trace switching and the trace buffers (GPUI's <c>profiler</c> module functions).</summary>
public static class Profiler
{
    /// <summary>View phases whose own work is shorter than this aren't traced (GPUI's <c>VIEW_TIMING_FLOOR</c>, 500 µs).</summary>
    public static readonly TimeSpan ViewTimingFloor = TimeSpan.FromMicroseconds(500);

    /// <summary>The least work a frame can take before it counts as late: one refresh at 120 Hz.</summary>
    public static readonly TimeSpan FrameBudgetFloor = TimeSpan.FromTicks(83_333);

    /// <summary>The budget when the refresh interval is unknown: one refresh at 60 Hz.</summary>
    public static readonly TimeSpan UnknownRefreshFrameBudget = TimeSpan.FromTicks(166_667);

    /// <summary>Upper bounds (ms) of the frame-duration buckets; a final bucket counts everything longer.</summary>
    public static ReadOnlySpan<ulong> FrameDurationBucketsMs => [1, 2, 4, 8, 16, 33, 50, 100, 250, 500, 1000];

    /// <summary>Upper bounds (percent of the refresh interval) of the work-per-frame buckets.</summary>
    public static ReadOnlySpan<ulong> FrameWorkBucketsPercent => [25, 50, 75, 100, 150, 200, 400];

    // Allow 16 MiB of frame events, as in Rust.
    private const int MaxFrameEvents = 16 * 1024 * 1024 / 64;
    private const int MaxTraceEvents = 16 * 1024 * 1024 / 64;

    private static readonly Lock s_lock = new();
    private static readonly Queue<(int Thread, FrameEvent Event)> s_frameEvents = new();
    private static readonly Queue<(int Thread, TraceEvent Event)> s_traceEvents = new();
    private static ulong s_framesPushed;
    private static ulong s_tracesPushed;
    private static int s_traceScopes;
    private static bool s_traceEnabled;

    /// <summary>
    /// Counts <paramref name="histogram"/>'s values above the previous bound and up to each of
    /// <paramref name="upperBounds"/>, plus a final count above the last (GPUI's <c>histogram_bucket_counts</c>).
    /// </summary>
    public static ulong[] HistogramBucketCounts(DurationHistogram histogram, ReadOnlySpan<ulong> upperBounds)
    {
        var counts = new ulong[upperBounds.Length + 1];
        ulong counted = 0;
        for (int i = 0; i < upperBounds.Length; i++)
        {
            ulong cumulative = histogram.CountBetween(0, upperBounds[i]);
            counts[i] = cumulative - Math.Min(cumulative, counted);
            counted = Math.Max(counted, cumulative);
        }
        counts[^1] = histogram.Len - Math.Min(histogram.Len, counted);
        return counts;
    }

    /// <summary>Whether frame and foreground events are traced into the buffers (GPUI's <c>trace_enabled</c>).</summary>
    public static bool TraceEnabled => Volatile.Read(ref s_traceEnabled);

    /// <summary>Turns tracing on or off, returning the previous state; turning it off clears the buffers (GPUI's <c>set_trace_enabled</c>).</summary>
    public static bool SetTraceEnabled(bool enabled)
    {
        lock (s_lock)
        {
            bool previous = s_traceEnabled;
            s_traceEnabled = enabled;
            if (!enabled)
            {
                s_frameEvents.Clear();
                s_traceEvents.Clear();
            }
            return previous;
        }
    }

    /// <summary>Enables tracing until the returned scope is disposed; scopes nest (GPUI's <c>trace_scope</c>).</summary>
    public static IDisposable TraceScope()
    {
        lock (s_lock)
        {
            if (s_traceScopes++ == 0)
            {
                s_traceEnabled = true;
            }
        }
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            lock (s_lock)
            {
                if (--s_traceScopes == 0)
                {
                    s_traceEnabled = false;
                    s_frameEvents.Clear();
                    s_traceEvents.Clear();
                }
            }
        }
    }

    /// <summary>Records a frame event; a no-op unless tracing (GPUI's <c>record_frame_event</c>).</summary>
    public static void RecordFrameEvent(FrameEvent frameEvent)
    {
        if (!TraceEnabled)
        {
            return;
        }
        lock (s_lock)
        {
            if (s_frameEvents.Count >= MaxFrameEvents)
            {
                s_frameEvents.Dequeue();
            }
            s_frameEvents.Enqueue((Environment.CurrentManagedThreadId, frameEvent));
            s_framesPushed++;
        }
    }

    /// <summary>Records a foreground event (slow view, action, input); a no-op unless tracing.</summary>
    public static void RecordTraceEvent(TraceEvent traceEvent)
    {
        if (!TraceEnabled)
        {
            return;
        }
        lock (s_lock)
        {
            if (s_traceEvents.Count >= MaxTraceEvents)
            {
                s_traceEvents.Dequeue();
            }
            s_traceEvents.Enqueue((Environment.CurrentManagedThreadId, traceEvent));
            s_tracesPushed++;
        }
    }

    internal static ulong FramesPushed
    {
        get
        {
            lock (s_lock)
            {
                return s_framesPushed;
            }
        }
    }

    internal static ulong TracesPushed
    {
        get
        {
            lock (s_lock)
            {
                return s_tracesPushed;
            }
        }
    }

    internal static List<TEvent> CollectSince<TEvent>(ref ulong cursor, int? thread, bool frames) where TEvent : class
    {
        lock (s_lock)
        {
            var result = new List<TEvent>();
            if (frames)
            {
                Collect(s_frameEvents, s_framesPushed, ref cursor, thread, result);
            }
            else
            {
                Collect(s_traceEvents, s_tracesPushed, ref cursor, thread, result);
            }
            return result;
        }
    }

    private static void Collect<TStored, TEvent>(Queue<(int Thread, TStored Event)> queue, ulong pushed, ref ulong cursor, int? thread, List<TEvent> result)
        where TEvent : class
    {
        ulong start = pushed - (ulong)queue.Count;
        ulong skip = cursor > start ? cursor - start : 0;
        ulong index = 0;
        foreach ((int eventThread, TStored stored) in queue)
        {
            if (index++ >= skip && (thread is null || thread == eventThread) && stored is TEvent e)
            {
                result.Add(e);
            }
        }
        cursor = pushed;
    }
}

/// <summary>Returns the frame events recorded since the previous call (GPUI's <c>FrameTimingCollector</c>).</summary>
public sealed class FrameTimingCollector
{
    private ulong _cursor = Profiler.FramesPushed;
    private readonly int? _thread;

    public FrameTimingCollector()
    {
    }

    private FrameTimingCollector(int thread) => _thread = thread;

    /// <summary>A collector that only sees events recorded on this thread (GPUI's <c>for_current_thread</c>).</summary>
    public static FrameTimingCollector ForCurrentThread() => new(Environment.CurrentManagedThreadId);

    /// <summary>Frame events since the last call; entries evicted from the ring buffer meanwhile are lost.</summary>
    public List<FrameEvent> CollectUnseen() => Profiler.CollectSince<FrameEvent>(ref _cursor, _thread, frames: true);
}

/// <summary>Returns the foreground trace events (slow views, actions, inputs) recorded since the previous call.</summary>
public sealed class TraceCollector
{
    private ulong _cursor = Profiler.TracesPushed;

    public List<TraceEvent> CollectUnseen() => Profiler.CollectSince<TraceEvent>(ref _cursor, null, frames: false);
}

/// <summary>
/// Collects profiling information for one window (GPUI's <c>WindowProfiler</c>): draw and present timings,
/// per-refresh-interval frame statistics, input latency, and, while tracing, frame events and the views and
/// actions that took long. The window drives it; aggregates are always kept.
/// </summary>
public sealed class WindowProfiler
{
    private readonly Func<TimeSpan> _clock;
    private readonly List<(bool IsDraw, TimeSpan StartedAt, string Kind)> _activities = [];
    private readonly List<(string Name, TimeSpan Start)> _actions = [];
    private readonly List<TimeSpan> _nestedViewTime = [];
    private readonly List<RefreshIntervalFrames> _byRefreshInterval = [];
    private readonly DurationHistogram _dirtyToPresent = new();
    private readonly DurationHistogram _drawDuration = new();
    private readonly DurationHistogram _presentInterval = new();
    private readonly DurationHistogram _inputLatency = new();
    private readonly DurationHistogram _eventsPerFrame = new();
    private ulong _midDrawEventsDropped;
    private TimeSpan? _firstInputAt;
    private ulong _pendingInputCount;
    private TimeSpan? _lastPresentAt;
    private bool _animatingAtLastPresent;
    private bool _throttledSincePresent;
    private FrameTiming? _pendingFrame;
    private TimeSpan? _refreshInterval;
    private TimeSpan? _frameSignalAt;
    private DrawPhases _drawPhases;

    /// <summary>A profiler for <paramref name="windowId"/> measuring time with <paramref name="clock"/> (the dispatcher's).</summary>
    public WindowProfiler(WindowId windowId, Func<TimeSpan> clock)
    {
        WindowId = windowId;
        _clock = clock;
    }

    public WindowId WindowId { get; }

    /// <summary>The current time on this profiler's clock.</summary>
    public TimeSpan Now => _clock();

    /// <summary>The last frame drawn, until it is presented.</summary>
    public FrameTiming? PendingFrame => _pendingFrame;

    /// <summary>Records the beginning of an input dispatch; <paramref name="kind"/> names the input type.</summary>
    public void BeginInput(string kind) => _activities.Add((false, Now, kind));

    /// <summary>Records the beginning of an input dispatch that started at <paramref name="startedAt"/>.</summary>
    internal void BeginInputAt(TimeSpan startedAt, string kind) => _activities.Add((false, startedAt, kind));

    /// <summary>Records the end of an input dispatch; input that invalidated counts towards the next frame's latency.</summary>
    public void EndInput(bool causedInvalidation)
    {
        if (_activities.Count == 0 || _activities[^1].IsDraw)
        {
            return;
        }
        (_, TimeSpan startedAt, string kind) = _activities[^1];
        _activities.RemoveAt(_activities.Count - 1);
        if (Profiler.TraceEnabled)
        {
            Profiler.RecordTraceEvent(new TraceEvent.Input(new InputTiming(kind, startedAt, Now, causedInvalidation)));
        }
        if (!causedInvalidation)
        {
            return;
        }
        bool duringDraw = false;
        foreach (var activity in _activities)
        {
            duringDraw |= activity.IsDraw;
        }
        if (duringDraw)
        {
            _midDrawEventsDropped++;
        }
        else
        {
            _firstInputAt ??= startedAt;
            _pendingInputCount++;
        }
    }

    /// <summary>Records the beginning of an action handler.</summary>
    public void BeginActionHandler(string name) => _actions.Add((name, Now));

    /// <summary>Records the end of the current action handler.</summary>
    public void EndActionHandler()
    {
        if (_actions.Count == 0)
        {
            return;
        }
        (string name, TimeSpan start) = _actions[^1];
        _actions.RemoveAt(_actions.Count - 1);
        if (Profiler.TraceEnabled)
        {
            Profiler.RecordTraceEvent(new TraceEvent.Action(new ActionTiming(name, start, Now)));
        }
    }

    /// <summary>Records that frame pacing deferred the pending frame, so its latency isn't recorded.</summary>
    public void RecordFrameThrottled() => _throttledSincePresent = true;

    /// <summary>Records when the frame signal for the next draw fired.</summary>
    public void RecordFrameSignal(TimeSpan? signalAt) => _frameSignalAt = signalAt;

    /// <summary>Sets the display's refresh interval, which frames drawn from now on are attributed to.</summary>
    public void SetRefreshInterval(TimeSpan? refreshInterval) => _refreshInterval = refreshInterval;

    /// <summary>Records the beginning of a window draw.</summary>
    public void BeginDraw() => _activities.Add((true, Now, ""));

    /// <summary>Records the phases of the draw in progress.</summary>
    public void RecordDrawPhases(DrawPhases phases) => _drawPhases = phases;

    /// <summary>Starts one phase of drawing a view, returning its start for <see cref="EndView"/>.</summary>
    public TimeSpan BeginView()
    {
        _nestedViewTime.Add(TimeSpan.Zero);
        return Now;
    }

    /// <summary>Ends a view phase begun at <paramref name="start"/>, tracing it when its own work reached <see cref="Profiler.ViewTimingFloor"/>.</summary>
    public void EndView(TimeSpan start, string name, ViewPhase phase)
    {
        TimeSpan end = Now;
        TimeSpan duration = end > start ? end - start : TimeSpan.Zero;
        TimeSpan nested = TimeSpan.Zero;
        if (_nestedViewTime.Count > 0)
        {
            nested = _nestedViewTime[^1];
            _nestedViewTime.RemoveAt(_nestedViewTime.Count - 1);
        }
        if (_nestedViewTime.Count > 0)
        {
            _nestedViewTime[^1] += duration;
        }
        TimeSpan self = duration > nested ? duration - nested : TimeSpan.Zero;
        if (self >= Profiler.ViewTimingFloor && Profiler.TraceEnabled)
        {
            Profiler.RecordTraceEvent(new TraceEvent.View(new ViewTiming(name, phase, start, end, self)));
        }
    }

    /// <summary>Records the end of a window draw and returns its duration.</summary>
    public TimeSpan EndDraw(TimeSpan? dirtyAt, ulong invalidations)
    {
        if (_activities.Count == 0 || !_activities[^1].IsDraw)
        {
            return TimeSpan.Zero;
        }
        TimeSpan drawStart = _activities[^1].StartedAt;
        _activities.RemoveAt(_activities.Count - 1);
        TimeSpan? signalAt = _frameSignalAt;
        _frameSignalAt = null;
        var timing = new FrameTiming(WindowId, dirtyAt, invalidations, drawStart, Now, _refreshInterval, signalAt, _drawPhases);
        _drawPhases = default;
        RecordDrawTiming(timing);
        return timing.DrawDuration;
    }

    /// <summary>
    /// Records that a frame was presented. <paramref name="nextFrameScheduled"/> marks an animation continuing to the
    /// next present; <paramref name="sceneAnimating"/> a present that only advances scene animations.
    /// </summary>
    public void RecordPresent(TimeSpan presentStart, TimeSpan presentEnd, bool windowActive, bool nextFrameScheduled, bool sceneAnimating)
    {
        bool throttled = _throttledSincePresent;
        _throttledSincePresent = false;
        bool respondedToInput = false;
        if (_firstInputAt is { } firstInputAt && !throttled)
        {
            respondedToInput = true;
            _inputLatency.Record(presentEnd - firstInputAt);
            if (_pendingInputCount > 0)
            {
                _eventsPerFrame.Record(_pendingInputCount);
            }
        }
        _firstInputAt = null;
        _pendingInputCount = 0;

        FrameTiming? frame = _pendingFrame is { } pending ? pending with { DirtyAt = throttled ? null : pending.DirtyAt } : null;
        _pendingFrame = null;
        bool isAnimationFrame = frame is not null || sceneAnimating;
        TimeSpan? animationInterval = isAnimationFrame && _animatingAtLastPresent && windowActive && _lastPresentAt is { } last
            ? presentEnd - last
            : null;
        var present = new PresentTiming(WindowId, presentStart, presentEnd, animationInterval);
        if (isAnimationFrame)
        {
            if (animationInterval is { } interval)
            {
                _presentInterval.Record(interval);
            }
            _lastPresentAt = presentEnd;
            _animatingAtLastPresent = nextFrameScheduled && windowActive;
        }
        if (frame is not { } drawn)
        {
            return;
        }
        FramesFor(drawn.RefreshInterval).RecordPresentedFrame(drawn, present, respondedToInput);
        if (drawn.DirtyAt is { } dirtyAt)
        {
            _dirtyToPresent.Record(presentEnd - dirtyAt);
        }
        if (Profiler.TraceEnabled)
        {
            Profiler.RecordFrameEvent(new FrameEvent.Present(present));
        }
    }

    /// <summary>Records a drawn frame (also used by tests to inject frames).</summary>
    internal void RecordDrawTiming(FrameTiming timing)
    {
        _drawDuration.Record(timing.DrawDuration);
        RefreshIntervalFrames frames = FramesFor(timing.RefreshInterval);
        frames.FramesDrawn++;
        frames.DrawDuration.Record(timing.DrawDuration);
        _pendingFrame = timing;
        if (Profiler.TraceEnabled)
        {
            Profiler.RecordFrameEvent(new FrameEvent.Draw(timing));
        }
    }

    internal void RecordDrawDuration(TimeSpan duration) => _drawDuration.Record(duration);

    internal void SetFirstInputAt(TimeSpan at) => _firstInputAt = at;

    internal DurationHistogram PresentIntervalHistogram => _presentInterval;

    private RefreshIntervalFrames FramesFor(TimeSpan? refreshInterval)
    {
        foreach (RefreshIntervalFrames frames in _byRefreshInterval)
        {
            if (frames.RefreshInterval == refreshInterval)
            {
                return frames;
            }
        }
        var added = new RefreshIntervalFrames(refreshInterval);
        _byRefreshInterval.Add(added);
        return added;
    }

    /// <summary>A snapshot of the input-latency histograms.</summary>
    public InputLatencySnapshot InputLatencySnapshot() => new(_inputLatency.Clone(), _eventsPerFrame.Clone(), _midDrawEventsDropped);

    /// <summary>A snapshot of the frame-duration histograms.</summary>
    public FrameDurationSnapshot FrameDurationSnapshot() =>
        new(_dirtyToPresent.Clone(), _drawDuration.Clone(), _presentInterval.Clone(), [.. _byRefreshInterval.Select(f => f.Clone())]);
}
