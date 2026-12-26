namespace Gpui.Tests;

/// <summary>
/// Entities read while a window draws keep the window subscribed to them (GPUI's
/// <c>accessed_entities</c> / <c>record_frame_entity_accesses</c>): when one notifies, the window
/// redraws even if no view observes it. Cached views replay what they read so the window stays
/// subscribed while their output is reused; like GPUI, reading a model doesn't make a cached view
/// render again by itself (the view must be notified).
/// </summary>
public class AccessedEntityTests
{
    private sealed class Counter
    {
        public int Value;
    }

    private sealed class ReaderView : IRender<ReaderView>
    {
        public required Entity<Counter> Counter;
        public int Renders;
        public int Seen;

        public IIntoElement Render(Window window, Context<ReaderView> cx)
        {
            Renders++;
            Seen = Counter.Read(cx).Value;
            return Div().Size(Px(50));
        }
    }

    private sealed class HostView : IRender<HostView>
    {
        public required Entity<ReaderView> Reader;
        public bool Cache = true;
        public int Renders;

        public IIntoElement Render(Window window, Context<HostView> cx)
        {
            Renders++;
            return Div().Size(Px(200)).Child(Cache ? Reader.Cached(new StyleRefinement().Size(Px(50))) : Reader.AsView());
        }
    }

    private static void Bump(TestAppContext cx, Entity<Counter> counter)
    {
        cx.Update(app => counter.Update(app, (c, ccx) =>
        {
            c.Value++;
            ccx.Notify();
        }));
        cx.RunFrame();
    }

    [Fact]
    public void ViewReadingAnUnobservedModelRendersAgainWhenItNotifies()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        var window = cx.OpenWindow((_, app) => app.New(() => new ReaderView { Counter = counter }));
        int frames = window.Window.FrameCount;

        Bump(cx, counter);

        Assert.Equal(frames + 1, window.Window.FrameCount);
        ReaderView view = cx.Update(app => window.RootView.Read(app));
        Assert.Equal(2, view.Renders);
        Assert.Equal(1, view.Seen);
    }

    [Fact]
    public void ModelNotReadDuringTheDrawDoesNotRedraw()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        Entity<Counter> other = cx.New(() => new Counter());
        var window = cx.OpenWindow((_, app) => app.New(() => new ReaderView { Counter = counter }));
        int frames = window.Window.FrameCount;

        Bump(cx, other);

        Assert.Equal(frames, window.Window.FrameCount);
    }

    [Fact]
    public void ReadsOutsideTheDrawDoNotSubscribeTheWindow()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        Entity<Counter> other = cx.New(() => new Counter());
        var window = cx.OpenWindow((_, app) => app.New(() => new ReaderView { Counter = counter }));
        cx.Update(app => other.Read(app));
        cx.RunFrame();
        int frames = window.Window.FrameCount;

        Bump(cx, other);

        Assert.Equal(frames, window.Window.FrameCount);
    }

    [Fact]
    public void ReusedCachedViewKeepsTheWindowSubscribedToWhatItRead()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        var window = cx.OpenWindow((_, app) => app.New(() => new HostView
        {
            Reader = app.New(() => new ReaderView { Counter = counter }),
        }));
        ReaderView Reader() => cx.Update(app => window.RootView.Read(app).Reader.Read(app));

        // Two frames in which the host renders and the cached reader is replayed.
        for (int i = 0; i < 2; i++)
        {
            cx.Update(app => window.RootView.Update(app, (_, vcx) => vcx.Notify()));
            cx.RunFrame();
        }
        Assert.Equal(1, Reader().Renders);
        int frames = window.Window.FrameCount;

        Bump(cx, counter);

        // The window redraws; as in GPUI the cached reader itself isn't notified, so it's reused.
        Assert.Equal(frames + 1, window.Window.FrameCount);
        Assert.Equal(1, Reader().Renders);

        // Uncached, the reader renders on every redraw, so it sees the new value.
        cx.Update(app => window.RootView.Update(app, (host, vcx) =>
        {
            host.Cache = false;
            vcx.Notify();
        }));
        cx.RunFrame();
        Bump(cx, counter);
        Assert.Equal(2, Reader().Seen);
    }

    [Fact]
    public void OnlyWindowsThatReadTheModelRedraw()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> counter = cx.New(() => new Counter());
        Entity<Counter> other = cx.New(() => new Counter());
        var reading = cx.OpenWindow((_, app) => app.New(() => new ReaderView { Counter = counter }));
        var notReading = cx.OpenWindow((_, app) => app.New(() => new ReaderView { Counter = other }));
        int readingFrames = reading.Window.FrameCount;
        int otherFrames = notReading.Window.FrameCount;

        Bump(cx, counter);

        Assert.Equal(readingFrames + 1, reading.Window.FrameCount);
        Assert.Equal(otherFrames, notReading.Window.FrameCount);
    }

    [Fact]
    public void WindowStopsRedrawingForModelsItNoLongerReads()
    {
        var cx = new TestAppContext(0);
        Entity<Counter> first = cx.New(() => new Counter());
        Entity<Counter> second = cx.New(() => new Counter());
        var window = cx.OpenWindow((_, app) => app.New(() => new ReaderView { Counter = first }));
        cx.Update(app => window.RootView.Update(app, (view, vcx) =>
        {
            view.Counter = second;
            vcx.Notify();
        }));
        cx.RunFrame();
        int frames = window.Window.FrameCount;

        Bump(cx, first);

        Assert.Equal(frames, window.Window.FrameCount);
    }
}
