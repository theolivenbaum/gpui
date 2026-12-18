namespace Gpui.Tests;

public class FocusTests
{
    private sealed class FocusView : IRender<FocusView>
    {
        public readonly FocusHandle Parent = new FocusHandle().WithTabStop(true);
        public readonly FocusHandle Child = new FocusHandle().WithTabStop(true);
        public readonly FocusHandle Other = new FocusHandle().WithTabStop(true);

        public IIntoElement Render(Window window, Context<FocusView> cx) =>
            Div().Size(Px(300)).Children(
                Div().WithId("parent").TrackFocus(Parent).Size(Px(100)).Bg(Rgb(0x000001))
                    .InFocus(s => s.Background = Rgb(0x0000ff))
                    .Child(Div().WithId("child").TrackFocus(Child).Size(Px(50)).Bg(Rgb(0x000002))
                        .FocusVisible(s => s.Background = Rgb(0x00ff00))),
                Div().WithId("other").TrackFocus(Other).Size(Px(50)));
    }

    [Fact]
    public void FocusListenersSeeFocusMovingInAndOut()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FocusView()));
        FocusView view = cx.Update(app => window.RootView.Read(app));
        var log = new List<string>();
        using Subscription a = window.Window.OnFocus(view.Child, (_, _) => log.Add("focus child"));
        using Subscription b = window.Window.OnFocusIn(view.Parent, (_, _) => log.Add("in parent"));
        using Subscription c = window.Window.OnBlur(view.Child, (_, _) => log.Add("blur child"));
        using Subscription d = window.Window.OnFocusOut(view.Parent, (e, _, _) => log.Add($"out parent {(e.Blurred == view.Child.Id ? "child" : "?")}"));
        using Subscription e = window.Window.OnFocusLost((_, _) => log.Add("lost"));

        window.Window.Focus(view.Child);
        window.DrawIfDirty();
        Assert.Equal(["focus child", "in parent"], log);

        log.Clear();
        window.Window.Focus(view.Parent);
        window.DrawIfDirty();
        Assert.Equal(["blur child"], log); // still within the parent

        log.Clear();
        window.Window.Focus(view.Other);
        window.DrawIfDirty();
        Assert.Equal(["out parent ?"], log); // the parent was focused last, not the child

        log.Clear();
        window.Window.Blur();
        window.DrawIfDirty();
        Assert.Equal(["lost"], log);
    }

    [Fact]
    public void DisposedFocusListenersAreNotCalled()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FocusView()));
        FocusView view = cx.Update(app => window.RootView.Read(app));
        int calls = 0;
        Subscription s = window.Window.OnFocus(view.Child, (_, _) => calls++);
        s.Dispose();
        window.Window.Focus(view.Child);
        window.DrawIfDirty();
        Assert.Equal(0, calls);
    }

    [Fact]
    public void InFocusAndFocusVisibleStyles()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new FocusView()));
        bool Has(uint rgb) => window.Scene.Quads.AsSpan().ToArray().Any(q => q.Background.SolidColor == (Hsla)Rgb(rgb));

        // A click focuses the child: the parent is "in focus", but focus isn't keyboard-visible.
        window.SimulateClick(new Point<Pixels>(10, 10));
        Assert.True(Has(0x0000ff));
        Assert.True(Has(0x000002));
        Assert.False(Has(0x00ff00));

        // Moving focus with the keyboard makes it visible.
        window.SimulateInput(new KeyDownEvent(Keystroke.Parse("tab")));
        window.Window.Focus(cx.Update(app => window.RootView.Read(app)).Parent);
        window.Window.Focus(cx.Update(app => window.RootView.Read(app)).Child);
        window.DrawIfDirty();
        Assert.True(Has(0x00ff00));
    }
}

public class DefaultColorsTests
{
    [Fact]
    public void PaletteFollowsAppearance()
    {
        Assert.Same(Colors.Dark, Colors.For(WindowAppearance.VibrantDark));
        Assert.Same(Colors.Light, Colors.For(WindowAppearance.Light));
        Assert.Equal(Rgba.FromRgb(0x2a63d9), Colors.Light.Selected);
        var cx = new TestAppContext(0);
        Assert.Same(Colors.Light, cx.Update(app => app.DefaultColors()));
    }
}
