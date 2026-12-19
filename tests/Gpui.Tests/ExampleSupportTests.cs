namespace Gpui.Tests;

/// <summary>Core APIs added while porting the examples (crates/gpui/examples).</summary>
public class ExampleSupportTests
{
    private sealed class FuncView(Func<Window, Context<FuncView>, IIntoElement> render) : IRender<FuncView>
    {
        public IIntoElement Render(Window window, Context<FuncView> cx) => render(window, cx);
    }

    private static TestWindowHandle<FuncView> Open(TestAppContext cx, Func<Window, Context<FuncView>, IIntoElement> render, float width = 200, float height = 200) =>
        cx.OpenWindow((_, app) => app.New(() => new FuncView(render)), new Size<Pixels>(width, height));

    // ---- Mouse events outside an element -------------------------------------------------------

    [Fact]
    public void MouseDownOutFiresOnlyOutsideTheElement()
    {
        var cx = new TestAppContext(0);
        int outside = 0;
        var window = Open(cx, (_, _) => Div().Size(Px(200)).Child(
            Div().Size(Px(50)).OnMouseDownOut((_, _, _) => outside++)));
        window.SimulateClick(new Point<Pixels>(10, 10));
        Assert.Equal(0, outside);
        window.SimulateClick(new Point<Pixels>(100, 100));
        Assert.Equal(1, outside);
    }

