namespace Gpui.Tests;

/// <summary>The element inspector (GPUI's <c>inspector</c> feature: <c>window.rs</c> <c>inspector_tests</c> and the picking code).</summary>
public class InspectorTests
{
    private sealed class InspectorTestRoot(Entity<InspectorTestView> child) : IRender<InspectorTestRoot>
    {
        public Entity<InspectorTestView> Child { get; } = child;

        public IIntoElement Render(Window window, Context<InspectorTestRoot> cx) =>
            Child.Cached(new StyleRefinement().Size(Px(100)));
    }

    private sealed class InspectorTestView : IRender<InspectorTestView>
    {
        public float[] ChildWidths { get; } = new float[3];

        public int Renders;

        public IIntoElement Render(Window window, Context<InspectorTestView> cx)
        {
            Renders++;
            float[] widths = ChildWidths;
            return Div().WithId("inspector-root").Flex()
                .Children(Enumerable.Range(0, 3).Select(i => (IIntoElement)Div().Size(Px(10)).FlexShrink0()
                    .Child(Canvas((bounds, _, _) => widths[i] = bounds.Size.Width.Value).SizeFull())));
        }
    }

    private static void AssertClosedInspector(VisualTestContext vcx, Entity<InspectorTestRoot> root)
    {
        vcx.Window.Refresh();
        vcx.Window.Draw();
        vcx.Window.Draw();
        InspectorTestView view = root.Read(vcx).Child.Read(vcx);
        Assert.Equal([10f, 10f, 10f], view.ChildWidths);
        // A closed inspector has no bookkeeping and leaves no style overrides.
        Assert.False(vcx.Window.IsInspectorOpen);
        Assert.Null(vcx.Window.InspectorInstanceCounts);
        Assert.Null(vcx.Window.InspectorHitboxes);
    }

    [Fact]
    public void InspectorOnlyTracksItsOpenWindow()
    {
        // Port of inspector_only_tracks_its_open_window.
        GpuiTest.Run(cx =>
        {
            var windows = new (Entity<InspectorTestRoot> Root, VisualTestContext Cx)[2];
            for (int i = 0; i < 2; i++)
            {
                windows[i] = cx.AddWindowView<InspectorTestRoot>((_, vcx) => new InspectorTestRoot(vcx.New(() => new InspectorTestView())));
            }
            foreach (var (root, vcx) in windows)
            {
                AssertClosedInspector(vcx, root);
            }
            for (int round = 0; round < 2; round++)
            {
                var (root, vcx) = windows[0];
                Window window = vcx.Window;
                InspectorTestView view = root.Read(cx).Child.Read(cx);
                window.ToggleInspector();
                window.Draw();
                Assert.Equal([10f, 10f, 10f], view.ChildWidths);
                InspectorElementPath path = window.InspectorInstanceCounts!.Single(entry => entry.Value == 3).Key;
                var selected = new InspectorElementId(path, 1);
                HitboxId hitbox = window.InspectorHitboxes!.Single(entry => entry.Value == selected).Key;
                Point<Pixels> position = window.RenderedFrameHitbox(hitbox).Bounds.Center;

                vcx.SimulateMouseMove(position);
                vcx.SimulateMouseDown(position);
                vcx.SimulateMouseUp(position);
                Assert.False(window.IsInspectorPicking);
                Assert.Equal(selected, window.Inspector!.Value.Read(cx).ActiveElementId);

                window.Draw();
                Assert.True(window.WithInspectorState(selected, (ref DivInspectorState? state, Window _) =>
                {
                    Assert.NotNull(state);
                    Assert.Equal(new StyleRefinement().W(Px(10)).Width, state.BaseStyle.Width);
                    state.BaseStyle.W(Px(25));
                    return true;
                }));
                window.Refresh();
                window.Draw();
                Assert.Equal([10f, 25f, 10f], view.ChildWidths);

                AssertClosedInspector(windows[1].Cx, windows[1].Root);
                window.ToggleInspector();
                AssertClosedInspector(vcx, root);
            }
        });
    }

    private sealed class FnView(Func<Window, Context<FnView>, IIntoElement> render) : IRender<FnView>
    {
        public IIntoElement Render(Window window, Context<FnView> cx) => render(window, cx);
    }

