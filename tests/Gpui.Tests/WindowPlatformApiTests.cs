using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>Window APIs from window.rs: visibility and display observers, platform window calls, pointer capture,
/// key bindings for actions, available actions, paint layers, pixel snapping, transactions and autoscroll.</summary>
public class WindowPlatformApiTests
{
    private sealed record Save : IAction;

    private sealed record Close : IAction;

    private sealed class View : IRender<View>
    {
        public readonly FocusHandle Outer = new();
        public readonly FocusHandle Inner = new();
        public Func<Window, IIntoElement>? Content;
        public int Saves;

        public IIntoElement Render(Window window, Context<View> cx) =>
            Content?.Invoke(window) ?? Div().WithId("outer").TrackFocus(Outer).KeyContext("Workspace").Size(Px(100))
                .OnAction<Save>((_, _, app) => cx.Entity.Update(app, (v, _) => v.Saves++))
                .Child(Div().WithId("inner").TrackFocus(Inner).KeyContext("Editor").Size(Px(50)));
    }

    private static TestWindowHandle<View> Open(TestAppContext cx, Func<Window, IIntoElement>? content = null) =>
        cx.OpenWindow((_, app) => app.New(() => new View { Content = content }));

    [Fact]
    public void VisibilityObserversRunWhenThePlatformReportsAChange()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        var seen = new List<WindowVisibility>();
        Subscription subscription = window.Window.ObserveWindowVisibility((v, _, _) => seen.Add(v));
        var viewSeen = new List<WindowVisibility>();
        cx.Update(app => window.RootView.Update(app, (_, ccx) => ccx.ObserveWindowVisibility(window.Window, (_, v, _, _) => viewSeen.Add(v)).Detach()));

        Assert.True(window.Window.IsVisible);
        window.PlatformWindow.SimulateVisibilityChange(WindowVisibility.Hidden);
        Assert.False(window.Window.IsVisible);
        Assert.Equal(WindowVisibility.Hidden, window.Window.Visibility);
        // Only changes are reported (Rust's refresh_visibility).
        window.PlatformWindow.SimulateVisibilityChange(WindowVisibility.Hidden);
        window.PlatformWindow.SimulateVisibilityChange(WindowVisibility.Visible);
        Assert.Equal([WindowVisibility.Hidden, WindowVisibility.Visible], seen);
        Assert.Equal([WindowVisibility.Hidden, WindowVisibility.Visible], viewSeen);

