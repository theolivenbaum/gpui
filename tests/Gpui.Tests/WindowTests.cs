namespace Gpui.Tests;

public class WindowTests
{
    private sealed record Increment : IAction;

    private sealed class CounterView : IRender<CounterView>
    {
        public int Count;
        public int Renders;
        public readonly FocusHandle Focus = new();

        public IIntoElement Render(Window window, Context<CounterView> cx)
        {
            Renders++;
            return Div()
                .Size(Px(200))
                .Child(Div().WithId("button")
                    .W(Px(100)).H(Px(40))
                    .Bg(Rgb(0x0000ff))
                    .Hover(s => s.Background = Rgb(0xff0000))
                    .CursorPointer()
                    .OnClick(cx.Listener<ClickEvent>((view, _, _, vcx) =>
                    {
                        view.Count++;
                        vcx.Notify();
                    })))
                .Child(Div().WithId("focusable")
                    .TrackFocus(Focus)
                    .KeyContext("Counter")
                    .OnAction<Increment>((_, _, app) => cx.Entity.Update(app, (v, vcx) =>
                    {
                        v.Count += 10;
                        vcx.Notify();
                    }))
                    .Size(Px(50)));
        }
    }

    [Fact]
    public void ClickInvokesHandlerAndRedraws()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new CounterView()));
        int rendersBefore = cx.Update(app => window.RootView.Read(app).Renders);

        window.SimulateClick(new Point<Pixels>(10, 10));

        Assert.Equal(1, cx.Update(app => window.RootView.Read(app).Count));
        Assert.True(cx.Update(app => window.RootView.Read(app).Renders) > rendersBefore);
    }

    [Fact]
    public void ClickOutsideDoesNothing()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new CounterView()));
        window.SimulateClick(new Point<Pixels>(150, 10));
        Assert.Equal(0, cx.Update(app => window.RootView.Read(app).Count));
    }

    [Fact]
    public void HoverChangesBackgroundAndCursor()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new CounterView()));
        Hsla Button() => window.Scene.Quads.AsSpan().ToArray().Single(q => q.Bounds.Size.Width.Value == 100).Background.SolidColor;
        window.SimulateMouseMove(new Point<Pixels>(150, 150));

        Assert.Equal((Hsla)Rgb(0x0000ff), Button());
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        Assert.Equal((Hsla)Rgb(0xff0000), Button());
        Assert.Equal(CursorStyle.PointingHand, window.PlatformWindow.CursorStyle);
        window.SimulateMouseMove(new Point<Pixels>(150, 150));
        Assert.Equal((Hsla)Rgb(0x0000ff), Button());
    }

    [Fact]
    public void KeyBindingDispatchesActionToFocusedElement()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new CounterView()));
        cx.Update(app => app.BindKeys(KeyBinding.Create("ctrl-i", new Increment(), "Counter")));
        cx.RunFrame();

        // Not focused: the context doesn't match, nothing happens.
        window.SimulateKeystrokes("ctrl-i");
        Assert.Equal(0, cx.Update(app => window.RootView.Read(app).Count));

        // Clicking a focus-tracking element focuses it.
        window.SimulateClick(new Point<Pixels>(10, 60));
        window.SimulateKeystrokes("ctrl-i");
        Assert.Equal(10, cx.Update(app => window.RootView.Read(app).Count));
    }

    [Fact]
    public void LayoutPositionsFlexChildren()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FlexView()));
        Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
        Assert.Equal(3, quads.Length);
        // Row with gap 10px, centered vertically in a 100px tall container.
        Assert.Equal([0f, 30f, 60f], quads.Select(q => q.Bounds.Origin.X.Value));
        Assert.All(quads, q => Assert.Equal(40f, q.Bounds.Origin.Y.Value));
    }

    [Fact]
    public void LayoutPlacesGridChildren()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new GridView()));
        Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
        Assert.Equal(6, quads.Length);
        // Three 100px columns with 10px gaps; rows are 20px tall with 10px gaps.
        Assert.Equal(
            [(0f, 0f, 210f), (220f, 0f, 100f), (0f, 30f, 100f), (110f, 30f, 100f), (0f, 60f, 320f), (0f, 90f, 100f)],
            quads.Select(q => (q.Bounds.Origin.X.Value, q.Bounds.Origin.Y.Value, q.Bounds.Size.Width.Value)));
        Assert.All(quads, q => Assert.Equal(20f, q.Bounds.Size.Height.Value));
    }

    private sealed class GridView : IRender<GridView>
    {
        public IIntoElement Render(Window window, Context<GridView> cx) =>
            Div().Grid().GridCols(3).Gap(Px(10)).W(Px(320))
                .Children(
                    Div().H(Px(20)).ColSpan(2).Bg(Red()),
                    Div().H(Px(20)).Bg(Green()),
                    Div().H(Px(20)).Bg(Blue()),
                    Div().H(Px(20)).Bg(Red()),
                    // Spans the whole row, so it moves past the free cell left in the second row.
                    Div().H(Px(20)).ColSpanFull().Bg(Green()),
                    Div().H(Px(20)).Bg(Blue()));
    }

    private sealed class FlexView : IRender<FlexView>
    {
        public IIntoElement Render(Window window, Context<FlexView> cx) =>
            Div().Flex().FlexRow().ItemsCenter().Gap(Px(10)).W(Px(300)).H(Px(100))
                .Children(
                    Div().Size(Px(20)).Bg(Red()),
                    Div().Size(Px(20)).Bg(Green()),
                    Div().Size(Px(20)).Bg(Blue()));
    }

    private sealed class ScrollView : IRender<ScrollView>
    {
        public IIntoElement Render(Window window, Context<ScrollView> cx)
        {
            Div list = Div().WithId("list").Flex().FlexCol().H(Px(100)).W(Px(100)).OverflowYScroll();
            for (int i = 0; i < 10; i++)
            {
                list.Child(Div().H(Px(30)).FlexShrink0().Bg(Hsla(i / 10f, 1, 0.5f, 1)));
            }
            return list;
        }
    }

    [Fact]
    public void ScrollWheelScrollsOverflowContainerWithinBounds()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new ScrollView()));
        // Fully clipped children are culled, so identify the first visible child by its hue.
        (int Child, float Y) FirstVisible()
        {
            Quad q = window.Scene.Quads[0];
            return ((int)MathF.Round(q.Background.SolidColor.H * 10), q.Bounds.Origin.Y.Value);
        }
        Assert.Equal((0, 0f), FirstVisible());

        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -45));
        Assert.Equal((1, -15f), FirstVisible());

        // 10 × 30 = 300px of content in 100px: the offset clamps at -200.
        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -1000));
        Assert.Equal((6, -20f), FirstVisible());
        Assert.Equal(4, window.Scene.Quads.Count);
    }

    private sealed class TextView : IRender<TextView>
    {
        public IIntoElement Render(Window window, Context<TextView> cx) =>
            Div().W(Px(40)).TextSize(Px(10)).LineHeight(Px(12)).Child("aaaa bbbb cccc");
    }

    [Fact]
    public void TextWrapsAtWordBoundaries()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TextView()));
        // Test glyphs are 6px wide; two words (54px) don't fit in 40px, so each word gets a line.
        MonochromeSprite[] glyphs = window.Scene.MonochromeSprites.AsSpan().ToArray();
        Assert.Equal(12, glyphs.Length);
        float[] rows = [.. glyphs.Select(g => g.Bounds.Origin.Y.Value).Distinct().Order()];
        Assert.Equal(3, rows.Length);
        Assert.Equal(12f, rows[1] - rows[0]);
    }

    [Fact]
    public void NotifyOnlyRedrawsWindowsShowingTheEntity()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new CounterView()));
        Entity<CounterView> other = cx.New(() => new CounterView());
        cx.Update(app => other.Update(app, (_, ocx) => ocx.Notify()));
        cx.RunFrame();
        Assert.False(window.Window.IsDirty);
        int frames = window.Window.FrameCount;
        cx.Update(app => window.RootView.Update(app, (_, vcx) => vcx.Notify()));
        cx.RunFrame();
        Assert.True(window.Window.FrameCount > frames); // Test apps redraw synchronously.
    }
}

