namespace Gpui.Tests;

/// <summary>
/// Line layouts are cached per window (GPUI's per-window <c>WindowTextSystem</c>): a cached view
/// keeps its layouts alive while it's reused even when other windows draw in between.
/// </summary>
public class MultiWindowTextLayoutTests
{
    private sealed class CountingTextSystem : IPlatformTextSystem
    {
        private readonly TestTextSystem _inner = new();
        public readonly Dictionary<string, int> Layouts = [];

        public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts) => _inner.AddFonts(fonts);
        public IReadOnlyList<string> AllFontNames() => _inner.AllFontNames();
        public FontId FontId(Font font) => _inner.FontId(font);
        public FontMetrics FontMetrics(FontId fontId) => _inner.FontMetrics(fontId);
        public Bounds<Pixels> TypographicBounds(FontId fontId, GlyphId glyphId) => _inner.TypographicBounds(fontId, glyphId);
        public Size<Pixels> Advance(FontId fontId, GlyphId glyphId) => _inner.Advance(fontId, glyphId);
        public GlyphId? GlyphForChar(FontId fontId, int codepoint) => _inner.GlyphForChar(fontId, codepoint);
        public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph) => _inner.GlyphRasterBounds(glyph);
        public RasterizedTile? RasterizeGlyph(in RenderGlyphParams glyph, Bounds<DevicePixels> rasterBounds) => _inner.RasterizeGlyph(glyph, rasterBounds);

        public LineLayout LayoutLine(ReadOnlySpan<char> text, Pixels fontSize, ReadOnlySpan<FontRun> runs)
        {
            string key = text.ToString();
            Layouts[key] = Layouts.GetValueOrDefault(key) + 1;
            return _inner.LayoutLine(text, fontSize, runs);
        }
    }

    private sealed class LabelView : IRender<LabelView>
    {
        public required string Text;
        public int Renders;

        public IIntoElement Render(Window window, Context<LabelView> cx)
        {
            Renders++;
            return Div().Size(Px(100)).Child(Text);
        }
    }

    private sealed class HostView : IRender<HostView>
    {
        public required Entity<LabelView> Label;

        public IIntoElement Render(Window window, Context<HostView> cx) =>
            Div().Size(Px(200)).Child(Label.Cached(new StyleRefinement().Size(Px(100))));
    }

    private static void NotifyRoot<T>(TestAppContext cx, TestWindowHandle<T> window) where T : class, IRender<T> =>
        cx.Update(app => window.RootView.Update(app, (_, vcx) => vcx.Notify()));

    [Fact]
    public void CachedViewKeepsItsLayoutsWhileOtherWindowsDraw()
    {
        var text = new CountingTextSystem();
        var cx = new TestAppContext(0, text);
        var first = cx.OpenWindow((_, app) => app.New(() => new HostView { Label = app.New(() => new LabelView { Text = "first window" }) }));
        var second = cx.OpenWindow((_, app) => app.New(() => new HostView { Label = app.New(() => new LabelView { Text = "second window" }) }));
        Assert.Equal(1, text.Layouts["first window"]);

        // The windows take turns drawing; both labels are reused every time.
        for (int i = 0; i < 4; i++)
        {
            NotifyRoot(cx, first);
            NotifyRoot(cx, second);
        }
        LabelView Label(TestWindowHandle<HostView> window) => cx.Update(app => window.RootView.Read(app).Label.Read(app));
        Assert.Equal(1, Label(first).Renders);

        // Rendering the first label again finds its layout still cached.
        cx.Update(app => first.RootView.Read(app).Label.Update(app, (_, lcx) => lcx.Notify()));
        cx.RunFrame();
        Assert.Equal(2, Label(first).Renders);
        Assert.Equal(1, text.Layouts["first window"]);
        Assert.Equal(1, text.Layouts["second window"]);
    }

    [Fact]
    public void LayoutsUsedByOneWindowAreDroppedWhenItStopsUsingThem()
    {
        var text = new CountingTextSystem();
        var cx = new TestAppContext(0, text);
        var window = cx.OpenWindow((_, app) => app.New(() => new LabelView { Text = "transient" }));
        cx.Update(app => window.RootView.Update(app, (view, vcx) =>
        {
            view.Text = "other";
            vcx.Notify();
        }));
        cx.RunFrame();
        NotifyRoot(cx, window);
        cx.Update(app => window.RootView.Update(app, (view, vcx) =>
        {
            view.Text = "transient";
            vcx.Notify();
        }));
        cx.RunFrame();
        Assert.Equal(2, text.Layouts["transient"]);
    }
}
