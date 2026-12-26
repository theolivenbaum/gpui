namespace Gpui.Tests;

/// <summary>
/// Regressions found by comparing the visual scene catalog with the original Rust renders
/// (<c>tests/Gpui.VisualTests/Original</c>).
/// </summary>
public class OriginalParityTests
{
    private static readonly Hsla Marker = Rgb(0x123456);

    private static Quad MarkerQuad(Scene scene) =>
        scene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == Marker);

    private static (float X, float Y, float W, float H) Box(in Quad quad) =>
        (quad.Bounds.Origin.X.Value, quad.Bounds.Origin.Y.Value, quad.Bounds.Size.Width.Value, quad.Bounds.Size.Height.Value);

    private static Div MarkerRow() => Div().H(Px(24)).WFull().Bg(Marker);

    private sealed class PaddedView(Func<IIntoElement> padded) : IRender<PaddedView>
    {
        public IIntoElement Render(Window window, Context<PaddedView> cx) =>
            Div().Size(Px(400)).Child(Div().Relative().W(Px(200)).Child(padded()));
    }

    // In Taffy every percentage padding resolves against the containing block's width:
    // 10% of a 200 px wide parent is 20 px on all four sides.
    [Fact]
    public void PercentagePaddingOfADivResolvesAgainstTheParentWidth()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new PaddedView(() => Div().W(Px(160)).H(Px(64)).P(Relative(0.1f)).Child(MarkerRow()))));
        Quad quad = MarkerQuad(window.Scene);
        Assert.Equal((20f, 20f, 120f, 24f), Box(quad));
    }

    [Fact]
    public void PercentagePaddingOfAListResolvesAgainstTheParentWidth()
    {
        var cx = new TestAppContext(0);
        var state = new ListState(1, ListAlignment.Top, Px(0));
        var window = cx.OpenWindow((_, app) => app.New(() => new PaddedView(() => List(state, (_, _, _) => MarkerRow()).W(Px(160)).H(Px(64)).P(Relative(0.1f)))));
        Quad quad = MarkerQuad(window.Scene);
        Assert.Equal((20f, 20f, 120f, 24f), Box(quad));
    }

    [Fact]
    public void PercentagePaddingOfAUniformListResolvesAgainstTheParentWidth()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new PaddedView(() => UniformList("padded", 1, (range, _, _) => [MarkerRow()]).W(Px(160)).H(Px(64)).P(Relative(0.1f)))));
        Quad quad = MarkerQuad(window.Scene);
        Assert.Equal((20f, 20f, 120f, 24f), Box(quad));
    }

    private sealed class FnView(Func<IIntoElement> render) : IRender<FnView>
    {
        public IIntoElement Render(Window window, Context<FnView> cx) => render();
    }

    private static uint RowColor(int index) => 0x200000u + (uint)index;

    // Rust keeps a list's scroll position as an item and an offset into it, so scrolling to row 50
    // shows row 50 at the top even though rows are measured taller than the estimate. The port kept a
    // pixel offset computed from estimated heights and showed row 47.
    [Fact]
    public void ListScrollToStaysOnTheItemWhenMeasuredHeightsReplaceEstimates()
    {
        var cx = new TestAppContext(0);
        var state = new ListState(200, ListAlignment.Top, Px(200));
        state.ScrollTo(new ListOffset(50, Px(10.5f)));
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() =>
            Div().W(Px(200)).H(Px(300)).Child(List(state, (index, _, _) => Div().WFull().H(Px(24 + (index % 4 * 12))).Bg(Rgb(RowColor(index)))).SizeFull()))));

        Quad top = window.Scene.Quads.AsSpan().ToArray().Where(q => q.Bounds.Origin.Y.Value <= 0).MaxBy(q => q.Bounds.Origin.Y.Value);
        Assert.Equal(Rgb(RowColor(50)), top.Background.SolidColor);
        // -10.5 snaps half toward zero, like Rust's `pixel_snap`.
        Assert.Equal(-10f, top.Bounds.Origin.Y.Value);
        Assert.Equal(new ListOffset(50, Px(10.5f)), state.LogicalScrollTop);
    }

    // Rust measures text without a wrap width for min-content, so a flex item holding text doesn't
    // shrink below its unwrapped width (the port wrapped "border + shadow" to two lines).
    [Fact]
    public void TextMinContentWidthIsItsUnwrappedWidth()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() =>
            Div().Flex().FlexCol().Child(Div().Flex().W(Px(20)).Child(Div().Bg(Marker).Child("border + shadow"))).Child(Div().Flex().Child(Div().Bg(Rgb(0x654321)).Child("border + shadow"))))));

        Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
        Quad narrow = quads.Single(q => q.Background.SolidColor == Marker);
        Quad wide = quads.Single(q => q.Background.SolidColor == Rgb(0x654321));
        Assert.Equal(wide.Bounds.Size, narrow.Bounds.Size);
        Assert.True(narrow.Bounds.Size.Width.Value > 20);
    }

    // Rust lays out in device pixels with every authored length rounded to a whole device pixel
    // first: at 1.5x two 19 px rows take 28 + 28 device pixels, not round(57) = 57.
    [Fact]
    public void LayoutRoundsAuthoredLengthsToDevicePixelsBeforeLayout()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() =>
            Div().Flex().FlexCol().Child(Div().H(Px(19))).Child(Div().H(Px(19))).Child(Div().H(Px(10)).W(Px(10)).Bg(Marker)))));
        window.PlatformWindow.ScaleFactor = 1.5f;
        window.Refresh();

        Assert.Equal((0f, 56f, 15f, 15f), Box(MarkerQuad(window.Scene)));
    }

    // Rust snaps quad edges half toward zero (`round_to_device_pixel`), not half to even.
    [Fact]
    public void QuadEdgesSnapHalfTowardZero()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() =>
            new Canvas((bounds, w, _) => w.PaintQuad(PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(Px(2.5f), Px(3.5f)), new Size<Pixels>(Px(4), Px(4))), Marker))).SizeFull())));

        Assert.Equal((2f, 3f, 4f, 4f), Box(MarkerQuad(window.Scene)));
    }

    // Rust's paint_line keeps one underline going across decoration runs with the same underline
    // style, so the line is snapped once at its ends rather than once per run. An underline without a
    // color takes the run's color and is compared unresolved, so it starts again at every run.
    [Fact]
    public void UnderlinesWithTheSameStyleContinueAcrossRuns()
    {
        var underline = new UnderlineStyle(Px(1), Rgb(0x0000ff), false);
        Underline[] Paint(UnderlineStyle style)
        {
            var cx = new TestAppContext(0);
            var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() =>
                Div().Child(StyledText("plain bold").WithHighlights([(0..6, new HighlightStyle(Underline: style)), (6..10, new HighlightStyle(Underline: style, Color: Rgb(0xff0000)))])))));
            return window.Scene.Underlines.AsSpan().ToArray();
        }

        Underline whole = Assert.Single(Paint(underline));
        Assert.Equal(0f, whole.Bounds.Origin.X.Value);
        Assert.Equal(2, Paint(underline with { Color = null }).Length);
    }

    // Rust paints a strikethrough as a snapped underline primitive (`paint_strikethrough`) halfway
    // between the baseline and half the ascent, not as a quad 0.35 ascent above the baseline.
    [Fact]
    public void StrikethroughIsAnUnderlinePrimitive()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() => Div().LineThrough().Child("Hi"))));
        Underline strike = Assert.Single(window.Scene.Underlines.AsSpan().ToArray());
        Assert.False((bool)strike.Wavy);
        Assert.Empty(window.Scene.Quads.AsSpan().ToArray());
        Assert.Equal(strike.Bounds.Origin.Y.Value, MathF.Round(strike.Bounds.Origin.Y.Value));
    }

    // Rust's text measure snaps the line height to device pixels: 20 px × φ = 32.36 px is 48.54 dp at
    // 1.5x, so a line is 49 dp tall, not 1.5 × round(32.36) = 48 dp.
    [Fact]
    public void TextLineHeightSnapsToDevicePixels()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() => Div().Flex().Child(Div().TextSize(Px(20)).Bg(Marker).Child("Hi")))));
        window.PlatformWindow.ScaleFactor = 1.5f;
        window.Refresh();
        Assert.Equal(49f, MarkerQuad(window.Scene).Bounds.Size.Height.Value);
    }

    // GPUI's ScrollHandle: an offset set before the first draw scrolls the tracked div, clamped to its
    // content, and the handle reports the bounds and the largest offset.
    [Fact]
    public void ScrollHandleScrollsTheTrackedDiv()
    {
        var cx = new TestAppContext(0);
        var handle = new ScrollHandle();
        handle.SetOffset(new Point<Pixels>(0, -37.5f));
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() =>
            Div().WithId("scrolled").Size(Px(48)).OverflowYScroll().TrackScroll(handle)
                .Children(Enumerable.Range(0, 10).Select(i => (IIntoElement)Div().H(Px(12)).WFull().FlexNone().Bg(Rgb(RowColor(i))))))));

        // Row 3 starts at 36 px; the offset -37.5 snaps half toward zero to -37.
        Quad row3 = window.Scene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == Rgb(RowColor(3)));
        Assert.Equal(-1f, row3.Bounds.Origin.Y.Value);
        Assert.Equal(new Point<Pixels>(0, -37.5f), handle.Offset);
        Assert.Equal(new Size<Pixels>(0, 120 - 48), handle.MaxOffset);

        handle.SetOffset(new Point<Pixels>(0, -500));
        window.Refresh();
        Assert.Equal(new Point<Pixels>(0, -72), handle.Offset);
    }

    // Rust truncates overflowing text with its ellipsis (`truncate_line`). The test text system
    // advances 9.6 px per character at 16 px: in 60 px, "abcde" and "…" fit.
    [Theory]
    [InlineData(TextOverflowSide.End, 6)]
    [InlineData(TextOverflowSide.Start, 6)]
    [InlineData(TextOverflowSide.Middle, 5)] // "abc…l": two thirds of the budget in front
    public void OverflowingTextIsTruncatedWithAnEllipsis(TextOverflowSide side, int glyphs)
    {
        var cx = new TestAppContext(0);
        var overflow = new TextOverflow("…", side);
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() =>
            Div().W(Px(60)).OverflowHidden().WhitespaceNowrap().TextOverflow(overflow).Child("abcdefghijkl"))));
        Assert.Equal(glyphs, window.Scene.MonochromeSprites.Count);
    }

    // Rust's `line_clamp` keeps the rest of the text on the last allowed row (it overflows
    // horizontally) instead of painting more rows.
    [Fact]
    public void LineClampPaintsOnlyTheAllowedRows()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() =>
            Div().W(Px(60)).LineClamp(2).Child("aaa bbb ccc ddd eee"))));
        MonochromeSprite[] sprites = window.Scene.MonochromeSprites.AsSpan().ToArray();
        Assert.Equal(15, sprites.Length);
        float[] rows = [.. sprites.Select(s => s.Bounds.Origin.Y.Value).Distinct()];
        Assert.Equal(2, rows.Length);
    }

    // cosmic-text (GPUI's Linux shaper) shapes a tab as a space and widens it to the next stop,
    // every 4 space advances.
    [Fact]
    public void TabsAdvanceToTheNextTabStop()
    {
        var cx = new TestAppContext(0);
        LineLayout layout = cx.Update(app =>
        {
            TextSystem system = app.TextSystem;
            return system.LayoutLine("a\tbb\tc", Px(10), [new FontRun(7, system.ResolveFont(TextStyle.Default.Font))]);
        });
        float[] xs = [.. layout.Runs.SelectMany(r => r.Glyphs).Select(g => MathF.Round(g.Position.X.Value, 2))];
        // 6 px per character: stops every 24 px.
        Assert.Equal([0f, 6f, 24f, 30f, 36f, 48f], xs);
    }

    // Rust's `paint_quad` keeps radii larger than half the quad (`snap_corner_radii`), which draws a
    // diamond or lens; radii that fit are clamped to the snapped size.
    [Fact]
    public void PaintQuadKeepsRadiiLargerThanHalfTheQuad()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FnView(() =>
            new Canvas((bounds, w, _) =>
            {
                w.PaintQuad(new PaintQuad(new Bounds<Pixels>(new Point<Pixels>(0, 0), new Size<Pixels>(Px(20), Px(10))), new Corners<Pixels>(Px(20), Px(5), Px(3), Px(0)), Marker, default, default, BorderStyle.Solid));
            }).SizeFull())));
        Assert.Equal(new Corners<ScaledPixels>(new(20), new(5), new(3), new(0)), MarkerQuad(window.Scene).CornerRadii);
    }
}