    private static (Entity<FnView> View, VisualTestContext Cx) Open(TestAppContext cx, Func<Window, Context<FnView>, IIntoElement> render) =>
        cx.AddWindowView<FnView>((_, _) => new FnView(render));

    [Fact]
    public void ElementIdsCarryTheSourceLocationAndDisambiguateSiblings()
    {
        var cx = new TestAppContext(0);
        int line = 0;
        var (_, vcx) = Open(cx, (_, _) =>
        {
            line = CurrentLine() + 1;
            Div root = Div().WithId("root");
            return root.Children(Enumerable.Range(0, 2).Select(_ => (IIntoElement)Div().Size(Px(5))));
        });
        vcx.Window.ToggleInspector();
        vcx.Window.Draw();
        var counts = vcx.Window.InspectorInstanceCounts!;
        KeyValuePair<InspectorElementPath, int> root = counts.Single(entry => entry.Key.SourceLocation.Line == line);
        KeyValuePair<InspectorElementPath, int> siblings = counts.Single(entry => entry.Key.SourceLocation.Line == line + 1);
        Assert.Equal(1, root.Value);
        Assert.Equal(2, siblings.Value);
        Assert.EndsWith(nameof(InspectorTests) + ".cs", siblings.Key.SourceLocation.File);
        // Paths are qualified by the nearest element with an id, the element itself included.
        Assert.Equal(root.Key.GlobalId, siblings.Key.GlobalId);
        Assert.NotEqual(default, root.Key.GlobalId);
        Assert.Equal(new InspectorElementId(siblings.Key, 1), new InspectorElementId(siblings.Key with { }, 1));
    }

