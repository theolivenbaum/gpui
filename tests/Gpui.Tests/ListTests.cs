namespace Gpui.Tests;

public class ListTests
{
    private static uint ColorFor(int index) => 0x100000u + (uint)index;

    private static Div Row(int index, float height) =>
        Div().H(Px(height)).WFull().Bg(Rgb(ColorFor(index)));

    private static int[] VisibleRows(Scene scene) =>
        [.. scene.Quads.AsSpan().ToArray()
            .Select(q => q.Background.SolidColor.ToRgba())
            .Select(c => (int)Math.Round(c.B * 255) | ((int)Math.Round(c.G * 255) << 8))
            .Order()];

    private sealed class UniformView(int count, UniformListScrollHandle handle) : IRender<UniformView>
    {
        public int RenderedItems;

        public IIntoElement Render(Window window, Context<UniformView> cx) =>
            Div().Size(Px(200)).Child(
                UniformList("list", count, (range, _, _) =>
                {
                    var rows = new List<IIntoElement>();
                    for (int i = range.Start.Value; i < range.End.Value; i++)
                    {
                        RenderedItems++;
                        rows.Add(Row(i, 20));
                    }
                    return rows;
                }).TrackScroll(handle).H(Px(100)).WFull());
    }

    [Fact]
    public void UniformListRendersOnlyVisibleItems()
    {
        var cx = new TestAppContext(0);
        var handle = new UniformListScrollHandle();
        var window = cx.OpenWindow((_, app) => app.New(() => new UniformView(1_000_000, handle)));

        Assert.Equal([0, 1, 2, 3, 4], VisibleRows(window.Scene));
        Assert.True(cx.Update(app => window.RootView.Read(app).RenderedItems) < 50);
    }

