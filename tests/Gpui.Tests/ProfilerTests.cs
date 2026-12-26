namespace Gpui.Tests;

/// <summary>Tracing is process-wide, so the tests that switch it run one at a time.</summary>
[CollectionDefinition(nameof(ProfilerTracing), DisableParallelization = true)]
public sealed class ProfilerTracing;

/// <summary>Ports of the frame-profiler tests in GPUI's <c>profiler.rs</c>, plus the window's profiling hooks.</summary>
[Collection(nameof(ProfilerTracing))]
public sealed class ProfilerTests : IDisposable
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16);

    private readonly bool _wasEnabled = Profiler.SetTraceEnabled(false);

    public void Dispose()
    {
        Profiler.SetTraceEnabled(false);
        Profiler.SetTraceEnabled(_wasEnabled);
    }

    private sealed class FakeClock
    {
        public TimeSpan Now;

        public void Advance(TimeSpan by) => Now += by;
    }

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    private static (WindowProfiler Profiler, FakeClock Clock) NewProfiler(ulong id)
    {
        var clock = new FakeClock { Now = TimeSpan.FromSeconds(100) };
        return (new WindowProfiler(new WindowId(id), () => clock.Now), clock);
    }

    private static void RecordTestDraw(WindowProfiler profiler, TimeSpan drawEnd) =>
        profiler.RecordDrawTiming(new FrameTiming(profiler.WindowId, drawEnd - Ms(4), 1, drawEnd - Ms(2), drawEnd, null, null, default));

    private static void DrawAndPresent(WindowProfiler profiler, TimeSpan presentedAt, bool windowActive, bool nextFrameScheduled)
    {
        RecordTestDraw(profiler, presentedAt);
        profiler.RecordPresent(presentedAt, presentedAt, windowActive, nextFrameScheduled, sceneAnimating: false);
    }

    [Fact]
    public void ViewPhasesBelowTheFloorAreNotJournaled()
    {
        var (profiler, clock) = NewProfiler(1);
        Profiler.SetTraceEnabled(true);
        var collector = new TraceCollector();
        TimeSpan tick = TimeSpan.FromMicroseconds(1);

        TimeSpan start = profiler.BeginView();
        clock.Advance(Profiler.ViewTimingFloor - tick);
        profiler.EndView(start, "Fast", ViewPhase.Paint);

        TimeSpan parentStart = profiler.BeginView();
        clock.Advance(tick);
        TimeSpan childStart = profiler.BeginView();
        clock.Advance(Profiler.ViewTimingFloor * 2);
        profiler.EndView(childStart, "SlowChild", ViewPhase.Paint);
        clock.Advance(tick);
        profiler.EndView(parentStart, "FastParent", ViewPhase.Paint);

        start = profiler.BeginView();
        clock.Advance(Profiler.ViewTimingFloor);
        profiler.EndView(start, "AtFloor", ViewPhase.Prepaint);

        var journaled = collector.CollectUnseen().OfType<TraceEvent.View>().Select(v => (v.Timing.Name, v.Timing.Phase, v.Timing.SelfDuration)).ToList();
        Assert.Equal([("SlowChild", ViewPhase.Paint, Profiler.ViewTimingFloor * 2), ("AtFloor", ViewPhase.Prepaint, Profiler.ViewTimingFloor)], journaled);
    }

    [Fact]
    public void FrameWorkStartsAtTheLaterOfSignalAndInvalidation()
    {
        TimeSpan refresh = Ms(10);
        FrameTiming FrameWith(double? dirty, double? signal) =>
            new(new WindowId(1), dirty is { } d ? Ms(d) : null, 1, Ms(1), Ms(2), refresh, signal is { } s ? Ms(s) : null, default);
        TimeSpan? Work(double? dirty, double? signal) => FrameWith(dirty, signal).Work(Ms(50));

        Assert.Equal(Ms(42), Work(0, 8));
        Assert.Equal(Ms(10), Work(0, 40));
        Assert.Equal(Ms(45), Work(5, 0));
        Assert.Equal(Ms(50), Work(null, 0));
        Assert.Null(Work(0, null));

        FrameTiming frame = FrameWith(0, 0);
        foreach ((double submitted, ulong missed) in new (double, ulong)[] { (7, 0), (10, 0), (20, 1), (25, 2) })
        {
            Assert.Equal(missed, frame.MissedRefreshes(Ms(submitted)));
        }
    }

    [Fact]
    public void FramesAreSplitByRefreshIntervalAndClassified()
    {
        var (profiler, _) = NewProfiler(1);
        TimeSpan sixty = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60);
        TimeSpan oneTwenty = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 120);
        TimeSpan threeSixty = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 360);
        TimeSpan At(double ms) => TimeSpan.FromSeconds(10) + Ms(ms);
        (TimeSpan? Refresh, double? Signal, double PresentStart, bool Input)[] frames =
        [
            (sixty, 1, 5, true),
            (sixty, 0, 40, true),
            (sixty, null, 5, false),
            (sixty, 40, 42, false),
            (oneTwenty, 0, 12, false),
            (threeSixty, 0, 6, false),
            (threeSixty, 0, 9, false),
            (null, 0, 2, false),
        ];
        foreach (var frame in frames)
        {
            profiler.SetRefreshInterval(frame.Refresh);
            profiler.RecordDrawTiming(new FrameTiming(profiler.WindowId, At(0), 1, At(0), At(1), frame.Refresh, frame.Signal is { } s ? At(s) : null, default));
            if (frame.Input)
            {
                profiler.SetFirstInputAt(At(0));
            }
            profiler.RecordPresent(At(frame.PresentStart), At(frame.PresentStart + 1), true, false, false);
        }

        FrameDurationSnapshot snapshot = profiler.FrameDurationSnapshot();
        RefreshIntervalFrames FramesFor(TimeSpan? interval) => snapshot.ByRefreshInterval.Single(f => f.RefreshInterval == interval);
        ulong[] WorkBuckets(DurationHistogram work, TimeSpan interval)
        {
            ReadOnlySpan<ulong> percents = Profiler.FrameWorkBucketsPercent;
            var bounds = new ulong[percents.Length];
            for (int i = 0; i < bounds.Length; i++)
            {
                bounds[i] = (ulong)(interval.Ticks * (long)percents[i] / 100 * 100);
            }
            return Profiler.HistogramBucketCounts(work, bounds);
        }

        RefreshIntervalFrames s60 = FramesFor(sixty);
        Assert.Equal(4UL, s60.FramesDrawn);
        Assert.Equal(2UL, s60.FramesOnTime);
        Assert.Equal(1UL, s60.FramesLate);
        Assert.Equal(2UL, s60.MissedRefreshes);
        Assert.Equal(1UL, s60.FramesUnmeasured);
        Assert.Equal([2UL, 0, 0, 0, 0, 0, 1, 0], WorkBuckets(s60.Work, sixty));
        Assert.Equal(1UL, s60.InputFramesOnTime);
        Assert.Equal(1UL, s60.InputFramesLate);
        Assert.Equal([1UL, 0, 0, 0, 0, 0, 1, 0], WorkBuckets(s60.InputWork, sixty));

        RefreshIntervalFrames s120 = FramesFor(oneTwenty);
        Assert.Equal(1UL, s120.FramesLate);
        Assert.Equal(1UL, s120.MissedRefreshes);
        Assert.Equal(0UL, s120.InputFramesLate);

        RefreshIntervalFrames s360 = FramesFor(threeSixty);
        Assert.Equal(1UL, s360.FramesOnTime);
        Assert.Equal(1UL, s360.FramesLate);
        Assert.Equal(5UL, s360.MissedRefreshes);

        RefreshIntervalFrames unknown = FramesFor(null);
        Assert.Equal(1UL, unknown.FramesDrawn);
        Assert.Equal(1UL, unknown.FramesOnTime);
        Assert.Equal(0UL, unknown.MissedRefreshes);

        FrameDurationSnapshot later = profiler.FrameDurationSnapshot();
        RefreshIntervalFrames delta = later.ByRefreshInterval[0].Since(snapshot.ByRefreshInterval[0]);
        Assert.Equal(0UL, delta.FramesDrawn + delta.FramesOnTime + delta.FramesLate);
        Assert.Equal(0UL, delta.DrawDuration.Len + delta.Work.Len + delta.InputWork.Len);
    }

    [Fact]
    public void RecordsDrawEventsOnlyWhileTracing()
    {
        var (profiler, clock) = NewProfiler(0xD0A0);
        TimeSpan dirtyAt = clock.Now;
        var collector = new FrameTimingCollector();
        profiler.BeginDraw();
        profiler.EndDraw(dirtyAt, 3);
        Assert.DoesNotContain(collector.CollectUnseen(), e => e.WindowId == profiler.WindowId);

        Profiler.SetTraceEnabled(true);
        collector = new FrameTimingCollector();
        profiler.BeginDraw();
        profiler.EndDraw(dirtyAt, 3);
        FrameTiming timing = collector.CollectUnseen().OfType<FrameEvent.Draw>().Single(e => e.WindowId == profiler.WindowId).Timing;
        Assert.Equal(dirtyAt, timing.DirtyAt);
        Assert.Equal(3UL, timing.Invalidations);
        Assert.True(timing.DrawStart >= dirtyAt);
    }

    [Fact]
    public void RecordsPresentEventsForNewlyDrawnFrames()
    {
        Profiler.SetTraceEnabled(true);
        var (profiler, clock) = NewProfiler(0xA11E);
        TimeSpan start = clock.Now;
        var collector = new FrameTimingCollector();
        RecordTestDraw(profiler, start);
        profiler.RecordPresent(start, start, true, true, false);
        RecordTestDraw(profiler, start + Frame);
        profiler.RecordPresent(start + Frame, start + Frame, true, true, false);
        profiler.RecordPresent(start + Frame * 1.5, start + Frame * 1.5, true, true, false);
        var presents = collector.CollectUnseen().OfType<FrameEvent.Present>().Where(e => e.WindowId == profiler.WindowId).ToList();
        Assert.Equal(2, presents.Count);
        Assert.Null(presents[0].Timing.AnimationInterval);
        Assert.Equal(Frame, presents[1].Timing.AnimationInterval);
        Assert.Equal(1UL, profiler.PresentIntervalHistogram.Len);
        Assert.True(profiler.PresentIntervalHistogram.Max >= (ulong)Frame.Ticks * 100);
    }

    [Fact]
    public async Task ThreadCollectorIgnoresDrawsFromOtherThreads()
    {
        using IDisposable scope = Profiler.TraceScope();
        var windowId = new WindowId(0xB3AC);
        var local = FrameTimingCollector.ForCurrentThread();
        var global = new FrameTimingCollector();
        void Draw()
        {
            var profiler = new WindowProfiler(windowId, () => TimeSpan.Zero);
            profiler.BeginDraw();
            profiler.EndDraw(null, 0);
        }
        // Draw here first: after the await the test may continue on another thread.
        Draw();
        Assert.Single(local.CollectUnseen(), e => e.WindowId == windowId);
        await Task.Factory.StartNew(Draw, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.Equal(2, global.CollectUnseen().Count(e => e.WindowId == windowId));
    }

    [Fact]
    public void DisablingTracingClearsFrameEvents()
    {
        Profiler.SetTraceEnabled(true);
        var (profiler, _) = NewProfiler(0xC1EA);
        var collector = new FrameTimingCollector();
        profiler.BeginDraw();
        profiler.EndDraw(null, 0);
        Profiler.SetTraceEnabled(false);
        Assert.DoesNotContain(collector.CollectUnseen(), e => e.WindowId == profiler.WindowId);
    }

    [Fact]
    public void RecordsIntervalsOnlyBetweenAnimationFrames()
    {
        var (profiler, clock) = NewProfiler(1);
        TimeSpan start = clock.Now;
        DrawAndPresent(profiler, start, true, true);
        Assert.Equal(0UL, profiler.PresentIntervalHistogram.Len);
        DrawAndPresent(profiler, start + Frame, true, true);
        Assert.Equal(1UL, profiler.PresentIntervalHistogram.Len);
        DrawAndPresent(profiler, start + Frame * 2, true, false);
        Assert.Equal(2UL, profiler.PresentIntervalHistogram.Len);
        DrawAndPresent(profiler, start + Frame * 100, true, true);
        Assert.Equal(2UL, profiler.PresentIntervalHistogram.Len);
    }

    [Fact]
    public void MissedFramesStretchTheRecordedInterval()
    {
        var (profiler, clock) = NewProfiler(2);
        DrawAndPresent(profiler, clock.Now, true, true);
        DrawAndPresent(profiler, clock.Now + Frame * 5, true, true);
        Assert.True(profiler.PresentIntervalHistogram.Max >= (ulong)(Frame * 4).Ticks * 100);
    }

    [Fact]
    public void IgnoresRePresentsOfUnchangedFrames()
    {
        var (profiler, clock) = NewProfiler(3);
        TimeSpan start = clock.Now;
        DrawAndPresent(profiler, start, true, true);
        profiler.RecordPresent(start + Frame / 2, start + Frame / 2, true, true, false);
        DrawAndPresent(profiler, start + Frame, true, true);
        Assert.Equal(1UL, profiler.PresentIntervalHistogram.Len);
        Assert.True(profiler.PresentIntervalHistogram.Max >= (ulong)(Frame * 3 / 4).Ticks * 100);
    }

    [Fact]
    public void RecordsIntervalsBetweenPresentsOfSceneAnimations()
    {
        var (profiler, clock) = NewProfiler(10);
        TimeSpan start = clock.Now;
        DrawAndPresent(profiler, start, true, true);
        for (int frame = 1; frame <= 3; frame++)
        {
            profiler.RecordPresent(start + Frame * frame, start + Frame * frame, true, true, true);
        }
        Assert.Equal(3UL, profiler.PresentIntervalHistogram.Len);
        Assert.True(profiler.PresentIntervalHistogram.Max < (ulong)(Frame * 2).Ticks * 100);
        profiler.RecordPresent(start + Frame * 4, start + Frame * 4, true, false, true);
        profiler.RecordPresent(start + Frame * 50, start + Frame * 50, true, true, true);
        Assert.Equal(4UL, profiler.PresentIntervalHistogram.Len);
    }

    [Fact]
    public void SkipsIntervalsForInactiveWindows()
    {
        var (profiler, clock) = NewProfiler(4);
        TimeSpan start = clock.Now;
        DrawAndPresent(profiler, start, false, true);
        DrawAndPresent(profiler, start + Frame, false, true);
        Assert.Equal(0UL, profiler.PresentIntervalHistogram.Len);
        DrawAndPresent(profiler, start + Frame * 2, true, true);
        Assert.Equal(0UL, profiler.PresentIntervalHistogram.Len);
        DrawAndPresent(profiler, start + Frame * 3, true, true);
        Assert.Equal(1UL, profiler.PresentIntervalHistogram.Len);
    }

    [Fact]
    public void RecordsDirtyToPresentDurations()
    {
        var (profiler, clock) = NewProfiler(8);
        TimeSpan drawEnd = clock.Now;
        TimeSpan presentEnd = drawEnd + Ms(6);
        RecordTestDraw(profiler, drawEnd);
        profiler.RecordPresent(presentEnd, presentEnd, true, false, false);
        DurationHistogram histogram = profiler.FrameDurationSnapshot().DirtyToPresent;
        Assert.Equal(1UL, histogram.Len);
        Assert.True(histogram.Max >= 10_000_000);
    }

    [Fact]
    public void RecordsEveryDrawDuration()
    {
        var (profiler, _) = NewProfiler(5);
        profiler.RecordDrawDuration(Ms(2));
        profiler.RecordDrawDuration(Ms(40));
        DurationHistogram histogram = profiler.FrameDurationSnapshot().DrawDuration;
        Assert.Equal(2UL, histogram.Len);
        Assert.True(histogram.Max >= 39_000_000);
    }

    [Fact]
    public void RecordsInputLatencyAtTheFramePresentationTimestamp()
    {
        var (profiler, clock) = NewProfiler(6);
        TimeSpan firstInputAt = clock.Now;
        TimeSpan presentedAt = firstInputAt + Ms(12);
        profiler.BeginInputAt(firstInputAt, "test");
        profiler.EndInput(true);
        profiler.BeginInputAt(firstInputAt + Ms(2), "test");
        profiler.EndInput(true);
        RecordTestDraw(profiler, presentedAt);
        profiler.RecordPresent(presentedAt, presentedAt, true, false, false);
        InputLatencySnapshot snapshot = profiler.InputLatencySnapshot();
        Assert.Equal(1UL, snapshot.Latency.Len);
        Assert.True(snapshot.Latency.Max >= 12_000_000);
        Assert.Equal(1UL, snapshot.EventsPerFrame.Len);
        Assert.Equal(2UL, snapshot.EventsPerFrame.Max);
        Assert.Equal(0UL, snapshot.MidDrawEventsDropped);
    }

    [Fact]
    public void ExcludesInputThatArrivesDuringADraw()
    {
        var (profiler, clock) = NewProfiler(7);
        profiler.BeginDraw();
        profiler.BeginInputAt(clock.Now, "test");
        profiler.EndInput(true);
        profiler.EndDraw(null, 0);
        InputLatencySnapshot snapshot = profiler.InputLatencySnapshot();
        Assert.True(snapshot.Latency.IsEmpty);
        Assert.True(snapshot.EventsPerFrame.IsEmpty);
        Assert.Equal(1UL, snapshot.MidDrawEventsDropped);
    }

    [Fact]
    public void OverlappingTraceScopesKeepTracingEnabled()
    {
        IDisposable first = Profiler.TraceScope();
        IDisposable second = Profiler.TraceScope();
        Assert.True(Profiler.TraceEnabled);
        first.Dispose();
        Assert.True(Profiler.TraceEnabled);
        second.Dispose();
        Assert.False(Profiler.TraceEnabled);
    }

    [Fact]
    public void HistogramBucketsKeepThreeSignificantDigits()
    {
        var histogram = new DurationHistogram();
        foreach (ulong value in new ulong[] { 0, 5, 1023, 1024, 4_000_000, 16_666_667, 40_000_000 })
        {
            histogram.Record(value);
        }
        Assert.Equal(7UL, histogram.Len);
        Assert.Equal(0UL, histogram.Min);
        Assert.InRange(histogram.Max, 40_000_000UL, 40_040_000UL);
        Assert.Equal(4UL, histogram.CountBetween(0, 1024));
        Assert.Equal(1UL, histogram.CountBetween(3_996_000, 4_004_000));
        Assert.Equal([4UL, 1, 1, 1], Profiler.HistogramBucketCounts(histogram, [1_000_000, 10_000_000, 20_000_000]));
        DurationHistogram copy = histogram.Clone();
        histogram.Record(TimeSpan.FromMilliseconds(5));
        Assert.Equal(1UL, histogram.Since(copy).Len);
    }

    private sealed record Ping : IAction;

    private sealed class Counter : IRender<Counter>
    {
        public int Count;

        public IIntoElement Render(Window window, Context<Counter> cx) =>
            Div().WithId("counter").Size(Px(50))
                .OnAction<Ping>((_, _, app) => cx.Entity.Update(app, (c, ccx) =>
                {
                    c.Count++;
                    ccx.Notify();
                }));
    }

    [Fact]
    public void WindowsReportDrawsActionsInputsAndInvalidations()
    {
        Profiler.SetTraceEnabled(true);
        var cx = new TestAppContext(0);
        var frames = new FrameTimingCollector();
        var traces = new TraceCollector();
        var (counter, vcx) = cx.AddWindowView<Counter>((_, _) => new Counter());
        WindowId id = vcx.Window.Id;
        Assert.Contains(frames.CollectUnseen(), e => e is FrameEvent.Draw && e.WindowId == id);

        // Two invalidations 5 ms apart are coalesced into one frame, dirty since the first.
        TimeSpan firstNotify = cx.Scheduler.Now;
        vcx.Window.Invalidate();
        cx.Scheduler.AdvanceClock(Ms(5));
        vcx.Window.Invalidate();
        vcx.RunUntilParkedWithFrame();
        List<FrameEvent> drawn = frames.CollectUnseen();
        FrameTiming frame = drawn.OfType<FrameEvent.Draw>().Last(e => e.WindowId == id).Timing;
        Assert.Equal(firstNotify, frame.DirtyAt);
        Assert.True(frame.Invalidations >= 2);
        Assert.Equal(cx.Scheduler.Now, frame.DrawEnd);
        Assert.Equal(frame.DirtyToDrawDuration, cx.Scheduler.Now - firstNotify);
        Assert.Contains(drawn, e => e.WindowId == id && e is FrameEvent.Present);

        vcx.Window.DispatchAction(new Ping());
        vcx.SimulateMouseMove(new Point<Pixels>(10, 10));
        List<TraceEvent> events = traces.CollectUnseen();
        Assert.Contains(events, e => e is TraceEvent.Action { Timing.Name: nameof(Ping) });
        Assert.Contains(events, e => e is TraceEvent.Input { Timing.Kind: nameof(MouseMoveEvent) });
        Assert.True(vcx.Window.Profiler.FrameDurationSnapshot().DrawDuration.Len >= 2);
    }
}