public class ClickAcrossFramesTests
{
    private sealed class ButtonView : IRender<ButtonView>
    {
        public int Clicks;

        public IIntoElement Render(Window window, Context<ButtonView> cx) =>
            Div().Size(Px(200)).Child(Div().WithId("button").Size(Px(50)).OnClick((_, _, _) => Clicks++));
    }

    [Fact]
    public void AClickSurvivesAFrameDrawnBetweenMouseDownAndUp()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new ButtonView()));
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(10, 10), Modifiers.None));
        window.Refresh(); // e.g. an animation frame or a notify between press and release
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(10, 10), Modifiers.None));
        Assert.Equal(1, cx.Update(app => window.RootView.Read(app).Clicks));
    }
}

public class FirstHoverTests
{
    private sealed class HoverView : IRender<HoverView>
    {
        public IIntoElement Render(Window window, Context<HoverView> cx) =>
            Div().Size(Px(300)).Child(Div().WithId("target").Size(Px(50)).Mt(Px(100)).Bg(Rgb(0x0000ff)).Hover(s => s.Background = Rgb(0xff0000)));
    }

    [Fact]
    public void TheFirstMouseMoveAppliesHoverStyles()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new HoverView()));
        window.SimulateMouseMove(new Point<Pixels>(10, 110));
        Assert.Contains(window.Scene.Quads.AsSpan().ToArray(), q => q.Background.SolidColor == (Hsla)Rgb(0xff0000));
    }
}