        subscription.Dispose();
        window.PlatformWindow.SimulateVisibilityChange(WindowVisibility.Hidden);
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void DisplayObserversRunWhenTheWindowChangesDisplay()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        int windowCalls = 0, viewCalls = 0;
        window.Window.ObserveWindowDisplay((_, _) => windowCalls++).Detach();
        cx.Update(app => window.RootView.Update(app, (_, ccx) => ccx.ObserveWindowDisplay(window.Window, (_, _, _) => viewCalls++).Detach()));
        window.PlatformWindow.SimulateDisplayChange();
        Assert.Equal((1, 1), (windowCalls, viewCalls));
    }

    [Fact]
    public void PlatformWindowCallsReachThePlatform()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        cx.Update(_ =>
        {
            window.Window.SetAppId("dev.gpui.example");
            window.Window.SetBackgroundAppearance(WindowBackgroundAppearance.Blurred);
            window.Window.SetWindowEdited(true);
            window.Window.ShowCharacterPalette();
        });
        Assert.Equal("dev.gpui.example", window.PlatformWindow.AppId);
        Assert.Equal(WindowBackgroundAppearance.Blurred, window.Window.BackgroundAppearance);
        Assert.True(window.PlatformWindow.Edited);
        Assert.Equal(1, window.PlatformWindow.CharacterPalettesShown);
        Assert.Equal(window.Window.WindowBounds, window.Window.InnerWindowBounds);
        Assert.Equal(default, window.Window.Insets);
        var insets = new WindowInsets(new Edges<Pixels>(10, 0, 4, 0), new Edges<Pixels>(0, 0, 30, 0), default);
        window.PlatformWindow.Insets = insets;
        Assert.Equal(new Edges<Pixels>(10, 0, 30, 0), window.Window.Insets.Effective);
    }

    [Fact]
    public void ACapturedHitboxStaysHoveredUntilMouseUp()
    {
        var cx = new TestAppContext(0);
        Hitbox? hitbox = null;
        var window = Open(cx, _ => Div().Size(Px(200)).Child(
            Canvas((bounds, w, _) => hitbox = w.InsertHitbox(bounds, HitboxBehavior.Normal), (_, _, _, _) => { }).Size(Px(50))));
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        Hitbox captured = hitbox!.Value;
        Assert.True(captured.IsHovered(window.Window));

        cx.Update(_ => window.Window.CapturePointer(captured.Id));
        Assert.Equal(captured.Id, window.Window.CapturedHitbox);
        window.SimulateMouseMove(new Point<Pixels>(150, 150));
        Assert.True(captured.IsHovered(window.Window));

        window.Visual.SimulateMouseUp(new Point<Pixels>(150, 150));
        Assert.Null(window.Window.CapturedHitbox);
        Assert.False(captured.IsHovered(window.Window));

        cx.Update(_ => window.Window.CapturePointer(captured.Id));
        cx.Update(_ => window.Window.ReleasePointer());
        Assert.False(captured.IsHovered(window.Window));
    }

    [Fact]
    public void BindingsForActionFollowTheFocusedContexts()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        KeyBinding workspace = KeyBinding.Create("ctrl-s", new Save(), "Workspace");
        KeyBinding editor = KeyBinding.Create("ctrl-shift-s", new Save(), "Editor");
        KeyBinding shadowed = KeyBinding.Create("ctrl-w", new Save(), "Workspace");
        KeyBinding shadowing = KeyBinding.Create("ctrl-w", new Close(), "Editor");
        cx.Update(app => app.BindKeys(workspace, editor, shadowed, shadowing));
        View view = cx.Update(app => window.RootView.Read(app));

        // Nothing focused: only the root's contexts.
        Assert.Empty(window.Window.BindingsForAction(new Save()));
        Assert.Equal([workspace, shadowed], window.Window.BindingsForActionIn(new Save(), view.Outer));
        // In the editor, ctrl-w closes instead: that binding doesn't dispatch Save there.
        Assert.Equal([workspace, editor], window.Window.BindingsForActionIn(new Save(), view.Inner));
        Assert.Same(editor, window.Window.HighestPrecedenceBindingForActionIn(new Save(), view.Inner));
        Assert.Equal([editor], window.Window.BindingsForActionInContext(new Save(), KeyContext.Parse("Editor")));
        Assert.Empty(window.Window.BindingsForActionIn(new Save(), new FocusHandle()));

        cx.Update(_ => window.Window.Focus(view.Inner));
        window.Visual.RunUntilParked();
        Assert.Equal([workspace, editor], window.Window.BindingsForAction(new Save()));
    }

    private sealed record Unregistered : IAction;

    [Fact]
    public void AvailableActionsAreTheRegisteredActionsWithHandlersOnTheFocusPath()
    {
        string prefix = "test_" + Guid.NewGuid().ToString("N");
        ActionRegistry.Register(new ActionRegistration(prefix + "::Save", typeof(Save), _ => new Save()));
        ActionRegistry.Register(new ActionRegistration(prefix + "::Close", typeof(Close), _ => new Close()));
        var cx = new TestAppContext(0);
        cx.App.OnAction<Close>((_, _) => { });
        cx.App.OnAction<Unregistered>((_, _) => { });
        var window = Open(cx);
        View view = cx.Update(app => window.RootView.Read(app));
        cx.Update(_ => window.Window.Focus(view.Inner));
        window.Visual.RunUntilParked();
        Assert.Equal([new Save(), new Close()], window.Window.AvailableActions());
    }

    [Fact]
    public void OnActionWhenRegistersOnlyWhenTheConditionHolds()
    {
        var cx = new TestAppContext(0);
        bool enabled = false;
        int handled = 0;
        var window = Open(cx, w => Div().Size(Px(10)).Child(new Canvas((_, pw, _) =>
            pw.OnActionWhen<Close>(enabled, (_, _, _) => handled++)).Size(Px(10))));
        Assert.False(window.Window.IsActionAvailable(new Close()));
        enabled = true;
        window.Refresh();
        Assert.True(window.Window.IsActionAvailable(new Close()));
        cx.Update(_ => window.Window.DispatchAction(new Close()));
        Assert.Equal(1, handled);
    }

    private static Bounds<Pixels> Square(float at) => new(new Point<Pixels>(at, at), new Size<Pixels>(10, 10));

    [Fact]
    public void PaintLayerDrawsItsContentAboveWhatIsPaintedAfterIt()
    {
        var cx = new TestAppContext(0);
        bool layered = true;
        var window = Open(cx, _ => new Canvas((_, w, _) => w.PaintLayer(() =>
        {
            // As in scene.rs: a layer nested in a layer goes above what its parent paints after it.
            w.PaintQuad(PaintQuad.Fill(Square(0), Hsla.Red));
            if (layered)
            {
                w.PaintLayer(() => w.PaintQuad(PaintQuad.Fill(Square(5), Hsla.Red)));
            }
            else
            {
                w.PaintQuad(PaintQuad.Fill(Square(5), Hsla.Red));
            }
            w.PaintQuad(PaintQuad.Fill(Square(8), Hsla.Red));
        })).Size(Px(50)));
        Assert.Equal([0f, 8f, 5f], window.Scene.Quads.AsSpan().ToArray().Select(q => q.Bounds.Origin.X.Value));
        layered = false;
        window.Refresh();
        Assert.Equal([0f, 5f, 8f], window.Scene.Quads.AsSpan().ToArray().Select(q => q.Bounds.Origin.X.Value));
    }

    [Fact]
    public void PixelSnappingRoundsHalfTowardZeroInDevicePixels()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx);
        window.PlatformWindow.ScaleFactor = 2;
        window.Refresh();
        Assert.Equal(1.0, window.Window.PixelSnap(1.25));
        Assert.Equal(1.5, window.Window.PixelSnap(1.26));
        Assert.Equal(-1.0, window.Window.PixelSnap(-1.25));
        Assert.Equal(
            new Bounds<Pixels>(new Point<Pixels>(1, 2), new Size<Pixels>(3.5f, 4)),
            window.Window.PixelSnapBounds(new Bounds<Pixels>(new Point<Pixels>(1.2f, 2.25f), new Size<Pixels>(3.3f, 4.1f))));
    }

    [Fact]
    public void RenderToImageUsesTheWindowsHeadlessRenderer()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx, _ => Div().Size(Px(20)).Bg(Rgb(0x0000FF)));
        Assert.Throws<NotSupportedException>(() => window.Window.RenderToImage());

        var renderer = new SoftwareRenderer();
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        window.PlatformWindow.HeadlessRenderer = renderer.RenderToImage;
        window.Refresh();
        BgraImage image = window.Window.RenderToImage();
        Assert.Equal(window.Window.ViewportSize.Width.Value, image.Size.Width.Value);
        Assert.Equal(((byte)255, (byte)0, (byte)0, (byte)255), image.Pixel(5, 5));
        Assert.Equal(((byte)255, (byte)255, (byte)255, (byte)255), image.Pixel(30, 30));
    }

    [Fact]
    public void ARolledBackTransactionLeavesNoHitboxesBehind()
    {
        var cx = new TestAppContext(0);
        bool commit = false;
        bool? result = null;
        var window = Open(cx, _ => Div().Size(Px(100)).Child(Canvas((bounds, w, _) =>
        {
            result = w.Transact(() =>
            {
                w.InsertHitbox(bounds, HitboxBehavior.Normal);
                w.InsertHitbox(bounds, HitboxBehavior.Normal);
                return commit;
            });
            return 0;
        }, (_, _, _, _) => { }).Size(Px(10))));
        Assert.False(result);
        Assert.Equal(0, window.Window.RenderedHitboxCount);
        commit = true;
        window.Refresh();
        Assert.True(result);
        Assert.Equal(2, window.Window.RenderedHitboxCount);
    }

    [Fact]
    public void ARolledBackTransactionRemovesItsAccessibilityNodes()
    {
        var cx = new TestAppContext(0);
        bool commit = false;
        var window = Open(cx, _ => Div().Size(Px(100)).Child(Canvas((bounds, w, app) =>
        {
            w.Transact(() =>
            {
                Element element = Div().WithId("rolled-back").Role(Role.Button).AriaLabel("Rolled back").Size(Px(10)).IntoElement();
                element.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.MinContent, AvailableSpace.MinContent), w, app);
                element.PrepaintAt(bounds.Origin, w, app);
                return commit;
            });
            return 0;
        }, (_, _, _, _) => { }).Size(Px(10))));
        window.PlatformWindow.SimulateA11yActivation();
        window.Refresh();
        window.Refresh();
        Assert.NotEmpty(window.PlatformWindow.A11yUpdates);
        Assert.DoesNotContain(window.PlatformWindow.A11yUpdates.SelectMany(u => u.Nodes), n => n.Label == "Rolled back");

        commit = true;
        window.Refresh();
        Assert.Contains(window.PlatformWindow.A11yUpdates[^1].Nodes, n => n.Label == "Rolled back");
    }

    private sealed class AutoscrollView(ListState state, Func<int> target) : IRender<AutoscrollView>
    {
        public IIntoElement Render(Window window, Context<AutoscrollView> cx) =>
            Div().Size(Px(200)).Child(List(state, (i, _, _) => Canvas((bounds, w, _) =>
            {
                if (i == target())
                {
                    w.RequestAutoscroll(bounds);
                }
                return w.InsertHitbox(bounds, HitboxBehavior.Normal);
            }, (_, _, _, _) => { }).H(Px(20)).WFull()).H(Px(90)).WFull());
    }

    [Fact]
    public void AListScrollsToRevealAnItemThatRequestsAutoscroll()
    {
        // list.rs: an item asking for autoscroll past the bottom ends up at the bottom, past the top at the top.
        var cx = new TestAppContext(0);
        var state = new ListState(100, overdraw: Pixels.Zero);
        int target = -1;
        var window = cx.OpenWindow((_, app) => app.New(() => new AutoscrollView(state, () => target)));
        Assert.Equal(new ListOffset(0, Pixels.Zero), state.LogicalScrollTop);

        // Item 4 spans 80..100 in a 90px list.
        target = 4;
        window.Refresh();
        Assert.Equal(new ListOffset(0, new Pixels(10)), state.LogicalScrollTop);
        // The rolled-back first attempt left no hitboxes: the list's own and the five visible items'.
        Assert.Equal(1 + 5, window.Window.RenderedHitboxCount);

        // A fully visible item's request changes nothing.
        target = 2;
        window.Refresh();
        Assert.Equal(new ListOffset(0, new Pixels(10)), state.LogicalScrollTop);

        state.ScrollTo(new ListOffset(3, new Pixels(10)));
        target = 3;
        window.Refresh();
        Assert.Equal(new ListOffset(3, Pixels.Zero), state.LogicalScrollTop);
    }
}
