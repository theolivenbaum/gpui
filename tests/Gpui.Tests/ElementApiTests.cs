namespace Gpui.Tests;

/// <summary>Element APIs from interactivity.rs and div.rs: the scroll handle, scroll anchors, keyboard activation, aux
/// clicks, drag moves, file drop exits, block_mouse_except_scroll, dynamic prepaint order, debug outlines and native drags.</summary>
public class ElementApiTests
{
    private sealed class Host(Func<Window, IIntoElement> render) : IRender<Host>
    {
        public IIntoElement Render(Window window, Context<Host> cx) => render(window);
    }

    private static TestWindowHandle<Host> Open(TestAppContext cx, Func<Window, IIntoElement> render) =>
        cx.OpenWindow((_, app) => app.New(() => new Host(render)));

    // interactivity.rs's ScrollColumn: rows of the given heights in a 100-wide column.
    private static Div Column(ScrollHandle handle, Pixels height, IReadOnlyList<float> rows) =>
        Div().Size(Px(400)).Child(Div().WithId("rows").W(Px(100)).H(height).Flex().FlexCol().OverflowYScroll().TrackScroll(handle)
            .Children([.. rows.Select(h => (IIntoElement)Div().FlexNone().H(Px(h)).WFull())]));

    [Fact]
    public void ScrollHandleRevealsOrAlignsAndClampsAfterRemoval()
    {
        // interactivity.rs: scroll_handle_reveals_or_aligns_and_clamps_after_removal.
        var cx = new TestAppContext(0);
        var handle = new ScrollHandle();
        float[] rows = [10, 30, 20, 45, 25];
        IReadOnlyList<float> current = rows;
        var window = Open(cx, _ => Column(handle, Px(40), current));
        void Draw(IReadOnlyList<float> next)
        {
            current = next;
            window.Refresh();
        }

        handle.ScrollToItem(2);
        Draw(rows);
        Assert.Equal(new Pixels(-20), handle.Offset.Y);
        handle.ScrollToItem(2);
        Draw(rows);
        Assert.Equal(new Pixels(-20), handle.Offset.Y);
        handle.ScrollToTopOfItem(2);
        Draw(rows);
        Assert.Equal(new Pixels(-40), handle.Offset.Y);
        handle.ScrollToItem(1);
        Draw(rows);
        Assert.Equal(new Pixels(-10), handle.Offset.Y);
        handle.ScrollToBottom();
        Draw(rows[..4]);
        Assert.Equal(new Pixels(-65), handle.Offset.Y);
        Draw(rows);
        Assert.Equal(new Pixels(-65), handle.Offset.Y);
        Draw(rows[..3]);
        Assert.Equal(new Pixels(-20), handle.Offset.Y);
    }