    [Fact]
    public void UniformListScrollsWithTheWheel()
    {
        var cx = new TestAppContext(0);
        var handle = new UniformListScrollHandle();
        var window = cx.OpenWindow((_, app) => app.New(() => new UniformView(100, handle)));

        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -50));

        Assert.Equal(new Pixels(50), handle.ScrollOffset);
        Assert.Equal([2, 3, 4, 5, 6, 7], VisibleRows(window.Scene));
        Quad first = window.Scene.Quads.AsSpan().ToArray().MinBy(q => q.Bounds.Origin.Y.Value);
        Assert.Equal(-10f, first.Bounds.Origin.Y.Value);
    }

    [Fact]
    public void UniformListScrollToItemRevealsIt()
    {
        var cx = new TestAppContext(0);
        var handle = new UniformListScrollHandle();
        var window = cx.OpenWindow((_, app) => app.New(() => new UniformView(1000, handle)));

        handle.ScrollToItem(500, ScrollStrategy.Top);
        window.Refresh();
        Assert.Equal(500, VisibleRows(window.Scene)[0]);

        handle.ScrollToBottom();
        window.Refresh();
        Assert.Equal(999, VisibleRows(window.Scene)[^1]);
        Assert.Equal(new Pixels((1000 * 20) - 100), handle.ScrollOffset);
    }

    private sealed class VariableView(ListState state) : IRender<VariableView>
    {
        public IIntoElement Render(Window window, Context<VariableView> cx) =>
            Div().Size(Px(200)).Child(
                List(state, (i, _, _) => Row(i, 10 + (i % 3 * 10))).H(Px(100)).WFull());
    }

    [Fact]
    public void ListMeasuresVariableHeightItems()
    {
        var cx = new TestAppContext(0);
        var state = new ListState(100);
        var window = cx.OpenWindow((_, app) => app.New(() => new VariableView(state)));

        // Heights 10, 20, 30, 10, 20, 30... fill 100px with rows 0..5 (offsets 0,10,30,60,70,90).
        Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
        Quad row4 = quads.Single(q => q.Background.SolidColor == (Hsla)Rgb(ColorFor(4)));
        Assert.Equal(70f, row4.Bounds.Origin.Y.Value);
        Assert.Equal(20f, row4.Bounds.Size.Height.Value);
        Assert.Equal(new Bounds<Pixels>(new Point<Pixels>(0, 30), new Size<Pixels>(200, 30)), state.BoundsForItem(2));
    }

    [Fact]
    public void BottomAlignedListStartsAtTheEndAndFollowsAppends()
    {
        var cx = new TestAppContext(0);
        var state = new ListState(50, ListAlignment.Bottom);
        var window = cx.OpenWindow((_, app) => app.New(() => new VariableView(state)));

        Assert.Equal(49, VisibleRows(window.Scene)[^1]);
        Assert.True(state.IsScrolledToEnd);

        state.Splice(new Range(50, 50), 5);
        window.Refresh();
        Assert.Equal(54, VisibleRows(window.Scene)[^1]);
    }

    [Fact]
    public void ListScrollByAndLogicalScrollTop()
    {
        var cx = new TestAppContext(0);
        var state = new ListState(100);
        var window = cx.OpenWindow((_, app) => app.New(() => new VariableView(state)));

        window.SimulateScroll(new Point<Pixels>(10, 10), new Point<Pixels>(0, -35));
        Assert.Equal(new ListOffset(2, new Pixels(5)), state.LogicalScrollTop);
        Assert.Equal(2, VisibleRows(window.Scene)[0]);
    }

    private sealed class OverlayView(Point<Pixels> anchor) : IRender<OverlayView>
    {
        public IIntoElement Render(Window window, Context<OverlayView> cx) =>
            Div().Size(Px(300)).Bg(Rgb(0x000001))
                .Child(Deferred(Anchored().Position(anchor)
                    .Child(Div().W(Px(100)).H(Px(50)).Bg(Rgb(0x0000ff)))))
                .Child(Div().Size(Px(300)).Bg(Rgb(0x000002)));
    }

    [Fact]
    public void AnchoredPlacesChildAtPositionAndDeferredPaintsOnTop()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new OverlayView(new Point<Pixels>(20, 30))));

        Quad[] quads = window.Scene.Quads.AsSpan().ToArray();
        Quad popup = quads.Single(q => q.Background.SolidColor == (Hsla)Rgb(0x0000ff));
        Quad sibling = quads.Single(q => q.Background.SolidColor == (Hsla)Rgb(0x000002));
        Assert.Equal((20f, 30f), (popup.Bounds.Origin.X.Value, popup.Bounds.Origin.Y.Value));
        // Quads are drawn in list order (sorted by draw order); overlapping quads may share an order.
        Assert.True(Array.IndexOf(quads, popup) > Array.IndexOf(quads, sibling));
    }

    [Fact]
    public void AnchoredSwitchesAnchorWhenItWouldOverflowTheWindow()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new OverlayView(new Point<Pixels>(0, 0))));
        Size<Pixels> viewport = window.Window.ViewportSize;
        var near = new Point<Pixels>(viewport.Width - 10, viewport.Height - 10);
        window = cx.OpenWindow((_, app) => app.New(() => new OverlayView(near)));

        Quad popup = window.Scene.Quads.AsSpan().ToArray().Single(q => q.Background.SolidColor == (Hsla)Rgb(0x0000ff));
        Assert.Equal((near.X.Value - 100, near.Y.Value - 50), (popup.Bounds.Origin.X.Value, popup.Bounds.Origin.Y.Value));
    }

    private sealed class FuncView(Func<IIntoElement> render) : IRender<FuncView>
    {
        public IIntoElement Render(Window window, Context<FuncView> cx) => render();
    }

    // Port of interactivity.rs `scroll_handle_matches_uniform_list`: a uniform list's base handle answers like the handle
    // of a scrolling column with the same rows (Rust's `ScrollHandle::set_uniform_children`).
    [Fact]
    public void AUniformListsBaseHandleMatchesAScrollingColumn()
    {
        GpuiTest.Property(Strategy.Tuple(Strategy.Range(1, 40), Strategy.Range(1, 40), Strategy.Range(1, 120), Strategy.Index),
            (TestAppContext cx, (int Count, int Height, int Viewport, SampleIndex Target) input) =>
            {
                (int count, int height, int viewport, SampleIndex sample) = input;
                var explicitHandle = new ScrollHandle();
                var list = new UniformListScrollHandle();
                ScrollHandle uniform = list.BaseHandle;
                int target = sample.Index(count);
                var size = new Size<Pixels>(100, viewport);
                var column = cx.OpenWindow((_, app) => app.New(() => new FuncView(() =>
                    Div().WithId("rows").SizeFull().Flex().FlexCol().OverflowYScroll().TrackScroll(explicitHandle)
                        .Children(Enumerable.Range(0, count).Select(_ => (IIntoElement)Div().FlexNone().H(Px(height)).WFull())))), size);
                var uniformWindow = cx.OpenWindow((_, app) => app.New(() => new FuncView(() =>
                    UniformList("list", count, (range, _, _) => Enumerable.Range(range.Start.Value, range.End.Value - range.Start.Value)
                        .Select(_ => (IIntoElement)Div().H(Px(height)).WFull())).TrackScroll(list).SizeFull())), size);

                void Draw()
                {
                    column.Refresh();
                    uniformWindow.Refresh();
                    Assert.Equal(explicitHandle.Bounds, uniform.Bounds);
                    Assert.Equal(explicitHandle.MaxOffset, uniform.MaxOffset);
                    Assert.Equal(explicitHandle.Offset, uniform.Offset);
                    Assert.Equal(explicitHandle.ChildrenCount, uniform.ChildrenCount);
                    for (int index = 0; index <= count; index++)
                    {
                        Assert.Equal(explicitHandle.BoundsForItem(index), uniform.BoundsForItem(index));
                    }
                    Assert.Equal(explicitHandle.LogicalScrollTop, uniform.LogicalScrollTop);
                    Assert.Equal(explicitHandle.LogicalScrollBottom, uniform.LogicalScrollBottom);
                }

                Draw();
                foreach (ScrollHandle handle in new[] { explicitHandle, uniform })
                {
                    handle.ScrollToTopOfItem(target);
                }
                Draw();
                foreach (ScrollHandle handle in new[] { explicitHandle, uniform })
                {
                    handle.ScrollToItem(count - 1 - target);
                }
                Draw();
                Assert.Equal(-list.ScrollOffset, uniform.Offset.Y);
            });
    }
}
