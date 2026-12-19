namespace Gpui.Tests;

/// <summary>Cached views (<c>AnyView.Cached</c>): output reuse across frames and what invalidates it.</summary>
public class CachedViewTests
{
    private sealed record Bump : IAction;

    /// <summary>A leaf view: a colored box with a clickable, hoverable, focusable button and some text.</summary>
    private sealed class LeafView : IRender<LeafView>
    {
        public int Renders;
        public int Clicks;
        public int Actions;
        public uint Color = 0x00ff00;
        public bool WithDeferred;
        public bool Minimal;
        public readonly FocusHandle Focus = new FocusHandle().WithTabStop(true);

        public IIntoElement Render(Window window, Context<LeafView> cx)
        {
            Renders++;
            if (Minimal)
            {
                return Div().Size(Px(100)).Child(Div().Size(Px(10))).Child(Div().Size(Px(10))).Child(Div().Size(Px(10)));
            }
            Div root = Div().Size(Px(100)).Bg(Rgb(Color))
                .Child(Div().WithId("button")
                    .W(Px(40)).H(Px(20))
                    .Bg(Rgb(0x0000ff))
                    .Hover(s => s.Background = Rgb(0xff0000))
                    .CursorPointer()
                    .OnClick(cx.Listener<ClickEvent>((view, _, _, _) => view.Clicks++)))
                .Child(Div().WithId("focusable")
                    .TrackFocus(Focus)
                    .OnAction<Bump>((_, _, app) => cx.Entity.Update(app, (v, _) => v.Actions++))
                    .W(Px(40)).H(Px(20)))
                .Child("label")
                .Child(Div().Group("corner").Absolute().Top(Px(80)).Left(Px(60)).Size(Px(20))
                    .Child(Div().Size(Px(10)).Bg(Rgb(0x111111)).GroupHover("corner", s => s.Background = Rgb(0x123456))))
                .Child(Div().WithId("scroll").Absolute().Top(Px(80)).Left(Px(0)).W(Px(50)).H(Px(20)).OverflowYScroll()
                    .Child(Div().W(Px(50)).H(Px(60)).Bg(Rgb(0x654321))));
            if (WithDeferred)
            {
                root = root.Child(new Deferred(Div().Absolute().Top(Px(300)).Left(Px(300)).Size(Px(10)).Bg(Rgb(0xabcdef))));
            }
            return root;
        }
    }

    private sealed class RootView : IRender<RootView>
    {
        public required Entity<LeafView> First;
        public required Entity<LeafView> Second;
        public int Renders;
        public float FirstWidth = 100;
        public float ClipHeight = 500;
        public uint TextColor = 0x000000;
        public bool CacheFirst = true;

        public IIntoElement Render(Window window, Context<RootView> cx)
        {
            Renders++;
            IIntoElement first = CacheFirst
                ? First.Cached(new StyleRefinement().W(Px(FirstWidth)).H(Px(100)))
                : First.AsView();
            return Div().Size(Px(800)).Flex().FlexRow()
                .Child(Div().W(Px(400)).H(Px(ClipHeight)).OverflowHidden().TextColor(Rgb(TextColor)).Child(first))
                .Child(Second.Cached(new StyleRefinement().Size(Px(100))));
        }
    }

