namespace Gpui.Tests;

/// <summary>
/// <see cref="NativeView"/> on the test platform, which attaches native views like Rust's test window (port of the tests
/// in <c>window/native_view.rs</c>). The view's sidebar is 100px wide; the native view fills the rest, with an
/// occluding element over its top-left corner.
/// </summary>
public class NativeViewTests
{
    private sealed record Reserved : IAction;

    private sealed record Ordinary : IAction;

    private sealed class Host : IRender<Host>
    {
        public NativeView? NativeView;
        public readonly FocusHandle OtherFocus = new();
        public readonly List<string> Actions = [];
        public readonly List<string> Keys = [];
        public bool PaintTwice;

        public IIntoElement Render(Window window, Context<Host> cx) =>
            Div()
                .SizeFull()
                .Flex()
                .OnAction<Reserved>((_, _, _) => Actions.Add("reserved"))
                .OnAction<Ordinary>((_, _, _) => Actions.Add("ordinary"))
                .OnKeyDown((e, _, _) => Keys.Add(e.Keystroke.Key))
                .Child(Div().W(Px(100)).H(Px(300)).TrackFocus(OtherFocus))
                .Child(Div().Relative().FlexGrow().H(Px(300))
                    .Child(NativeView is null ? Div() : NativeView)
                    .Child(Div().Absolute().Top(Px(0)).Left(Px(0)).W(Px(50)).H(Px(50)).Occlude()))
                .When(PaintTwice, d => d.Child(Div().W(Px(40)).H(Px(40)).Child(NativeView!)));
    }