    [Fact]
    public void ScrollHandleReportsChildBoundsAndTheVisibleRows()
    {
        // interactivity.rs: scroll_handle_skips_rows_outside_the_viewport.
        var cx = new TestAppContext(0);
        var handle = new ScrollHandle();
        handle.SetOffset(new Point<Pixels>(0, -10));
        var window = Open(cx, _ => Column(handle, Px(20), [10, 0, 20, 0, 30]));
        Assert.Equal(5, handle.ChildrenCount);
        Assert.Null(handle.BoundsForItem(5));
        Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(0, 10), new Size<Pixels>(100, 20)), handle.BoundsForItem(2));
        Assert.Equal((2, Pixels.Zero), handle.LogicalScrollTop);
        Assert.Equal((2, Pixels.Zero), handle.LogicalScrollBottom);
        Assert.Equal(2, handle.TopItem);
        GC.KeepAlive(window);
    }

    [Fact]
    public void AScrollRequestedBeforeTheFirstFrameIsHonored()
    {
        // interactivity.rs: test_scrolls_to_an_item_requested_before_the_first_frame.
        var cx = new TestAppContext(0);
        var handle = new ScrollHandle();
        handle.ScrollToItem(4);
        Open(cx, _ => Div().WithId("strip").Flex().H(Px(20)).W(Px(100)).OverflowXScroll().TrackScroll(handle)
            .Children([.. Enumerable.Range(0, 5).Select(_ => (IIntoElement)Div().FlexNone().W(Px(40)).HFull())]));
        Assert.Equal(new Pixels(-100), handle.Offset.X);
    }

    [Fact]
    public void AScrollAnchorScrollsItsAncestorToANestedElement()
    {
        var cx = new TestAppContext(0);
        var handle = new ScrollHandle();
        var anchor = ScrollAnchor.ForHandle(handle);
        var window = Open(cx, _ => Div().WithId("outer").Size(Px(100)).OverflowYScroll().TrackScroll(handle)
            .Child(Div().H(Px(80)))
            .Child(Div().Pt(Px(15)).Child(Div().WithId("target").AnchorScroll(anchor).H(Px(10))))
            .Child(Div().H(Px(200))));
        cx.Update(app => anchor.ScrollTo(window.Window, app));
        window.Refresh();
        window.Refresh();
        Assert.Equal(new Pixels(-95), handle.Offset.Y);
    }

    private sealed class Button : IRender<Button>
    {
        public readonly FocusHandle Focus = new();
        public readonly List<ClickEvent> Clicks = [];
        public readonly List<ClickEvent> AuxClicks = [];

        public IIntoElement Render(Window window, Context<Button> cx) =>
            Div().WithId("button").TrackFocus(Focus).Size(Px(50))
                .OnClick((e, _, _) => Clicks.Add(e))
                .OnAuxClick((e, _, _) => AuxClicks.Add(e));
    }

    [Fact]
    public void EnterAndSpaceClickTheFocusedElement()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Button()));
        Button button = cx.Update(app => window.RootView.Read(app));
        // Not focused: nothing.
        window.SimulateKeystrokes("enter");
        Assert.Empty(button.Clicks);

        cx.Update(_ => window.Window.Focus(button.Focus));
        window.Visual.RunUntilParked();
        window.SimulateKeystrokes("enter space");
        Assert.Equal([KeyboardButton.Enter, KeyboardButton.Space], button.Clicks.Select(c => c.Keyboard!.Button));
        Assert.All(button.Clicks, c =>
        {
            Assert.True(c.IsKeyboard);
            Assert.Equal(1, c.ClickCount);
            Assert.Equal(new Point<Pixels>(0, 50), c.Position);
            Assert.Null(c.MousePosition);
        });

        // Modifiers, or another key released in between, aren't a clean activation.
        window.SimulateKeystrokes("shift-enter");
        window.Visual.SimulateEvent(new KeyDownEvent(Keystroke.Parse("enter")));
        window.Visual.SimulateEvent(new KeyUpEvent(Keystroke.Parse("a")));
        window.Visual.SimulateEvent(new KeyUpEvent(Keystroke.Parse("enter")));
        Assert.Equal(2, button.Clicks.Count);
    }

    [Fact]
    public void FocusMovingBetweenKeyDownAndUpCancelsTheKeyboardClick()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Button()));
        Button button = cx.Update(app => window.RootView.Read(app));
        cx.Update(_ => window.Window.Focus(button.Focus));
        window.Visual.RunUntilParked();
        window.Visual.SimulateEvent(new KeyDownEvent(Keystroke.Parse("enter")));
        cx.Update(_ =>
        {
            window.Window.Blur();
            window.Window.Focus(button.Focus);
        });
        window.Visual.RunUntilParked();
        window.Visual.SimulateEvent(new KeyUpEvent(Keystroke.Parse("enter")));
        Assert.Empty(button.Clicks);
    }

    private sealed class TwoButtons : IRender<TwoButtons>
    {
        public readonly FocusHandle A = new(), B = new();
        public readonly List<string> Clicks = [];

        public IIntoElement Render(Window window, Context<TwoButtons> cx) =>
            Div().Flex()
                .Child(Div().WithId("a").TrackFocus(A).Size(Px(50)).OnClick((_, _, _) => Clicks.Add("a")))
                .Child(Div().WithId("b").TrackFocus(B).Size(Px(50)).OnClick((_, _, _) => Clicks.Add("b")));
    }

    private static (TestAppContext Cx, TestWindowHandle<TwoButtons> Window, TwoButtons View) TwoButtonWindow()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TwoButtons()));
        return (cx, window, cx.Update(app => window.RootView.Read(app)));
    }

    private static void FocusAndDraw(TestAppContext cx, TestWindowHandle<TwoButtons> window, FocusHandle focus)
    {
        cx.Update(_ => window.Window.Focus(focus));
        window.Visual.RunUntilParked();
    }

    private static void Key(TestWindowHandle<TwoButtons> window, string key, bool down = true, bool held = false) =>
        window.Visual.SimulateEvent(down ? new KeyDownEvent(Keystroke.Parse(key), held) : new KeyUpEvent(Keystroke.Parse(key)));

    // Upstream 098bfb0 (#759): an auto-repeat of a key pressed on another element doesn't arm the newly focused one.
    [Fact]
    public void KeyboardActivationIgnoresRepeatsAfterFocusChange()
    {
        var (cx, window, view) = TwoButtonWindow();
        FocusAndDraw(cx, window, view.A);
        Key(window, "enter");
        FocusAndDraw(cx, window, view.B);
        Key(window, "enter", held: true);
        Key(window, "enter", down: false);
        Assert.Empty(view.Clicks);
    }

    [Fact]
    public void KeyboardActivationSurvivesItsOwnRepeats()
    {
        var (cx, window, view) = TwoButtonWindow();
        FocusAndDraw(cx, window, view.A);
        Key(window, "space");
        Key(window, "space", held: true);
        Key(window, "space", held: true);
        Key(window, "space", down: false);
        Assert.Equal(["a"], view.Clicks);
    }

    [Fact]
    public void KeyboardActivationClearedByRepeatsOfAnotherKey()
    {
        var (cx, window, view) = TwoButtonWindow();
        FocusAndDraw(cx, window, view.A);
        Key(window, "a");
        Key(window, "enter");
        Key(window, "a", held: true);
        Key(window, "enter", down: false);
        Assert.Empty(view.Clicks);
    }

    [Fact]
    public void NonPrimaryButtonsAuxClick()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Button()));
        Button button = cx.Update(app => window.RootView.Read(app));
        var at = new Point<Pixels>(10, 10);
        window.SimulateMouseMove(at);
        foreach (MouseButton pressed in (MouseButton[])[MouseButton.Right, MouseButton.Middle, MouseButton.Left])
        {
            window.Visual.SimulateMouseDown(at, pressed);
            window.Visual.SimulateMouseUp(at, pressed);
        }
        Assert.Single(button.Clicks);
        Assert.True(button.Clicks[0].StandardClick);
        Assert.Equal(2, button.AuxClicks.Count);
        Assert.True(button.AuxClicks[0].IsRightClick);
        Assert.True(button.AuxClicks[1].IsMiddleClick);
    }

    private sealed record Splitter(string Name);

    [Fact]
    public void DragMoveListenersSeeEveryMoveOfTheirDragType()
    {
        var cx = new TestAppContext(0);
        var moves = new List<(float X, Bounds<Pixels> Bounds, string Name)>();
        var window = Open(cx, _ => Div().Size(Px(300)).Flex()
            .Child(Div().WithId("handle").Size(Px(20)).OnDrag(new Splitter("split"), (_, _, _, _) => Div()))
            .Child(Div().Size(Px(50)).OnDragMove<Splitter>((e, _, _) => moves.Add((e.Event.Position.X.Value, e.Bounds, e.Drag.Name))))
            .Child(Div().Size(Px(50)).OnDragMove<string>((_, _, _) => throw new InvalidOperationException("wrong drag type"))));
        window.SimulateMouseMove(new Point<Pixels>(5, 5));
        window.Visual.SimulateMouseDown(new Point<Pixels>(5, 5));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(150, 5), MouseButton.Left, Modifiers.None));
        // The move that starts the drag comes after the capture phase listeners ran.
        Assert.Empty(moves);
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(250, 5), MouseButton.Left, Modifiers.None));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(60, 5), MouseButton.Left, Modifiers.None));
        // Moves outside the listening element count too.
        Assert.Equal([250f, 60f], moves.Select(m => m.X));
        Assert.All(moves, m => Assert.Equal(("split", 20f), (m.Name, m.Bounds.Origin.X.Value)));
    }

    [Fact]
    public void FileDropExitReachesTheHoveredElement()
    {
        var cx = new TestAppContext(0);
        int exits = 0;
        var window = Open(cx, _ => Div().Size(Px(300)).Child(Div().Size(Px(50)).OnFileDropExit((_, _, _) => exits++)));
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(10, 10), ["/tmp/a"], FileDropPhase.Entered));
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(10, 10), ["/tmp/a"], FileDropPhase.Exited));
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(200, 200), ["/tmp/a"], FileDropPhase.Exited));
        Assert.Equal(1, exits);
    }

    [Fact]
    public void FilesDroppedFromOutsideTheAppReachDropListenersAsExternalPaths()
    {
        // window.rs: FileDropEvent::Entered/Pending/Submit become a mouse move/up with an ExternalPaths drag.
        var cx = new TestAppContext(0);
        var dropped = new List<string>();
        var moves = new List<float>();
        int rawSubmits = 0;
        var window = Open(cx, _ => Div().Size(Px(300))
            .Child(Div().Size(Px(50)).OnDrop<ExternalPaths>((paths, _, _) => dropped.AddRange(paths.Paths))
                .OnDragMove<ExternalPaths>((e, _, _) => moves.Add(e.Event.Position.X.Value)))
            .Child(Div().Size(Px(50)).OnDrop<ExternalPaths>((_, _, _) => dropped.Add("wrong target")))
            .Child(Canvas((_, w, _) => w.OnMouseEvent<FileDropEvent>((e, phase, _, _) =>
                rawSubmits += phase == DispatchPhase.Bubble && e.Phase == FileDropPhase.Submit ? 1 : 0)).Size(Px(1))));

        window.SimulateInput(new FileDropEvent(new Point<Pixels>(200, 200), ["/tmp/clip.mp4", "/tmp/song.ogg"], FileDropPhase.Entered));
        Assert.Equal(["/tmp/clip.mp4", "/tmp/song.ogg"], cx.App.ActiveDragValue<ExternalPaths>()!.Paths);
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(20, 20), ["/tmp/clip.mp4", "/tmp/song.ogg"], FileDropPhase.Pending));
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(25, 20), ["/tmp/clip.mp4", "/tmp/song.ogg"], FileDropPhase.Submit));

        Assert.Equal(["/tmp/clip.mp4", "/tmp/song.ogg"], dropped);
        Assert.Contains(20f, moves);
        Assert.False(cx.App.HasActiveDrag);
        Assert.Equal(1, rawSubmits);
    }

    [Fact]
    public void AnExternalDragThatLeavesIsCancelled()
    {
        var cx = new TestAppContext(0);
        int drops = 0;
        var window = Open(cx, _ => Div().Size(Px(300)).Child(Div().Size(Px(50)).OnDrop<ExternalPaths>((_, _, _) => drops++)));
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(10, 10), ["/tmp/a"], FileDropPhase.Entered));
        Assert.True(cx.App.HasActiveDrag);
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(10, 10), ["/tmp/a"], FileDropPhase.Exited));
        Assert.False(cx.App.HasActiveDrag);
        // A plain click afterwards drops nothing.
        window.SimulateClick(new Point<Pixels>(10, 10));
        Assert.Equal(0, drops);
    }

    [Fact]
    public void BlockMouseExceptScrollLetsScrollingThrough()
    {
        var cx = new TestAppContext(0);
        int behindScrolls = 0, behindMoves = 0;
        var window = Open(cx, _ => Div().Size(Px(100))
            .Child(Div().Absolute().Size(Px(100)).OnScrollWheel((_, _, _) => behindScrolls++).OnMouseMove((_, _, _) => behindMoves++))
            .Child(Div().Absolute().Size(Px(100)).BlockMouseExceptScroll()));
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        window.Visual.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -10));
        Assert.Equal(1, behindScrolls);
        Assert.Equal(0, behindMoves);
    }

    [Fact]
    public void DynamicPrepaintOrderChoosesTheChildOrder()
    {
        var cx = new TestAppContext(0);
        var order = new List<int>();
        Canvas<int> Child(int index) => Canvas((_, _, _) =>
        {
            order.Add(index);
            return 0;
        }, (_, _, _, _) => { }).Size(Px(10));
        Open(cx, _ => Div().Size(Px(100)).WithDynamicPrepaintOrder((_, _) => [2, 0, 1]).Child(Child(0)).Child(Child(1)).Child(Child(2)));
        Assert.Equal([2, 0, 1], order);
    }

    [Fact]
    public void DebugBelowOutlinesEveryElementInside()
    {
        var cx = new TestAppContext(0);
        var window = Open(cx, _ => Div().Size(Px(100))
            .Child(Div().DebugBelow().Size(Px(50)).Child(Div().Size(Px(20))))
            .Child(Div().Size(Px(30))));
        // Red outlines: the debug_below div and its child, not the sibling painted after it.
        Quad[] outlines = [.. window.Scene.Quads.AsSpan().ToArray().Where(q => q.BorderColor == Hsla.Red)];
        Assert.Equal([50f, 20f], outlines.Select(q => q.Bounds.Size.Width.Value));
        Assert.False(cx.App.DebugBelow);
    }

    private sealed record File(string Path);

    private sealed class DragOut : IRender<DragOut>
    {
        public readonly List<string> Dropped = [];

        public IIntoElement Render(Window window, Context<DragOut> cx) =>
            Div().Size(Px(300)).Flex()
                .Child(Div().WithId("file").Size(Px(50)).CursorPointer()
                    .OnDrag(new File("/tmp/report.txt"), (_, _, _, _) => Div().Size(Px(10)))
                    .ExternalDragPayload<File>((f, _, _) => new ExternalDragPayload.Files(new FileDragPaths([(f.Path, false)]))))
                .Child(Div().WithId("target").Size(Px(100)).OnDrop<File>((f, _, _) => Dropped.Add(f.Path)));
    }

    [Fact]
    public void ADragLeavingTheWindowBecomesANativeDragAndComesBack()
    {
        // window.rs: promote_external_drag_to_platform; app/drag.rs: suspend, restore in the source window, end.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new DragOut()), new Size<Pixels>(300, 300));
        window.PlatformWindow.CanStartExternalDrag = true;
        window.SimulateMouseMove(new Point<Pixels>(5, 5));
        window.Visual.SimulateMouseDown(new Point<Pixels>(5, 5));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(100, 5), MouseButton.Left, Modifiers.None));
        Assert.True(cx.App.HasActiveDrag);
        cx.Update(app => app.SetActiveDragCursorStyle(CursorStyle.ClosedHand, window.Window));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(120, 5), MouseButton.Left, Modifiers.None));
        Assert.Equal(CursorStyle.ClosedHand, window.PlatformWindow.CursorStyle);

        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(350, 5), MouseButton.Left, Modifiers.None));
        var files = Assert.IsType<ExternalDragPayload.Files>(Assert.Single(window.PlatformWindow.ExternalDrags));
        // Made absolute: on Windows a rooted path without a drive gets the current one.
        Assert.Equal([(Path.GetFullPath("/tmp/report.txt"), false)], files.Paths.Paths);
        Assert.False(cx.App.HasActiveDrag);

        // Back over the window, the native drag is the app's drag again and drops on the target.
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(100, 20), ["/tmp/report.txt"], FileDropPhase.Entered));
        Assert.True(cx.App.HasActiveDrag);
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(120, 20), ["/tmp/report.txt"], FileDropPhase.Pending));
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(120, 20), ["/tmp/report.txt"], FileDropPhase.Submit));
        Assert.Equal(["/tmp/report.txt"], cx.Update(app => window.RootView.Read(app).Dropped));
        window.SimulateInput(new FileDropEvent(new Point<Pixels>(120, 20), [], FileDropPhase.Ended));
        Assert.False(cx.App.HasActiveDrag);
        // The payload is asked for once per drag.
        Assert.Single(window.PlatformWindow.ExternalDrags);
    }

    [Fact]
    public void WithoutPlatformSupportTheDragStaysInTheWindow()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new DragOut()), new Size<Pixels>(300, 300));
        window.SimulateMouseMove(new Point<Pixels>(5, 5));
        window.Visual.SimulateMouseDown(new Point<Pixels>(5, 5));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(100, 5), MouseButton.Left, Modifiers.None));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(350, 5), MouseButton.Left, Modifiers.None));
        Assert.Empty(window.PlatformWindow.ExternalDrags);
        Assert.True(cx.App.HasActiveDrag);
    }

    [Fact]
    public void FileDragPathsAreAbsoluteAndSkipEmptyOnes()
    {
        var paths = new FileDragPaths([("", false), ("relative.txt", false), ("/abs/dir", true)]);
        Assert.Equal([(Path.GetFullPath("relative.txt"), false), (Path.GetFullPath("/abs/dir"), true)], paths.Paths);
    }
}