    [Fact]
    public void MouseUpOutFiresForItsButtonWhenNotHovered()
    {
        var cx = new TestAppContext(0);
        var ups = new List<MouseButton>();
        var window = Open(cx, (_, _) => Div().Size(Px(200)).Child(
            Div().Size(Px(50)).OnMouseUpOut(MouseButton.Left, (e, _, _) => ups.Add(e.Button))));
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(10, 10), Modifiers.None));
        Assert.Empty(ups);
        window.SimulateMouseMove(new Point<Pixels>(100, 100));
        window.SimulateInput(new MouseUpEvent(MouseButton.Right, new Point<Pixels>(100, 100), Modifiers.None));
        Assert.Empty(ups);
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(100, 100), Modifiers.None));
        Assert.Equal([MouseButton.Left], ups);
    }

    // ---- Keystroke observers and typing ---------------------------------------------------------

    private sealed record Ping : IAction;

    [Fact]
    public void KeystrokeObserversSeeEveryKeyDownAndItsAction()
    {
        var cx = new TestAppContext(0);
        var focus = new FocusHandle();
        int pings = 0;
        cx.Update(app => app.BindKeys(KeyBinding.Create("ctrl-p", new Ping())));
        var window = Open(cx, (_, _) => Div().Size(Px(100)).TrackFocus(focus).OnAction<Ping>((_, _, _) => pings++));
        window.Window.Focus(focus);
        window.DrawIfDirty();
        var seen = new List<KeystrokeEvent>();
        Subscription subscription = cx.Update(app => app.ObserveKeystrokes((e, _, _) => seen.Add(e)));

        window.SimulateKeystrokes("a ctrl-p");
        Assert.Equal(1, pings);
        Assert.Equal(2, seen.Count);
        Assert.Equal("a", seen[0].Keystroke.Key);
        Assert.Null(seen[0].Action);
        Assert.IsType<Ping>(seen[1].Action);

        subscription.Dispose();
        window.SimulateKeystrokes("b");
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void TestPlatformReportsTheExampleKeyboardLayout() =>
        Assert.Equal("gpui.keyboard.example", new TestAppContext(0).App.KeyboardLayout.Name);

    private sealed class Recorder : IEntityInputHandler<Recorder>, IRender<Recorder>
    {
        public FocusHandle Focus { get; } = new();
        public string Text = "";

        public IIntoElement Render(Window window, Context<Recorder> cx) =>
            Div().Size(Px(100)).TrackFocus(Focus).Child(Canvas((bounds, w, app) => w.HandleInput(Focus, new ElementInputHandler<Recorder>(cx.Entity, bounds))));

        public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<Recorder> cx)
        {
            adjustedRange = range;
            return Text[range];
        }

        public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<Recorder> cx) => new(new Range(Text.Length, Text.Length), false);
        public Range? MarkedTextRange(Window window, Context<Recorder> cx) => null;
        public void UnmarkText(Window window, Context<Recorder> cx) { }
        public void ReplaceTextInRange(Range? range, string text, Window window, Context<Recorder> cx) => Text += text;
        public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<Recorder> cx) => Text += newText;
        public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<Recorder> cx) => null;
        public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<Recorder> cx) => null;
    }

    [Fact]
    public void SimulateInputTypesCharactersIntoTheFocusedInput()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Recorder()));
        Recorder recorder = window.RootView.Read(cx.App);
        window.Window.Focus(recorder.Focus);
        window.Refresh();
        window.SimulateInput("Hi 🙂");
        Assert.Equal("Hi 🙂", recorder.Text);
    }

    [Fact]
    public void TypedTextIsReportedAsHandledToThePlatform()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Recorder()));
        Recorder recorder = window.RootView.Read(cx.App);
        window.Window.Focus(recorder.Focus);
        window.Refresh();
        DispatchEventResult result = window.PlatformWindow.SimulateInput(new KeyDownEvent(new Keystroke(Modifiers.None, "a", "a")));
        Assert.Equal("a", recorder.Text);
        // A backend that types unhandled keys itself must not insert the text again.
        Assert.False(result.Propagate);
    }

    // ---- Styles ---------------------------------------------------------------------------------

    private sealed class LineHeightProbe : Element
    {
        public Pixels? PrepaintFontSize;

        protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx) => window.RequestLayout(Style.Default, []);

        protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) =>
            PrepaintFontSize = window.TextStyle().FontSize.ToPixels(window.RemSize);

        protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
        {
        }
    }

    [Fact]
    public void ChildrenSeeTheDivTextStyleDuringPrepaint()
    {
        var cx = new TestAppContext(0);
        var probe = new LineHeightProbe();
        Open(cx, (_, _) => Div().TextSize(Px(24)).LineHeight(Px(30)).Child(probe));
        Assert.Equal(Px(24), probe.PrepaintFontSize);
    }

    [Fact]
    public void StyleRefinementsTakeTheFluentApi()
    {
        var refinement = new StyleRefinement();
        refinement.Bg(Rgb(0xff0000)).Border2().CursorPointer();
        Assert.Equal((Background)Rgb(0xff0000), refinement.Background);
        Assert.Equal(CursorStyle.PointingHand, refinement.MouseCursor);

        var cx = new TestAppContext(0);
        var window = Open(cx, (_, _) => Div().Size(Px(200)).Child(Div().WithId("hover").Size(Px(100)).Bg(Rgb(0x0000ff)).Hover(s => s.Bg(Rgb(0x00ff00)))));
        window.SimulateMouseMove(new Point<Pixels>(150, 150));
        window.SimulateMouseMove(new Point<Pixels>(50, 50));
        Assert.Contains(window.Scene.Quads.AsSpan().ToArray(), q => q.Background.SolidColor == (Hsla)Rgb(0x00ff00));
    }

    [Fact]
    public void TextDecorationHelpersBuildAWavyColoredUnderline()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx, (_, _) => Div().TextDecoration2().TextDecorationWavy().TextDecorationColor(Red()).Child("abc"));
        Underline underline = Assert.Single(window.Scene.Underlines.AsSpan().ToArray());
        Assert.True((bool)underline.Wavy);
        Assert.Equal(2f, underline.Thickness.Value);
        Assert.Equal(Hsla.Red, underline.Color);
    }

    [Fact]
    public void StyledTextHighlightsRanges()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx, (_, _) => Div().Child(StyledText("ABCD").WithHighlights(
        [
            (new Range(1, 3), new HighlightStyle(Underline: new UnderlineStyle(Px(1), Hsla.Blue, false))),
        ])));
        Underline underline = Assert.Single(window.Scene.Underlines.AsSpan().ToArray());
        // The test text system advances 0.6em = 9.6px per glyph at 16px: the highlight covers glyphs 1..3,
        // 9.6..28.8, its origin and width snapped to device pixels as in Rust.
        Assert.Equal(10f, underline.Bounds.Origin.X.Value);
        Assert.Equal(19f, underline.Bounds.Size.Width.Value);
        Assert.Equal(4, window.Scene.MonochromeSprites.Count);
    }

    // ---- Elements --------------------------------------------------------------------------------

    [Fact]
    public void ContainerQueryRendersForItsLaidOutSize()
    {
        var cx = new TestAppContext(0);
        var sizes = new List<Size<Pixels>>();
        var window = Open(cx, (_, _) => Div().Size(Px(120)).Child(ContainerQuery((size, _, _) =>
        {
            sizes.Add(size);
            return Div().SizeFull().Bg(size.Width < Px(400) ? Rgb(0xff0000) : Rgb(0x00ff00));
        })));
        Assert.Equal(new Size<Pixels>(120, 120), sizes[^1]);
        Quad quad = Assert.Single(window.Scene.Quads.AsSpan().ToArray());
        Assert.Equal((Hsla)Rgb(0xff0000), quad.Background.SolidColor);
        Assert.Equal(120f, quad.Bounds.Size.Width.Value);
    }

    [Fact]
    public void CanvasPassesItsPrepaintStateToPaint()
    {
        var cx = new TestAppContext(0);
        Hitbox? painted = null;
        Open(cx, (_, _) => Div().Size(Px(100)).Child(Canvas(
            (bounds, w, _) => w.InsertHitbox(bounds, HitboxBehavior.Normal),
            (_, hitbox, _, _) => painted = hitbox).SizeFull()));
        Assert.NotNull(painted);
        Assert.Equal(100f, painted!.Value.Bounds.Size.Width.Value);
    }

    [Fact]
    public void TabStopFalseKeepsATabIndexDivOutOfTheTabOrder()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx, (_, _) => Div().Size(Px(100))
            .Child(Div().WithId("a").TabIndex(1).TabStop(false).Size(Px(10)))
            .Child(Div().WithId("b").TabIndex(2).Size(Px(10))));
        window.Window.FocusNext();
        window.DrawIfDirty();
        FocusId? first = window.Window.FocusedId;
        Assert.NotNull(first);
        window.Window.FocusNext();
        // Only "b" is a tab stop, so focus stays on it.
        Assert.Equal(first, window.Window.FocusedId);
    }

    [Fact]
    public void ListStateMeasuresAllItemsForTheScrollbar()
    {
        var cx = new TestAppContext(0);
        ListState state = new ListState(10, ListAlignment.Top).MeasureAll();
        Open(cx, (_, _) => Div().Size(Px(100)).Child(List(state, (i, _, _) => Div().H(Px(i == 9 ? 50 : 20))).SizeFull()));
        // 9 × 20 + 50 = 230px of content in a 100px viewport: the last, unseen item is measured too.
        Assert.Equal(Px(130), state.MaxOffsetForScrollbar.Y);
        Assert.Equal(Px(0), state.ScrollPxOffsetForScrollbar.Y);
        Assert.Equal(new Size<Pixels>(100, 100), state.ViewportBounds.Size);
    }

    [Fact]
    public void UniformListScrollHandleExposesBoundsAndOffset()
    {
        var cx = new TestAppContext(0);
        var handle = new UniformListScrollHandle();
        var window = Open(cx, (_, _) => Div().Size(Px(100)).Child(
            UniformList("list", 100, (range, _, _) => Enumerable.Range(range.Start.Value, range.End.Value - range.Start.Value)
                .Select(i => (IIntoElement)Div().H(Px(10)))).SizeFull().TrackScroll(handle)));
        Assert.Equal(new Size<Pixels>(100, 100), handle.Bounds.Size);
        Assert.Equal(Px(1000), handle.ContentHeight);
        handle.SetOffset(new Point<Pixels>(Px(0), Px(-200)));
        window.Refresh();
        Assert.Equal(Px(-200), handle.Offset.Y);
        Assert.Equal(20, handle.LogicalScrollTopIndex);
    }

    // ---- Paths -----------------------------------------------------------------------------------

    [Fact]
    public void FillPathsCloseTheirLastContour()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx, (_, _) => Canvas((_, w, _) =>
        {
            using var builder = new PathBuilder();
            builder.MoveTo(new Point<Pixels>(0, 0));
            builder.LineTo(new Point<Pixels>(50, 0));
            builder.LineTo(new Point<Pixels>(50, 50));
            w.PaintPath(builder, Hsla.Red);
        }).SizeFull());
        Assert.Equal(1, window.Scene.Paths.Count);
    }

    [Fact]
    public void StrokedPathsPaintTheirOutline()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx, (_, _) => Canvas((_, w, _) =>
        {
            using PathBuilder builder = PathBuilder.Stroke(Px(4));
            builder.MoveTo(new Point<Pixels>(10, 10));
            builder.LineTo(new Point<Pixels>(110, 10));
            w.PaintPath(builder, Hsla.Black);
        }).SizeFull());
        PaintedPath path = Assert.Single(window.Scene.Paths.AsSpan().ToArray());
        // A 100px horizontal segment stroked 4px wide: from y 8 to 12.
        Assert.Equal(new Bounds<ScaledPixels>(new Point<ScaledPixels>(new(10), new(8)), new Size<ScaledPixels>(new(100), new(4))), path.Bounds);
    }

    [Fact]
    public void ArcToTracesAHalfCircle()
    {
        using var builder = new PathBuilder();
        builder.MoveTo(new Point<Pixels>(130, 85));
        builder.ArcTo(new Point<Pixels>(30, 30), Px(0), false, false, new Point<Pixels>(70, 85));
        System.Numerics.Vector2[] points = builder.Vertices.AsSpan().ToArray();
        Assert.Equal(new System.Numerics.Vector2(70, 85), points[^1]);
        // Counter-clockwise (sweep false) in y-down coordinates goes through the top of the circle.
        // Flattened within a quarter pixel, so the extreme vertex is within that of the circle's top.
        Assert.InRange(points.Min(p => p.Y), 55f, 55.3f);
        Assert.All(points, p => Assert.InRange(System.Numerics.Vector2.Distance(p, new System.Numerics.Vector2(100, 85)), 29.99f, 30.01f));
    }
}
