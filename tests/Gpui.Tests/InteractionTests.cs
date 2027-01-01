namespace Gpui.Tests;

public class InteractionTests
{
    private static Quad[] Quads<T>(TestWindowHandle<T> window) where T : class => window.Scene.Quads.AsSpan().ToArray();

    private static Quad[] QuadsWithColor<T>(TestWindowHandle<T> window, uint rgb) where T : class =>
        [.. Quads(window).Where(q => q.Background.SolidColor == (Hsla)Rgb(rgb))];

    // ---- Group hover ---------------------------------------------------------------------------

    private sealed class GroupView : IRender<GroupView>
    {
        public IIntoElement Render(Window window, Context<GroupView> cx) =>
            Div().FlexCol().Size(Px(200)).Children(
                Row(), Row());

        private static Div Row() =>
            Div().Group("row").H(Px(50)).WFull()
                .Child(Div().Size(Px(10)).Bg(Rgb(0x0000ff)).GroupHover("row", s => s.Background = Rgb(0xff0000)));
    }

    [Fact]
    public void GroupHoverAppliesOnlyWithinTheHoveredGroup()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new GroupView()));
        window.SimulateMouseMove(new Point<Pixels>(100, 150));
        Assert.Equal(2, QuadsWithColor(window, 0x0000ff).Length);

        // Hover the second row away from its child: only the second row's child turns red.
        window.SimulateMouseMove(new Point<Pixels>(100, 75));
        Quad red = Assert.Single(QuadsWithColor(window, 0xff0000));
        Assert.Equal(50f, red.Bounds.Origin.Y.Value);

        window.SimulateMouseMove(new Point<Pixels>(100, 150));
        Assert.Empty(QuadsWithColor(window, 0xff0000));
    }

    private sealed class NestedGroupView : IRender<NestedGroupView>
    {
        public IIntoElement Render(Window window, Context<NestedGroupView> cx) =>
            Div().Group("g").Size(Px(200)).Child(
                Div().Group("g").Size(Px(50)).Child(
                    Div().Size(Px(10)).Bg(Rgb(0x0000ff)).GroupHover("g", s => s.Background = Rgb(0xff0000))));
    }

    [Fact]
    public void GroupHoverUsesTheInnermostGroupWithThatName()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new NestedGroupView()));
        window.SimulateMouseMove(new Point<Pixels>(150, 150)); // in the outer group only
        Assert.Empty(QuadsWithColor(window, 0xff0000));
        window.SimulateMouseMove(new Point<Pixels>(40, 40)); // in the inner group
        Assert.Single(QuadsWithColor(window, 0xff0000));
    }

    private sealed class SelfGroupView : IRender<SelfGroupView>
    {
        public IIntoElement Render(Window window, Context<SelfGroupView> cx) =>
            Div().Size(Px(200)).Child(
                Div().WithId("card").Group("card").Size(Px(100)).Bg(Rgb(0x0000ff)).GroupHover("card", s => s.Background = Rgb(0xff0000))
                    .Child(Div().WithId("button").Size(Px(40)).Hover(s => s.Background = Rgb(0x00ff00)))
                    .Child(Div().Size(Px(10)).Bg(Rgb(0xffff00)).Invisible().GroupHover("card", s => s.Visible())));
    }

    [Fact]
    public void AnIdentifiedGroupStylesItselfFromItsOwnHover()
    {
        // GPUI's compute_style_internal: an element's own group isn't pushed yet when it computes its
        // style, so it falls back to the group hover its mouse listener recorded in its element state.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new SelfGroupView()));
        window.SimulateMouseMove(new Point<Pixels>(150, 150));
        Assert.Single(QuadsWithColor(window, 0x0000ff));
        window.SimulateMouseMove(new Point<Pixels>(20, 20)); // over the button inside the card
        Assert.Single(QuadsWithColor(window, 0xff0000));
        window.SimulateMouseMove(new Point<Pixels>(150, 150));
        Assert.Single(QuadsWithColor(window, 0x0000ff));
    }

    [Fact]
    public void GroupHoverCanMakeAnInvisibleChildVisible()
    {
        // GPUI's paint computes the style (group hover included) before it skips a hidden element.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new SelfGroupView()));
        window.SimulateMouseMove(new Point<Pixels>(150, 150));
        Assert.Empty(QuadsWithColor(window, 0xffff00));
        window.SimulateMouseMove(new Point<Pixels>(60, 60));
        Assert.Single(QuadsWithColor(window, 0xffff00));
    }

    // ---- Tooltips ------------------------------------------------------------------------------

    private sealed class TooltipView : IRender<TooltipView>
    {
        public TimeSpan? Delay;

        public IIntoElement Render(Window window, Context<TooltipView> cx)
        {
            Div button = Div().WithId("button").Size(Px(50)).Bg(Rgb(0x0000ff))
                .Tooltip((_, _) => Div().W(Px(80)).H(Px(20)).Bg(Rgb(0x00ff00)));
            return Div().Size(Px(400)).Child(Delay is { } delay ? button.TooltipDelay(delay) : button);
        }
    }

    [Fact]
    public void TooltipShowsAfterDelayNextToTheMouseAndHidesOnLeave()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TooltipView()));

        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        cx.AdvanceClock(Div.TooltipShowDelay - TimeSpan.FromMilliseconds(1));
        window.DrawIfDirty();
        Assert.Empty(QuadsWithColor(window, 0x00ff00));

        cx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        window.DrawIfDirty();
        Quad tip = Assert.Single(QuadsWithColor(window, 0x00ff00));
        Assert.Equal((11f, 11f), (tip.Bounds.Origin.X.Value, tip.Bounds.Origin.Y.Value));
        Quad button = Assert.Single(QuadsWithColor(window, 0x0000ff));
        // Quads are drawn in list order (sorted by draw order); overlapping quads may share an order.
        Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
        Assert.True(Array.IndexOf(quads, tip) > Array.IndexOf(quads, button));

        window.SimulateMouseMove(new Point<Pixels>(200, 200));
        Assert.Empty(QuadsWithColor(window, 0x00ff00));
    }

    [Fact]
    public void TooltipDelayOverridesTheDefaultShowDelay()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TooltipView { Delay = TimeSpan.FromSeconds(2) }));
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        cx.AdvanceClock(TimeSpan.FromSeconds(2) - TimeSpan.FromMilliseconds(1));
        window.DrawIfDirty();
        Assert.Empty(QuadsWithColor(window, 0x00ff00));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        window.DrawIfDirty();
        Assert.Single(QuadsWithColor(window, 0x00ff00));
    }

    [Fact]
    public void LongPressShowsTheTooltipUntilTheTouchEnds()
    {
        // Rust's long_press_shows_tooltip_until_touch_ends.
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TooltipView()));
        window.SimulateInput(new TouchEvent(new TouchId(1), TouchPhase.Started, new Point<Pixels>(49, 10)));
        cx.AdvanceClock(GestureTuning.Default.LongPressDuration - TimeSpan.FromMilliseconds(1));
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Empty(QuadsWithColor(window, 0x00ff00));
        // Shown at once when the long press is recognized, without the hover delay, where the finger is.
        cx.AdvanceClock(TimeSpan.FromMilliseconds(2));
        cx.RunUntilParked();
        window.DrawIfDirty();
        Quad tip = Assert.Single(QuadsWithColor(window, 0x00ff00));
        Assert.Equal((50f, 11f), (tip.Bounds.Origin.X.Value, tip.Bounds.Origin.Y.Value));
        // It stays while the finger moves off the element: the tooltip claimed the press.
        window.SimulateInput(new TouchEvent(new TouchId(1), TouchPhase.Moved, new Point<Pixels>(120, 10)));
        window.DrawIfDirty();
        Assert.Single(QuadsWithColor(window, 0x00ff00));
        window.SimulateInput(new TouchEvent(new TouchId(1), TouchPhase.Ended, new Point<Pixels>(120, 10)));
        window.DrawIfDirty();
        Assert.Empty(QuadsWithColor(window, 0x00ff00));
    }

    [Fact]
    public void ALongPressClaimedByAnotherListenerShowsNoTooltip()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new ClaimingTooltipView()));
        window.SimulateInput(new TouchEvent(new TouchId(1), TouchPhase.Started, new Point<Pixels>(10, 10)));
        cx.AdvanceClock(GestureTuning.Default.LongPressDuration);
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Empty(QuadsWithColor(window, 0x00ff00));
    }

    private sealed class ClaimingTooltipView : IRender<ClaimingTooltipView>
    {
        public IIntoElement Render(Window window, Context<ClaimingTooltipView> cx) =>
            Div().Size(Px(400))
                .Child(Div().WithId("button").Size(Px(50)).Bg(Rgb(0x0000ff)).Tooltip((_, _) => Div().W(Px(80)).H(Px(20)).Bg(Rgb(0x00ff00))))
                // Capture runs before the tooltip's bubble listener: a claim there wins, as in Rust.
                .Child(new Canvas((_, w, _) => w.OnMouseEvent<LongPressEvent>((_, phase, w2, _) =>
                {
                    if (phase == DispatchPhase.Capture)
                    {
                        w2.PreventDefault();
                    }
                })).Size(Px(1)));
    }

    [Fact]
    public void LeavingBeforeTheDelayCancelsTheTooltip()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TooltipView()));

        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(200));
        window.SimulateMouseMove(new Point<Pixels>(200, 200));
        cx.AdvanceClock(TimeSpan.FromSeconds(2));
        window.DrawIfDirty();
        Assert.Empty(QuadsWithColor(window, 0x00ff00));
    }

    private sealed class HoverableTooltipView : IRender<HoverableTooltipView>
    {
        public bool Hoverable = true;

        public IIntoElement Render(Window window, Context<HoverableTooltipView> cx)
        {
            Div button = Div().WithId("button").Size(Px(50)).Bg(Rgb(0x0000ff));
            Func<Window, App, IIntoElement> tip = (_, _) => Div().W(Px(80)).H(Px(20)).Bg(Rgb(0x00ff00));
            return Div().Size(Px(400)).Child(Hoverable ? button.HoverableTooltip(tip) : button.Tooltip(tip));
        }
    }

    private static TestWindowHandle<HoverableTooltipView> ShowHoverableTooltip(TestAppContext cx, bool hoverable = true)
    {
        var window = cx.OpenWindow((_, app) => app.New(() => new HoverableTooltipView { Hoverable = hoverable }));
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        cx.AdvanceClock(Div.TooltipShowDelay);
        window.DrawIfDirty();
        Assert.Single(QuadsWithColor(window, 0x00ff00)); // at (11, 11), 80×20
        return window;
    }

    [Fact]
    public void HoverableTooltipStaysWhileTheMouseIsOverIt()
    {
        var cx = new TestAppContext(0);
        var window = ShowHoverableTooltip(cx);

        window.SimulateMouseMove(new Point<Pixels>(70, 20)); // off the button, on the tooltip
        cx.AdvanceClock(TimeSpan.FromSeconds(2));
        window.DrawIfDirty();
        Assert.Single(QuadsWithColor(window, 0x00ff00));
        window.SimulateClick(new Point<Pixels>(70, 20));
        Assert.Single(QuadsWithColor(window, 0x00ff00));
    }

    [Fact]
    public void HoverableTooltipHidesAfterADelayOnceTheMouseLeavesBoth()
    {
        var cx = new TestAppContext(0);
        var window = ShowHoverableTooltip(cx);

        window.SimulateMouseMove(new Point<Pixels>(200, 200));
        cx.AdvanceClock(Div.HoverableTooltipHideDelay - TimeSpan.FromMilliseconds(1));
        window.DrawIfDirty();
        Assert.Single(QuadsWithColor(window, 0x00ff00));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        window.DrawIfDirty();
        Assert.Empty(QuadsWithColor(window, 0x00ff00));
    }

    [Fact]
    public void ReturningToAHoverableTooltipCancelsItsHide()
    {
        var cx = new TestAppContext(0);
        var window = ShowHoverableTooltip(cx);

        window.SimulateMouseMove(new Point<Pixels>(200, 200));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(300));
        window.SimulateMouseMove(new Point<Pixels>(70, 20));
        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        window.DrawIfDirty();
        Assert.Single(QuadsWithColor(window, 0x00ff00));

        window.SimulateMouseMove(new Point<Pixels>(10, 10)); // back on the button
        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        window.DrawIfDirty();
        Assert.Single(QuadsWithColor(window, 0x00ff00));
    }

    [Fact]
    public void PlainTooltipHidesAsSoonAsTheMouseLeavesTheElement()
    {
        var cx = new TestAppContext(0);
        var window = ShowHoverableTooltip(cx, hoverable: false);

        window.SimulateMouseMove(new Point<Pixels>(70, 20));
        Assert.Empty(QuadsWithColor(window, 0x00ff00));
    }

    // ---- Drag and drop -------------------------------------------------------------------------

    private sealed record Payload(string Name);

    private sealed class DragView : IRender<DragView>
    {
        public readonly List<string> Dropped = [];
        public int SourceClicks;
        public bool SourceAcceptsDrops;

        public IIntoElement Render(Window window, Context<DragView> cx) =>
            Div().Size(Px(400)).Flex()
                .Child(Div().WithId("source").Size(Px(50)).Bg(Rgb(0x0000ff))
                    .OnClick((_, _, _) => SourceClicks++)
                    .When(SourceAcceptsDrops, d => d.OnDrop<Payload>((p, _, _) => Dropped.Add("source:" + p.Name)))
                    .OnDrag(new Payload("card"), (_, _, _, _) => Div().Size(Px(30)).Bg(Rgb(0x00ff00))))
                .Child(Div().WithId("target").Size(Px(100)).Bg(Rgb(0x000080))
                    .DragOver<Payload>(s => s.Background = Rgb(0xff0000))
                    .OnDrop<Payload>((p, _, _) => Dropped.Add(p.Name)));
    }

    [Fact]
    public void DraggingShowsAPreviewHighlightsTheTargetAndDrops()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new DragView()));

        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(10, 10), Modifiers.None));
        // Within the threshold: no drag yet.
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(11, 11), MouseButton.Left, Modifiers.None));
        Assert.False(cx.App.HasActiveDrag);

        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(100, 20), MouseButton.Left, Modifiers.None));
        Assert.True(cx.App.HasActiveDrag);
        Assert.Equal(new Payload("card"), cx.App.ActiveDragValue<Payload>());
        // The preview starts where the source is and then follows the mouse, keeping the grab offset (100, 20).
        Quad preview = Assert.Single(QuadsWithColor(window, 0x00ff00));
        Assert.Equal((0f, 0f), (preview.Bounds.Origin.X.Value, preview.Bounds.Origin.Y.Value));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(120, 30), MouseButton.Left, Modifiers.None));
        preview = Assert.Single(QuadsWithColor(window, 0x00ff00));
        Assert.Equal((20f, 10f), (preview.Bounds.Origin.X.Value, preview.Bounds.Origin.Y.Value));
        Assert.Single(QuadsWithColor(window, 0xff0000));

        window.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(120, 30), Modifiers.None));
        Assert.False(cx.App.HasActiveDrag);
        Assert.Equal(["card"], cx.Update(app => window.RootView.Read(app).Dropped));
        Assert.Equal(0, cx.Update(app => window.RootView.Read(app).SourceClicks));
        Assert.Empty(QuadsWithColor(window, 0x00ff00));
        Assert.Empty(QuadsWithColor(window, 0xff0000));
    }

    private sealed class DraggedItem;

    private sealed class GroupDragOverView : IRender<GroupDragOverView>
    {
        public IIntoElement Render(Window window, Context<GroupDragOverView> cx) =>
            Div().SizeFull()
                .Child(Div().WithId("source").Size(Px(20)).OnDrag(new DraggedItem(), (_, _, _, _) => Div()))
                .Child(Div().Size(Px(50)).Group("target").Child(
                    Div().Size(Px(10)).Bg(Rgb(0xff0000)).GroupDragOver<DraggedItem>("target", s => s.Background = Rgb(0x0000ff))));
    }

    // Upstream 32502e5 (#933): a group drag-over style applies to an element without other interactivity.
    [Fact]
    public void GroupDragOverAppliesToElementsWithoutOtherInteractivity()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new GroupDragOverView()));
        bool Paints(uint color)
        {
            window.Refresh();
            return QuadsWithColor(window, color).Length > 0;
        }

        window.SimulateMouseMove(new Point<Pixels>(5, 5));
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(5, 5), Modifiers.None));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(15, 15), MouseButton.Left, Modifiers.None));
        Assert.True(cx.App.HasActiveDrag);
        Assert.True(Paints(0xff0000) && !Paints(0x0000ff));

        // Over the group, but not over the styled child.
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(40, 60), MouseButton.Left, Modifiers.None));
        Assert.True(Paints(0x0000ff) && !Paints(0xff0000));

        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(200, 200), MouseButton.Left, Modifiers.None));
        Assert.True(Paints(0xff0000) && !Paints(0x0000ff));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADragThatEndsBackOnTheSourceIsNotAClick(bool sourceAcceptsDrops)
    {
        // GPUI's drag start takes the pending mouse-down (interactivity.rs), so releasing over the source after a
        // drag doesn't click it (FileExplorer: dragging a selection must not collapse it to the pressed row).
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new DragView { SourceAcceptsDrops = sourceAcceptsDrops }));
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(10, 10), Modifiers.None));
        window.DrawIfDirty();
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(100, 20), MouseButton.Left, Modifiers.None));
        window.DrawIfDirty();
        Assert.True(cx.App.HasActiveDrag);
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(20, 20), MouseButton.Left, Modifiers.None));
        window.DrawIfDirty();
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(20, 20), Modifiers.None));
        window.DrawIfDirty();
        Assert.False(cx.App.HasActiveDrag);
        Assert.Equal(0, cx.Update(app => window.RootView.Read(app).SourceClicks));
    }

    [Fact]
    public void DroppingOutsideATargetDropsNothing()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new DragView()));
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, new Point<Pixels>(10, 10), Modifiers.None));
        window.SimulateInput(new MouseMoveEvent(new Point<Pixels>(300, 300), MouseButton.Left, Modifiers.None));
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, new Point<Pixels>(300, 300), Modifiers.None));
        Assert.False(cx.App.HasActiveDrag);
        Assert.Empty(cx.Update(app => window.RootView.Read(app).Dropped));
    }

    // ---- Tab navigation ------------------------------------------------------------------------

    private sealed class TabView : IRender<TabView>
    {
        public readonly FocusHandle A = new FocusHandle().WithTabIndex(2).WithTabStop(true);
        public readonly FocusHandle B = new FocusHandle().WithTabIndex(1).WithTabStop(true);
        public readonly FocusHandle NotAStop = new FocusHandle().WithTabIndex(0);
        public readonly FocusHandle C = new FocusHandle().WithTabIndex(3).WithTabStop(true);
        public readonly FocusHandle InGroupFirst = new FocusHandle().WithTabIndex(0).WithTabStop(true);
        public readonly FocusHandle InGroupSecond = new FocusHandle().WithTabIndex(1).WithTabStop(true);

        public IIntoElement Render(Window window, Context<TabView> cx) =>
            Div().Size(Px(400)).Children(
                Div().TrackFocus(A).Size(Px(10)),
                Div().TrackFocus(B).Size(Px(10)),
                Div().TrackFocus(NotAStop).Size(Px(10)),
                Div().TrackFocus(C).Size(Px(10)),
                // A group at index 2 sorts after A (same index, inserted earlier) and before C; its children
                // are ordered among themselves.
                Div().TabIndex(2).TabGroup().Children(
                    Div().TrackFocus(InGroupSecond).Size(Px(10)),
                    Div().TrackFocus(InGroupFirst).Size(Px(10))));
    }

    [Fact]
    public void FocusNextAndPrevFollowTabIndicesAndGroups()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TabView()));
        TabView view = cx.Update(app => window.RootView.Read(app));

        FocusId?[] forward = new FocusId?[6];
        for (int i = 0; i < forward.Length; i++)
        {
            window.Window.FocusNext();
            window.DrawIfDirty();
            forward[i] = window.Window.FocusedId;
        }
        Assert.Equal([view.B.Id, view.A.Id, view.InGroupFirst.Id, view.InGroupSecond.Id, view.C.Id, view.B.Id], forward);

        window.Window.FocusPrev();
        window.DrawIfDirty();
        Assert.Equal(view.C.Id, window.Window.FocusedId);
    }

    // ---- Animation -----------------------------------------------------------------------------

    private sealed class AnimatedView(Animation animation) : IRender<AnimatedView>
    {
        public IIntoElement Render(Window window, Context<AnimatedView> cx) =>
            Div().Size(Px(400)).Child(
                Div().H(Px(10)).Bg(Rgb(0x0000ff))
                    .WithAnimation("grow", animation, (div, delta) => div.W(Px(100 * delta))));
    }

    private static float AnimatedWidth<T>(TestWindowHandle<T> window) where T : class =>
        Assert.Single(QuadsWithColor(window, 0x0000ff)).Bounds.Size.Width.Value;

    [Fact]
    public void OneshotAnimationAdvancesWithTheClockAndStops()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new AnimatedView(new Animation(TimeSpan.FromSeconds(1)))));
        Assert.Empty(QuadsWithColor(window, 0x0000ff)); // zero width
        Assert.True(window.Window.IsDirty);

        cx.AdvanceClock(TimeSpan.FromMilliseconds(250));
        window.DrawIfDirty();
        Assert.Equal(25f, AnimatedWidth(window), 0.01f);

        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        window.DrawIfDirty();
        Assert.Equal(100f, AnimatedWidth(window));
        Assert.False(window.Window.IsDirty);
    }

    [Fact]
    public void RepeatingAnimationWrapsAndEasingApplies()
    {
        var cx = new TestAppContext(0);
        var animation = new Animation(TimeSpan.FromSeconds(1)).Repeat().WithEasing(Easing.Quadratic);
        var window = cx.OpenWindow((_, app) => app.New(() => new AnimatedView(animation)));

        cx.AdvanceClock(TimeSpan.FromMilliseconds(1500));
        window.DrawIfDirty();
        Assert.Equal(25f, AnimatedWidth(window), 0.01f);
        Assert.True(window.Window.IsDirty);
    }

    [Fact]
    public void SteppedAnimationWakesOnlyAtStepBoundaries()
    {
        var cx = new TestAppContext(0);
        var animation = new Animation(TimeSpan.FromSeconds(1)).WithSteps(4);
        var window = cx.OpenWindow((_, app) => app.New(() => new AnimatedView(animation)));
        Assert.False(window.Window.IsDirty);

        cx.AdvanceClock(TimeSpan.FromMilliseconds(249));
        Assert.False(window.Window.IsDirty);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        Assert.True(window.Window.IsDirty);
        window.DrawIfDirty();
        Assert.Equal(25f, AnimatedWidth(window));
    }

    [Fact]
    public void EasingFunctionsMatchGpui()
    {
        Assert.Equal(0.5f, Easing.EaseInOut(0.5f));
        Assert.Equal(0.125f, Easing.EaseInOut(0.25f));
        Assert.Equal(1f, Easing.Bounce(Easing.Linear)(0.5f));
        Assert.Equal(0.5f, Easing.Bounce(Easing.Linear)(0.75f));
        Assert.Equal(1f - MathF.Pow(0.5f, 5), Easing.EaseOutQuint()(0.5f));
        Assert.Equal(0.5f, Easing.PulsatingBetween(0, 1)(0f), 0.0001f);
    }
}
