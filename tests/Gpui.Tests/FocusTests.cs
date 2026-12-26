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

/// <summary>
/// Focus handles are released like entities (GC-assisted): a window whose focused handle is no
/// longer reachable is blurred at the next effect flush (GPUI's <c>release_dropped_focus_handles</c>).
/// Port of window.rs <c>test_dropped_focus_handle_blurs_only_its_windows</c>.
/// </summary>
public class FocusReleaseTests
{
    private sealed class EmptyView : IRender<EmptyView>
    {
        public IIntoElement Render(Window window, Context<EmptyView> cx) => Div();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void FocusFreshHandles(Window[] windows) =>
        // The handles are only referenced by this method's frame, so they're unreachable once it returns.
        FocusShared(windows[0], windows[1], new FocusHandle(), windows[2], new FocusHandle());

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void FocusShared(Window a, Window b, FocusHandle shared, Window c, FocusHandle other)
    {
        a.Focus(shared);
        b.Focus(shared);
        c.Focus(other);
    }

    [Fact]
    public void DroppedFocusHandleBlursOnlyItsWindows()
    {
        var cx = new TestAppContext(0);
        Window[] windows = [.. Enumerable.Range(0, 5).Select(_ => cx.OpenWindow((_, app) => app.New(() => new EmptyView())).Window)];
        var survivor = new FocusHandle();
        cx.Update(_ => FocusFreshHandles(windows));
        cx.Update(_ => windows[3].Focus(survivor));
        foreach (Window window in windows)
        {
            window.Draw();
        }
        Assert.NotNull(windows[0].FocusedId);

        cx.App.CollectReleasedEntities();

        Assert.Null(windows[0].FocusedId);
        Assert.Null(windows[1].FocusedId);
        Assert.Null(windows[2].FocusedId);
        Assert.Equal(survivor.Id, windows[3].FocusedId);
        Assert.Same(survivor, windows[3].FocusedHandle);
        Assert.Null(windows[4].FocusedId);
        GC.KeepAlive(survivor);
    }
}