    private static (TestAppContext Cx, TestWindowHandle<RootView> Window) Open()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RootView
        {
            First = app.New(() => new LeafView()),
            Second = app.New(() => new LeafView { Color = 0x00ffff }),
        }));
        return (cx, window);
    }

    private static LeafView First(TestAppContext cx, TestWindowHandle<RootView> window) =>
        cx.Update(app => window.RootView.Read(app).First.Read(app));

    private static LeafView Second(TestAppContext cx, TestWindowHandle<RootView> window) =>
        cx.Update(app => window.RootView.Read(app).Second.Read(app));

    private static void NotifyRoot(TestAppContext cx, TestWindowHandle<RootView> window, Action<RootView>? change = null)
    {
        cx.Update(app => window.RootView.Update(app, (view, vcx) =>
        {
            change?.Invoke(view);
            vcx.Notify();
        }));
        window.DrawIfDirty();
    }

    private static void NotifyLeaf(TestAppContext cx, TestWindowHandle<RootView> window, Func<RootView, Entity<LeafView>> leaf, Action<LeafView>? change = null)
    {
        cx.Update(app => leaf(window.RootView.Read(app)).Update(app, (view, vcx) =>
        {
            change?.Invoke(view);
            vcx.Notify();
        }));
        window.DrawIfDirty();
    }

    private static Quad[] QuadsOfColor(TestWindowHandle<RootView> window, uint rgb) =>
        [.. window.Scene.Quads.AsSpan().ToArray().Where(q => q.Background.SolidColor == (Hsla)Rgb(rgb))];

    // Rust's request_frame with `force_render` (a GPU device was recovered with a new, empty atlas) refreshes the window
    // so cached views render again instead of replaying sprites that point at the old atlas.
    [Fact]
    public void AForcedFrameRendersCachedViewsAgain()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        Assert.Equal(1, First(cx, window).Renders);
        window.PlatformWindow.Callbacks.RequestFrame!(new RequestFrameOptions());
        Assert.Equal(1, First(cx, window).Renders);
        window.PlatformWindow.Callbacks.RequestFrame!(new RequestFrameOptions { ForceRender = true });
        Assert.Equal(2, First(cx, window).Renders);
        Assert.Equal(2, Second(cx, window).Renders);
    }

    [Fact]
    public void CachedViewIsNotRenderedAgainWhenAnUnrelatedViewNotifies()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        Assert.Equal(1, First(cx, window).Renders);
        Assert.Equal(1, Second(cx, window).Renders);
        int quads = window.Scene.Quads.Count;
        int sprites = window.Scene.MonochromeSprites.Count;

        NotifyRoot(cx, window);
        NotifyRoot(cx, window);

        Assert.Equal(3, cx.Update(app => window.RootView.Read(app).Renders));
        Assert.Equal(1, First(cx, window).Renders);
        Assert.Equal(1, Second(cx, window).Renders);
        // The reused output is still painted, identically.
        Assert.Equal(quads, window.Scene.Quads.Count);
        Assert.Equal(sprites, window.Scene.MonochromeSprites.Count);
        Assert.Single(QuadsOfColor(window, 0x00ff00));
        Assert.Single(QuadsOfColor(window, 0x00ffff));
    }

    [Fact]
    public void NotifiedCachedChildRendersAgainAndItsSiblingDoesNot()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();

        NotifyLeaf(cx, window, r => r.First, leaf => leaf.Color = 0xff00ff);

        Assert.Equal(2, First(cx, window).Renders);
        Assert.Equal(1, Second(cx, window).Renders);
        // Notifying a view dirties its ancestors, so the root rendered again too.
        Assert.Equal(2, cx.Update(app => window.RootView.Read(app).Renders));
        Assert.Single(QuadsOfColor(window, 0xff00ff));
        Assert.Empty(QuadsOfColor(window, 0x00ff00));
        Assert.Single(QuadsOfColor(window, 0x00ffff));
    }

    [Fact]
    public void ClicksAndHoverWorkInsideReusedOutput()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        // Several frames in which the second view only replays its output.
        for (int i = 0; i < 4; i++)
        {
            NotifyLeaf(cx, window, r => r.First);
        }
        Assert.Equal(1, Second(cx, window).Renders);

        // The second leaf sits at x = 400.
        var button = new Point<Pixels>(410, 10);
        window.SimulateMouseMove(new Point<Pixels>(600, 500));
        int firstRenders = First(cx, window).Renders;
        window.SimulateClick(button);
        // Hovering redraws only the view that painted the hovered element.
        Assert.Equal(firstRenders, First(cx, window).Renders);
        window.SimulateClick(button);
        Assert.Equal(2, Second(cx, window).Clicks);
        Assert.Equal(CursorStyle.PointingHand, window.PlatformWindow.CursorStyle);

        // The hover style shows: hovering notifies the view that painted the button.
        Assert.Single(QuadsOfColor(window, 0xff0000));
        // The cursor style survives frames that reuse the output.
        NotifyLeaf(cx, window, r => r.First);
        NotifyLeaf(cx, window, r => r.First);
        Assert.Equal(CursorStyle.PointingHand, window.PlatformWindow.CursorStyle);
        Assert.Single(QuadsOfColor(window, 0xff0000));

        window.SimulateMouseMove(new Point<Pixels>(430, 70));
        Assert.Empty(QuadsOfColor(window, 0xff0000));
        Assert.Equal(CursorStyle.Arrow, window.PlatformWindow.CursorStyle);
    }

    [Fact]
    public void GroupHoverInsideCachedViewFollowsTheMouse()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        NotifyLeaf(cx, window, r => r.First);
        Assert.Empty(QuadsOfColor(window, 0x123456));

        // The group has no hover style of its own: entering its hitbox redraws the view that owns it.
        window.SimulateMouseMove(new Point<Pixels>(475, 95));
        Assert.Single(QuadsOfColor(window, 0x123456));
        window.SimulateMouseMove(new Point<Pixels>(430, 70));
        Assert.Empty(QuadsOfColor(window, 0x123456));
    }

    [Fact]
    public void ScrollingWorksInOutputReusedForManyFrames()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        // Enough frames that the elements the second view rendered would have been recycled
        // (into other views' elements) if its reused listeners didn't keep them.
        for (int i = 0; i < 4; i++)
        {
            NotifyLeaf(cx, window, r => r.First, leaf => leaf.Minimal = true);
        }
        Assert.Equal(1, Second(cx, window).Renders);
        float Top() => QuadsOfColor(window, 0x654321).Single(q => q.Bounds.Origin.X.Value >= 400 * window.Window.ScaleFactor).Bounds.Origin.Y.Value;
        float before = Top();

        window.SimulateScroll(new Point<Pixels>(410, 90), new Point<Pixels>(0, -15));

        Assert.Equal(before - (15 * window.Window.ScaleFactor), Top());
    }

    [Fact]
    public void ActionsReachFocusedElementsInsideReusedOutput()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        cx.Update(app => window.Window.Focus(window.RootView.Read(app).Second.Read(app).Focus));
        window.DrawIfDirty();
        NotifyRoot(cx, window);
        NotifyRoot(cx, window);
        int renders = Second(cx, window).Renders;

        Assert.True(cx.Update(_ => window.Window.DispatchAction(new Bump())));
        Assert.Equal(1, Second(cx, window).Actions);
        Assert.True(cx.Update(_ => window.Window.FocusPathContains(Second(cx, window).Focus.Id)));
        Assert.Equal(renders, Second(cx, window).Renders);
    }

    [Fact]
    public void ReuseKeyIncludesBounds()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        NotifyRoot(cx, window, root => root.FirstWidth = 120);
        Assert.Equal(2, First(cx, window).Renders);
        Assert.Equal(1, Second(cx, window).Renders);
    }

    [Fact]
    public void ReuseKeyIncludesContentMask()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        NotifyRoot(cx, window, root => root.ClipHeight = 50);
        Assert.Equal(2, First(cx, window).Renders);
        Assert.Equal(1, Second(cx, window).Renders);
    }

    [Fact]
    public void ReuseKeyIncludesTextStyle()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        Hsla TextColor() => window.Scene.MonochromeSprites.AsSpan().ToArray().First(s => s.Bounds.Origin.X.Value < 400 * window.Window.ScaleFactor).Color;
        Assert.Equal((Hsla)Rgb(0x000000), TextColor());

        NotifyRoot(cx, window, root => root.TextColor = 0x112233);

        Assert.Equal(2, First(cx, window).Renders);
        Assert.Equal(1, Second(cx, window).Renders);
        Assert.Equal((Hsla)Rgb(0x112233), TextColor());
    }

    [Fact]
    public void RefreshRendersCachedViewsAgain()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        window.Refresh();
        Assert.Equal(2, First(cx, window).Renders);
        Assert.Equal(2, Second(cx, window).Renders);
    }

    [Fact]
    public void CacheBypassRendersCachedViewsEveryFrameUntilItEnds()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        cx.Update(_ => window.Window.BeginViewCacheBypass(ViewCacheBypass.Accessibility));
        window.DrawIfDirty();
        Assert.Equal(2, First(cx, window).Renders);
        NotifyRoot(cx, window);
        Assert.Equal(3, First(cx, window).Renders);
        Assert.Equal(3, Second(cx, window).Renders);

        cx.Update(_ => window.Window.EndViewCacheBypass(ViewCacheBypass.Accessibility));
        NotifyRoot(cx, window);
        Assert.Equal(3, First(cx, window).Renders);
    }

    [Fact]
    public void UncachedChildRendersEveryFrame()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        NotifyRoot(cx, window, root => root.CacheFirst = false);
        NotifyRoot(cx, window);
        Assert.Equal(3, First(cx, window).Renders);
        Assert.Equal(1, Second(cx, window).Renders);
    }

    [Fact]
    public void DeferredDrawsInsideReusedOutputArePainted()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        NotifyLeaf(cx, window, r => r.Second, leaf => leaf.WithDeferred = true);
        Assert.Single(QuadsOfColor(window, 0xabcdef));

        NotifyRoot(cx, window);
        NotifyRoot(cx, window);

        Assert.Equal(2, Second(cx, window).Renders);
        Assert.Single(QuadsOfColor(window, 0xabcdef));
    }

    /// <summary>A cached view that itself renders a cached child.</summary>
    private sealed class OuterView : IRender<OuterView>
    {
        public required Entity<LeafView> Inner;
        public required Entity<LeafView> Other;
        public int Renders;

        public IIntoElement Render(Window window, Context<OuterView> cx)
        {
            Renders++;
            return Div().Size(Px(300)).Flex()
                .Child(Inner.Cached(new StyleRefinement().Size(Px(100))))
                .Child(Other.Cached(new StyleRefinement().Size(Px(100))));
        }
    }

    private sealed class NestedRoot : IRender<NestedRoot>
    {
        public required Entity<OuterView> Outer;

        public IIntoElement Render(Window window, Context<NestedRoot> cx) =>
            Div().Size(Px(800)).Child(Outer.Cached(new StyleRefinement().Size(Px(300))));
    }

    [Fact]
    public void NotifyingANestedViewRendersItsCachedAncestorsButNotTheirOtherChildren()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) =>
        {
            Entity<LeafView> innerView = app.New(() => new LeafView());
            Entity<LeafView> otherView = app.New(() => new LeafView { Color = 0x00ffff });
            Entity<OuterView> outerView = app.New(() => new OuterView { Inner = innerView, Other = otherView });
            return app.New(() => new NestedRoot { Outer = outerView });
        });
        Entity<OuterView> outer = cx.Update(app => window.RootView.Read(app).Outer);
        Entity<LeafView> inner = cx.Update(app => outer.Read(app).Inner);
        Entity<LeafView> other = cx.Update(app => outer.Read(app).Other);

        // A frame in which the outer view only replays its output, its children included.
        cx.Update(app => window.RootView.Update(app, (_, vcx) => vcx.Notify()));
        window.DrawIfDirty();
        Assert.Equal(1, cx.Update(app => outer.Read(app).Renders));

        cx.Update(app => inner.Update(app, (v, vcx) =>
        {
            v.Color = 0xff00ff;
            vcx.Notify();
        }));
        window.DrawIfDirty();

        Assert.Equal(2, cx.Update(app => inner.Read(app).Renders));
        Assert.Equal(2, cx.Update(app => outer.Read(app).Renders));
        Assert.Equal(1, cx.Update(app => other.Read(app).Renders));

        // The reused grandchild still works after its parent re-rendered around it.
        window.SimulateClick(new Point<Pixels>(110, 10));
        Assert.Equal(1, cx.Update(app => other.Read(app).Clicks));

        // And a later notify of only the other child leaves the first one alone.
        int innerRenders = cx.Update(app => inner.Read(app).Renders);
        cx.Update(app => other.Update(app, (_, vcx) => vcx.Notify()));
        window.DrawIfDirty();
        Assert.Equal(innerRenders, cx.Update(app => inner.Read(app).Renders));
        Assert.Single(window.Scene.Quads.AsSpan().ToArray(), q => q.Background.SolidColor == (Hsla)Rgb(0xff00ff));
    }

    [Fact]
    public void ReusedLayoutRangesStayCachedForTheNextFrame()
    {
        var text = new TextSystem(new TestTextSystem());
        FontRun[] runs = [new(3, new FontId(0))];
        TextSystem.LineLayoutIndex start = text.LayoutIndex();
        LineLayout first = text.LayoutLine("abc", Px(16), runs);
        TextSystem.LineLayoutIndex end = text.LayoutIndex();
        text.FinishFrame();

        // A frame that reuses the output that used the line, without laying it out.
        text.ReuseLayouts(start, end);
        text.FinishFrame();

        Assert.Same(first, text.LayoutLine("abc", Px(16), runs));
        text.FinishFrame();
        text.FinishFrame();
        Assert.NotSame(first, text.LayoutLine("abc", Px(16), runs));
    }

    [Fact]
    public void TabOrderIncludesReusedOutput()
    {
        (TestAppContext cx, TestWindowHandle<RootView> window) = Open();
        cx.Update(app => window.Window.Focus(First(cx, window).Focus));
        window.DrawIfDirty();
        NotifyLeaf(cx, window, r => r.First);
        // Rendered at first and once for the focus change, which redraws everything; then reused.
        Assert.Equal(2, Second(cx, window).Renders);

        cx.Update(_ => window.Window.FocusNext());

        Assert.Equal(Second(cx, window).Focus.Id, window.Window.FocusedId);
    }

    [Fact]
    public void SceneReplaysARangeOfAnotherScene()
    {
        var previous = new Scene();
        var mask = new ContentMask<ScaledPixels>(new Bounds<ScaledPixels>(default, new Size<ScaledPixels>(new(100), new(100))));
        Quad Quad(float x) => new()
        {
            Bounds = new Bounds<ScaledPixels>(new Point<ScaledPixels>(new(x), new(0)), new Size<ScaledPixels>(new(10), new(10))),
            ContentMask = mask,
            Background = Rgb(0xff0000),
        };
        previous.Insert(Quad(0));
        int start = previous.PaintOperationCount;
        previous.PushLayer();
        previous.Insert(Quad(20));
        previous.InsertPath([new(0, 0), new(10, 0), new(0, 10)], [3], Rgb(0x00ff00), FillRule.NonZero, mask);
        previous.PopLayer();
        previous.Insert(Quad(40));
        int end = previous.PaintOperationCount;
        previous.Insert(Quad(60));
        previous.Finish();

        var next = new Scene();
        next.Replay(previous, start, end);
        next.Finish();

        Assert.Equal([20f, 40f], next.Quads.AsSpan().ToArray().Select(q => q.Bounds.Origin.X.Value).Order());
        Assert.Equal(1, next.Paths.Count);
        Assert.Equal(3, next.PathVertices.Count);
        Assert.Equal(end - start, next.PaintOperationCount);
    }

    private sealed class AnimatedView : IRender<AnimatedView>
    {
        public int Renders;

        public IIntoElement Render(Window window, Context<AnimatedView> cx)
        {
            Renders++;
            window.RequestAnimationFrame();
            return Div().Size(Px(10)).Bg(Rgb(0x222222));
        }
    }

    private sealed class AnimatedRoot : IRender<AnimatedRoot>
    {
        public required Entity<AnimatedView> Animated;
        public required Entity<LeafView> Still;

        public IIntoElement Render(Window window, Context<AnimatedRoot> cx) =>
            Div().Size(Px(800)).Flex()
                .Child(Animated.Cached(new StyleRefinement().Size(Px(10))))
                .Child(Still.Cached(new StyleRefinement().Size(Px(100))));
    }

    [Fact]
    public void AnimationFrameRequestsRenderTheRequestingCachedViewAgain()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new AnimatedRoot
        {
            Animated = app.New(() => new AnimatedView()),
            Still = app.New(() => new LeafView()),
        }));
        Entity<AnimatedView> animated = cx.Update(app => window.RootView.Read(app).Animated);
        Entity<LeafView> still = cx.Update(app => window.RootView.Read(app).Still);
        int renders = cx.Update(app => animated.Read(app).Renders);
        int stillRenders = cx.Update(app => still.Read(app).Renders);

        window.DrawIfDirty();
        window.DrawIfDirty();

        Assert.True(cx.Update(app => animated.Read(app).Renders) >= renders + 2);
        Assert.Equal(stillRenders, cx.Update(app => still.Read(app).Renders));
    }

    private sealed class SquareView : IRender<SquareView>
    {
        public IIntoElement Render(Window window, Context<SquareView> cx) => Div().SizeFull().Bg(Rgb(0x2563eb));
    }

    private sealed class TwiceView(Entity<SquareView> square) : IRender<TwiceView>
    {
        public IIntoElement Render(Window window, Context<TwiceView> cx) =>
            Div().Flex()
                .Child(Div().Opacity(0.5f).Size(Px(40)).Child(square.Cached(new StyleRefinement().SizeFull())))
                .Child(Div().Opacity(0.2f).Size(Px(40)).Child(square.Cached(new StyleRefinement().SizeFull())));
    }

    // One cached view shown twice in a frame without ids telling the two apart shares one recording
    // in GPUI, which is flattened again when the second paints: the first occurrence is painted
    // twice (the original's opacity_blend scene shows its 0.5 square at 0.75). The port matches.
    [Fact]
    public void AViewCachedTwiceInAFramePaintsItsFirstOccurrenceTwice()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TwiceView(app.New(() => new SquareView()))));
        window.Refresh();
        float[] opacities = [.. window.Scene.Quads.AsSpan().ToArray().Select(q => MathF.Round(q.Background.SolidColor.A, 2)).Order()];
        Assert.Equal([0.2f, 0.5f, 0.5f], opacities);
    }
}