    private static int CurrentLine([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => line;

    [Fact]
    public void PickingTakesTheMouseHighlightsAndBypassesViewCaching()
    {
        var cx = new TestAppContext(0);
        int clicks = 0;
        var (_, vcx) = Open(cx, (_, _) => Div().Size(Px(200))
            .Child(Div().WithId("button").Size(Px(50)).OnClick((_, _, _) => clicks++)));
        Window window = vcx.Window;
        var center = new Point<Pixels>(25, 25);
        vcx.SimulateClick(center);
        Assert.Equal(1, clicks);

        window.ToggleInspector();
        vcx.RunUntilParkedWithFrame();
        Assert.True(window.IsInspectorPicking);
        Assert.Equal(ViewCacheBypass.Inspector, window.ViewCacheBypass & ViewCacheBypass.Inspector);

        vcx.SimulateMouseMove(center);
        InspectorElementId hovered = window.Inspector!.Value.Read(cx).ActiveElementId!;
        Assert.Equal(50, window.InspectorRenderedBounds(hovered).Size.Width.Value);
        // The hovered element is highlighted with GPUI's color.
        Hsla highlight = Rgba(0x61afef4d);
        Assert.Contains(vcx.Window.RenderedScene.Quads.AsSpan().ToArray(), q =>
            q.Background.SolidColor == highlight && q.Bounds.Size.Width.Value == 50);

        // While picking the app doesn't see the mouse; the click selects instead.
        vcx.SimulateClick(center);
        Assert.Equal(1, clicks);
        Assert.False(window.IsInspectorPicking);
        Assert.Equal(hovered, window.Inspector!.Value.Read(cx).ActiveElementId);
        // Selecting the hovered element changes nothing it draws, so (as in GPUI) the highlight goes with the next frame.
        window.Refresh();
        vcx.RunUntilParkedWithFrame();
        Assert.Equal(ViewCacheBypass.None, window.ViewCacheBypass & ViewCacheBypass.Inspector);
        Assert.DoesNotContain(vcx.Window.RenderedScene.Quads.AsSpan().ToArray(), q => q.Background.SolidColor == highlight);

        vcx.SimulateClick(center);
        Assert.Equal(2, clicks);

        // Picking again: hitboxes exist only while picking.
        window.Inspector!.Value.Update(cx, (inspector, _) => inspector.StartPicking());
        window.Refresh();
        vcx.RunUntilParkedWithFrame();
        Assert.NotEmpty(window.InspectorHitboxes!);
    }

    [Fact]
    public void CachedViewsRenderEveryFrameWhilePicking()
    {
        var cx = new TestAppContext(0);
        var (root, vcx) = cx.AddWindowView<InspectorTestRoot>((_, vcx) => new InspectorTestRoot(vcx.New(() => new InspectorTestView())));
        InspectorTestView view = root.Read(cx).Child.Read(cx);
        int renders = view.Renders;
        vcx.Window.Invalidate();
        vcx.Window.Draw();
        Assert.Equal(renders, view.Renders);

        vcx.Window.ToggleInspector();
        vcx.Window.Draw();
        vcx.Window.Invalidate();
        vcx.Window.Draw();
        Assert.Equal(renders + 2, view.Renders);
        // Divs of the cached view are pickable.
        Assert.Equal(4, vcx.Window.InspectorHitboxes!.Count);
    }

    [Fact]
    public void TheWheelPicksDeeperElements()
    {
        var cx = new TestAppContext(0);
        var (_, vcx) = Open(cx, (_, _) => Div().Size(Px(200))
            .Child(Div().Size(Px(100))
                .Child(Div().Size(Px(50)))));
        Window window = vcx.Window;
        window.ToggleInspector();
        vcx.RunUntilParkedWithFrame();
        var position = new Point<Pixels>(10, 10);
        vcx.SimulateMouseMove(position);
        Assert.Equal(50, ActiveWidth());
        // One layer per 36 px of scrolling (3 lines of 12 px).
        vcx.SimulateScroll(position, new Point<Pixels>(0, 36));
        Assert.Equal(100, ActiveWidth());
        vcx.SimulateScroll(position, new Point<Pixels>(0, 36));
        Assert.Equal(200, ActiveWidth());
        // Clamped at the deepest layer.
        vcx.SimulateScroll(position, new Point<Pixels>(0, 360));
        Assert.Equal(200, ActiveWidth());
        vcx.SimulateScroll(position, new Point<Pixels>(0, -1000));
        Assert.Equal(50, ActiveWidth());

        float ActiveWidth() => window.InspectorRenderedBounds(window.Inspector!.Value.Read(cx).ActiveElementId!).Size.Width.Value;
    }

    [Fact]
    public void TheInspectorTakesAStripOnTheRightAndRendersRegisteredStates()
    {
        var cx = new TestAppContext(0);
        cx.Update(app =>
        {
            app.SetInspectorRenderer((inspector, window, icx) => Div().WithId("inspector-panel").SizeFull().Bg(Rgb(0x222222))
                .Children(inspector.RenderInspectorStates(window, icx)));
            app.RegisterInspectorElement<DivInspectorState>((_, _) => (id, state, _, _) =>
                Div().Size(Px(state.Bounds.Size.Width.Value)).H(Px(3)).Bg(Rgb(0x00ff00)));
        });
        cx.RunFrame();
        Bounds<Pixels> rootBounds = default;
        var (_, vcx) = Open(cx, (_, _) => Div().SizeFull().Child(Canvas((bounds, _, _) => rootBounds = bounds).SizeFull()));
        Window window = vcx.Window;
        Pixels full = window.ViewportSize.Width;
        Assert.Equal(full, rootBounds.Size.Width);

        window.ToggleInspector();
        vcx.RunUntilParkedWithFrame();
        Pixels strip = window.RemSize * 30;
        Assert.Equal((full - strip).Value, rootBounds.Size.Width.Value);
        Quad panel = vcx.Window.RenderedScene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == Rgb(0x222222));
        Assert.Equal((full - strip).Value, panel.Bounds.Origin.X.Value);
        Assert.Equal(strip.Value, panel.Bounds.Size.Width.Value);

        // Selecting the root div shows its state through the registered renderer.
        vcx.SimulateClick(new Point<Pixels>(10, 10));
        window.Refresh();
        vcx.RunUntilParkedWithFrame();
        Quad state = vcx.Window.RenderedScene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == Rgb(0x00ff00));
        Assert.Equal((full - strip).Value, state.Bounds.Size.Width.Value);
        DivInspectorState divState = window.Inspector!.Value.Read(cx).ActiveElementState<DivInspectorState>()!;
        Assert.Equal((full - strip).Value, divState.Bounds.Size.Width.Value);
    }
}