    private static (TestAppContext Cx, TestWindowHandle<Host> Window) Open(bool supported = true)
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((w, app) =>
        {
            ((TestWindow)w.PlatformWindow).SupportsNativeViews = supported;
            var host = new Host();
            Assert.Equal(supported, NativeView.TryCreate(0x1234, w, app, out host.NativeView));
            if (!supported)
            {
                // Rust's examples bail out here; keep the host renderable without the view.
                host.NativeView = null;
            }
            return app.New(() => host);
        }, new Size<Pixels>(400, 300));
        return (cx, window);
    }

    private static Host HostOf(TestAppContext cx, TestWindowHandle<Host> window) => cx.Update(app => window.RootView.Read(app));

    [Fact]
    public void CreatingFailsWhereNativeViewsAreNotComposited()
    {
        var cx = new TestAppContext(0);
        cx.OpenWindow((w, app) =>
        {
            ((TestWindow)w.PlatformWindow).SupportsNativeViews = false;
            Assert.False(NativeView.TryCreate(0x1234, w, app, out NativeView? view));
            Assert.Null(view);
            return app.New(() => new Host { NativeView = null });
        }, new Size<Pixels>(10, 10));
    }

    [Fact]
    public void FocusingANativeViewGivesItKeyboardInput()
    {
        (TestAppContext cx, var window) = Open();
        Host host = HostOf(cx, window);
        cx.Update(_ => window.Window.Focus(host.NativeView!.FocusHandle));
        Assert.Equal(host.NativeView!.Id, window.PlatformWindow.FocusedNativeView);
        cx.Update(_ => window.Window.Focus(host.OtherFocus));
        Assert.Null(window.PlatformWindow.FocusedNativeView);
        cx.Update(_ =>
        {
            window.Window.Focus(host.NativeView.FocusHandle);
            window.Window.Blur();
        });
        Assert.Null(window.PlatformWindow.FocusedNativeView);
    }

    [Fact]
    public void PlatformFocusOfANativeViewFocusesItsHandle()
    {
        (TestAppContext cx, var window) = Open();
        Host host = HostOf(cx, window);
        cx.Update(_ => window.Window.Focus(host.OtherFocus));
        window.PlatformWindow.SimulateNativeViewFocused(host.NativeView!.Id);
        Assert.True(cx.Update(_ => host.NativeView.FocusHandle.IsFocused(window.Window)));
        Assert.Equal(host.NativeView.Id, window.PlatformWindow.FocusedNativeView);
    }

    [Fact]
    public void OnlyReservedAndPendingBindingsApplyBeforeANativeView()
    {
        (TestAppContext cx, var window) = Open();
        cx.Update(app => app.BindKeys(
            KeyBinding.Create("cmd-r", new Reserved()),
            KeyBinding.Create("cmd-o", new Ordinary()),
            KeyBinding.Create("cmd-k o", new Ordinary()),
            KeyBinding.Create("cmd-j r", new Reserved())));
        Host host = HostOf(cx, window);
        host.NativeView!.ReserveAction<Reserved>();
        cx.Update(_ => window.Window.Focus(host.NativeView.FocusHandle));
        window.Refresh();
        static KeyDownEvent Press(string keystroke) => new(Keystroke.Parse(keystroke));
        string[] TakeActions()
        {
            string[] taken = [.. host.Actions];
            host.Actions.Clear();
            return taken;
        }

        Assert.True(window.PlatformWindow.SimulateKeyDownBeforeNativeView(Press("cmd-r")));
        Assert.Equal(["reserved"], TakeActions());
        // The view gets to see an ordinary binding's key first.
        Assert.False(window.PlatformWindow.SimulateKeyDownBeforeNativeView(Press("cmd-o")));
        Assert.Empty(TakeActions());

        // Once the view left the first key of a binding to GPUI, the rest of that binding's keys are GPUI's.
        Assert.False(window.PlatformWindow.SimulateKeyDownBeforeNativeView(Press("cmd-k")));
        window.SimulateKeystrokes("cmd-k");
        Assert.True(window.PlatformWindow.SimulateKeyDownBeforeNativeView(Press("o")));
        Assert.Equal(["ordinary"], TakeActions());
        // A key that doesn't continue a pending binding ends it, and is left to the view.
        window.SimulateKeystrokes("cmd-k");
        Assert.False(window.PlatformWindow.SimulateKeyDownBeforeNativeView(Press("x")));
        Assert.Empty(window.Window.PendingKeystrokes);

        // The view never sees the first key of a reserved binding.
        Assert.True(window.PlatformWindow.SimulateKeyDownBeforeNativeView(Press("cmd-j")));
        Assert.True(window.PlatformWindow.SimulateKeyDownBeforeNativeView(Press("r")));
        Assert.Equal(["reserved"], TakeActions());

        // Nothing applies ahead of the window's own content.
        cx.Update(_ => window.Window.Focus(host.OtherFocus));
        Assert.False(window.PlatformWindow.SimulateKeyDownBeforeNativeView(Press("cmd-r")));
    }

    [Fact]
    public void MouseReachesANativeViewOnlyWhereNothingBlocksIt()
    {
        (TestAppContext cx, var window) = Open();
        Host host = HostOf(cx, window);
        PaintNativeView painted = Assert.Single(window.Scene.NativeViews);
        Assert.Equal(host.NativeView!.Id, painted.Id);
        Assert.Equal(new Bounds<ScaledPixels>(new(new(100), new(0)), new(new(300), new(300))), painted.Bounds);
        Assert.Equal(host.NativeView.Id, window.PlatformWindow.HitTestNativeView(new Point<Pixels>(300, 200)));
        // The occluding element over its corner, and the sidebar, keep the mouse.
        Assert.Null(window.PlatformWindow.HitTestNativeView(new Point<Pixels>(120, 20)));
        Assert.Null(window.PlatformWindow.HitTestNativeView(new Point<Pixels>(50, 200)));
    }

    [Fact]
    public void AViewPaintedTwiceShowsWhereItWasPaintedFirstWithItsBackground()
    {
        (TestAppContext cx, var window) = Open();
        Host host = HostOf(cx, window);
        host.PaintTwice = true;
        cx.Update(app => host.NativeView!.SetBackground(Rgb(0x204060), app));
        cx.RunUntilParked();
        window.DrawIfDirty();
        PaintNativeView painted = Assert.Single(window.Scene.NativeViews);
        Assert.Equal(100, painted.Bounds.Origin.X.Value);
        Assert.Equal((Hsla)Rgb(0x204060), painted.Background);
    }

    [Fact]
    public void DetachingRemovesTheViewFromTheWindow()
    {
        (TestAppContext cx, var window) = Open();
        Assert.Equal(1, window.PlatformWindow.AttachedNativeViews);
        HostOf(cx, window).NativeView!.Detach();
        Assert.Equal(0, window.PlatformWindow.AttachedNativeViews);
    }

    private sealed class NativeLeaf : IRender<NativeLeaf>
    {
        public required NativeView View;
        public int Renders;

        public IIntoElement Render(Window window, Context<NativeLeaf> cx)
        {
            Renders++;
            return Div().Size(Px(100)).Child(View);
        }
    }

    private sealed class CachingHost : IRender<CachingHost>
    {
        public required Entity<NativeLeaf> Leaf;
        public bool Twice;

        public IIntoElement Render(Window window, Context<CachingHost> cx) =>
            Div().SizeFull().Flex()
                .When(Twice, d => d.Child(Div().Absolute().Left(Px(200)).Top(Px(0)).Size(Px(40)).Child(cx.App.Read(Leaf).View)))
                .Child(Leaf.Cached(new StyleRefinement().Size(Px(100))));
    }

    // A reused cached view replays its native view's paint record (Rust replays it with the scene's primitives); a
    // native view also painted elsewhere still shows only where it was painted first (`keep_first_painted_native_views`).
    [Fact]
    public void AReusedCachedViewKeepsItsNativeView()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((w, app) =>
        {
            Assert.True(NativeView.TryCreate(0x1234, w, app, out NativeView? view));
            return app.New(() => new CachingHost { Leaf = app.New(() => new NativeLeaf { View = view! }) });
        }, new Size<Pixels>(400, 300));
        Entity<NativeLeaf> leaf = cx.Update(app => window.RootView.Read(app).Leaf);
        PaintNativeView first = Assert.Single(window.Scene.NativeViews);

        cx.Update(app => window.RootView.Update(app, (_, rcx) => rcx.Notify()));
        window.DrawIfDirty();
        Assert.Equal(1, cx.Update(app => leaf.Read(app).Renders));
        Assert.Equal(first, Assert.Single(window.Scene.NativeViews));
        Assert.Equal(first.Id, window.Window.HitTestNativeView(new Point<Pixels>(50, 50)));

        // Painted before the reused view too: that first paint wins over the replayed one.
        cx.Update(app => window.RootView.Update(app, (root, rcx) =>
        {
            root.Twice = true;
            rcx.Notify();
        }));
        window.DrawIfDirty();
        Assert.Equal(1, cx.Update(app => leaf.Read(app).Renders));
        PaintNativeView painted = Assert.Single(window.Scene.NativeViews);
        Assert.Equal(200f * window.Window.ScaleFactor, painted.Bounds.Origin.X.Value);
        Assert.Equal(painted.Id, window.Window.HitTestNativeView(new Point<Pixels>(210, 10)));
    }

    private sealed class Mover : IRender<Mover>
    {
        public required NativeView View;
        public float Left;
        public bool Clip;

        public IIntoElement Render(Window window, Context<Mover> cx) =>
            Div().SizeFull()
                .Child(Div().Absolute().Left(Px(Left)).Top(Px(10)).W(Px(Clip ? 50 : 200)).H(Px(100)).OverflowHidden()
                    .Child(Div().W(Px(200)).H(Px(100)).Child(View)));
    }

    // What the platform gets each frame to position and clip the view (Rust's PaintNativeView: bounds and content mask,
    // which the macOS backend turns into the container's and the view's frames).
    [Fact]
    public void MovingAndClippingTheElementMovesAndClipsTheView()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((w, app) =>
        {
            Assert.True(NativeView.TryCreate(0x1234, w, app, out NativeView? view));
            return app.New(() => new Mover { View = view! });
        }, new Size<Pixels>(400, 300));
        float scale = window.Window.ScaleFactor;
        PaintNativeView first = Assert.Single(window.Scene.NativeViews);
        Assert.Equal(new Bounds<ScaledPixels>(new(new(0), new(10 * scale)), new(new(200 * scale), new(100 * scale))), first.Bounds);

        cx.Update(app => window.RootView.Update(app, (root, rcx) =>
        {
            root.Left = 30;
            root.Clip = true;
            rcx.Notify();
        }));
        window.DrawIfDirty();
        PaintNativeView moved = Assert.Single(window.Scene.NativeViews);
        Assert.Equal(first.Id, moved.Id);
        Assert.Equal(new Bounds<ScaledPixels>(new(new(30 * scale), new(10 * scale)), new(new(200 * scale), new(100 * scale))), moved.Bounds);
        // The overflow-hidden parent clips it to 50 px; the platform shows only that part.
        Assert.Equal(new Bounds<ScaledPixels>(new(new(30 * scale), new(10 * scale)), new(new(50 * scale), new(100 * scale))), moved.ContentMask.Bounds);
        Assert.Equal(first.Id, window.Window.HitTestNativeView(new Point<Pixels>(60, 50)));
        Assert.Null(window.Window.HitTestNativeView(new Point<Pixels>(120, 50)));
    }

    // The background is part of what the native view's element paints, so a cached view holding it can't replay a stale
    // record: setting it refreshes the window.
    [Fact]
    public void ANewBackgroundReachesTheNativeViewOfAReusedCachedView()
    {
        var cx = new TestAppContext(0);
        NativeView? created = null;
        var window = cx.OpenWindow((w, app) =>
        {
            Assert.True(NativeView.TryCreate(0x1234, w, app, out created));
            return app.New(() => new CachingHost { Leaf = app.New(() => new NativeLeaf { View = created! }) });
        }, new Size<Pixels>(400, 300));
        Assert.Equal(default, Assert.Single(window.Scene.NativeViews).Background);

        cx.Update(app => created!.SetBackground(Rgb(0x336699), app));
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal((Hsla)Rgb(0x336699), Assert.Single(window.Scene.NativeViews).Background);
    }

    [Fact]
    public void DetachingTwiceDetachesOnce()
    {
        (TestAppContext cx, var window) = Open();
        NativeView view = HostOf(cx, window).NativeView!;
        view.Detach();
        view.Detach();
        Assert.Equal(0, window.PlatformWindow.AttachedNativeViews);
    }

    private sealed class Composer : IRender<Composer>, IEntityInputHandler<Composer>
    {
        public required NativeView View;
        public readonly FocusHandle Focus = new();
        public int Unmarks;

        public IIntoElement Render(Window window, Context<Composer> cx) =>
            Div().SizeFull().Flex()
                .Child(Div().Size(Px(100)).TrackFocus(Focus)
                    .Child(new Canvas((bounds, w, app) => w.HandleInput(Focus, new ElementInputHandler<Composer>(cx.Entity, bounds))).Size(Px(10))))
                .Child(Div().Size(Px(100)).Child(View));

        public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<Composer> cx)
        {
            adjustedRange = null;
            return "";
        }

        public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<Composer> cx) => new(new Range(0, 0), false);
        public Range? MarkedTextRange(Window window, Context<Composer> cx) => new Range(0, 1);
        public void UnmarkText(Window window, Context<Composer> cx) => Unmarks++;
        public void ReplaceTextInRange(Range? range, string text, Window window, Context<Composer> cx) { }
        public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<Composer> cx) { }
        public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<Composer> cx) => elementBounds;
        public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<Composer> cx) => 0;
    }

    // Port of native_view.rs `focusing_a_native_view_ends_a_composition`: the view holding the composition moves
    // focus to a native view from inside its own update, so the composition ends once that update is over.
    [Fact]
    public void FocusingANativeViewEndsAComposition()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((w, app) =>
        {
            Assert.True(NativeView.TryCreate(0x1234, w, app, out NativeView? view));
            return app.New(() => new Composer { View = view! });
        }, new Size<Pixels>(400, 300));
        cx.Update(app => window.RootView.Update(app, (c, _) => window.Window.Focus(c.Focus)));
        window.DrawIfDirty();
        Assert.NotNull(window.PlatformWindow.InputHandler);

        cx.Update(app => window.RootView.Update(app, (c, _) => window.Window.Focus(c.View.FocusHandle)));
        cx.RunUntilParked();
        Assert.Equal(1, cx.Update(app => window.RootView.Read(app).Unmarks));

        // Focusing an ordinary handle ends nothing.
        cx.Update(app => window.RootView.Update(app, (c, _) => window.Window.Focus(c.Focus)));
        cx.RunUntilParked();
        Assert.Equal(1, cx.Update(app => window.RootView.Read(app).Unmarks));
    }
}
