namespace Gpui.Tests;

/// <summary>
/// A <c>GroupHover</c> inside a cached view whose group is outside it (GPUI's outer-group bindings,
/// window/frame_records.rs): the cached output records which outer groups it styled itself from
/// and is rendered again when one of them appears, disappears or changes hover.
/// Port of window.rs <c>nested_cached_child_updates_when_ancestor_group_changes</c>.
/// </summary>
public class CachedGroupTests
{
    private const uint Red = 0xff0000;
    private const uint Blue = 0x0000ff;

    private sealed class ChildView : IRender<ChildView>
    {
        public int Renders;

        public IIntoElement Render(Window window, Context<ChildView> cx)
        {
            Renders++;
            return Div().Size(Px(20)).Bg(Rgb(Red)).GroupHover("g", s => s.Bg(Rgb(Blue)));
        }
    }

    private sealed class UnrelatedView : IRender<UnrelatedView>
    {
        public int Renders;

        public IIntoElement Render(Window window, Context<UnrelatedView> cx)
        {
            Renders++;
            return Div().Size(Px(10));
        }
    }

    private sealed class ParentView : IRender<ParentView>
    {
        public required Entity<ChildView> Child;
        public required Entity<UnrelatedView> Unrelated;
        public bool HasGroup;
        public bool WithOccluder;

        public IIntoElement Render(Window window, Context<ParentView> cx)
        {
            Div root = Div().Size(Px(40));
            if (HasGroup)
            {
                root = root.Group("g");
            }
            root = root
                .Child(Child.Cached(new StyleRefinement().Size(Px(20))))
                .Child(Unrelated.Cached(new StyleRefinement().Size(Px(10))));
            if (WithOccluder)
            {
                root = root.Child(Div().Absolute().Left(Px(20)).Top(Px(20)).Size(Px(20)).Occlude());
            }
            return root;
        }
    }

    private sealed class RootView : IRender<RootView>
    {
        public required Entity<ParentView> Parent;
        public bool CacheParent = true;

        public IIntoElement Render(Window window, Context<RootView> cx) =>
            CacheParent
                ? Div().Size(Px(200)).Child(Parent.Cached(new StyleRefinement().Size(Px(40))))
                : Div().Size(Px(200)).Child(Div().Size(Px(40)).Child(Parent.AsView()));
    }

    private static uint ChildColor(TestWindowHandle<RootView> window)
    {
        foreach (Quad quad in window.Scene.Quads.AsSpan())
        {
            if (quad.Bounds.Size.Width.Value == 20f)
            {
                Hsla color = quad.Background.SolidColor;
                return color == (Hsla)Rgb(Blue) ? Blue : color == (Hsla)Rgb(Red) ? Red : 0;
            }
        }
        return 0;
    }

    [Fact]
    public void CachedChildFollowsAnOuterGroupItDoesNotRender()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RootView
        {
            Parent = app.New(() => new ParentView
            {
                Child = app.New(() => new ChildView()),
                Unrelated = app.New(() => new UnrelatedView()),
            }),
        }));
        Entity<ParentView> parent = cx.Update(app => window.RootView.Read(app).Parent);
        ChildView Child() => cx.Update(app => parent.Read(app).Child.Read(app));
        UnrelatedView Unrelated() => cx.Update(app => parent.Read(app).Unrelated.Read(app));
        window.SimulateMouseMove(new Point<Pixels>(100, 100));

        // 1. Absent -> present: the group appearing renders the child that styles itself from it.
        cx.Update(app => parent.Update(app, (p, pcx) =>
        {
            p.HasGroup = true;
            pcx.Notify();
        }));
        cx.RunFrame();
        window.DrawIfDirty();
        Assert.Equal(1, Unrelated().Renders);
        int childRenders = Child().Renders;
        Assert.Equal(2, childRenders);

        // 2. The parent renders again (new group hitbox): the child is still reused.
        cx.Update(app => parent.Update(app, (_, pcx) => pcx.Notify()));
        cx.RunFrame();
        window.DrawIfDirty();
        Assert.Equal(1, Unrelated().Renders);
        Assert.Equal(childRenders, Child().Renders);
        Assert.Equal(Red, ChildColor(window));

        // Hovering the group repaints the child blue, and leaving it red again.
        window.SimulateMouseMove(new Point<Pixels>(30, 30));
        Assert.Equal(Blue, ChildColor(window));
        Assert.Equal(1, Unrelated().Renders);
        window.SimulateMouseMove(new Point<Pixels>(100, 100));
        Assert.Equal(Red, ChildColor(window));

        // 3. Cached -> uncached parent at the same bounds: the child still follows the group.
        cx.Update(app => window.RootView.Update(app, (root, rcx) =>
        {
            root.CacheParent = false;
            rcx.Notify();
        }));
        cx.RunFrame();
        window.DrawIfDirty();
        window.SimulateMouseMove(new Point<Pixels>(30, 30));
        Assert.Equal(Blue, ChildColor(window));
    }

    [Fact]
    public void CachedChildFollowsTheGroupWhenThePointerIsOverItself()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RootView
        {
            Parent = app.New(() => new ParentView
            {
                Child = app.New(() => new ChildView()),
                Unrelated = app.New(() => new UnrelatedView()),
                HasGroup = true,
            }),
        }));
        window.SimulateMouseMove(new Point<Pixels>(100, 100));
        Assert.Equal(Red, ChildColor(window));

        window.SimulateMouseMove(new Point<Pixels>(5, 5));
        Assert.Equal(Blue, ChildColor(window));
        window.SimulateMouseMove(new Point<Pixels>(100, 100));
        Assert.Equal(Red, ChildColor(window));
    }

    [Fact]
    public void ReusedChildFollowsTheGroupsCurrentHitboxWhenTheParentRendersAgain()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RootView
        {
            Parent = app.New(() => new ParentView
            {
                Child = app.New(() => new ChildView()),
                Unrelated = app.New(() => new UnrelatedView()),
                HasGroup = true,
                WithOccluder = true,
            }),
        }));
        Entity<ParentView> parent = cx.Update(app => window.RootView.Read(app).Parent);

        // Inside the group's bounds but over the occluder: the group isn't hovered.
        window.SimulateMouseMove(new Point<Pixels>(30, 30));
        Assert.Equal(Red, ChildColor(window));
        // The parent renders again with a new group hitbox; the child is reused.
        cx.Update(app => parent.Update(app, (_, pcx) => pcx.Notify()));
        cx.RunFrame();
        window.DrawIfDirty();

        // Still inside the group, now off the occluder: hovered, though the containment didn't change.
        // The reused binding follows the parent's new group hitbox, so the child renders again in
        // the first frame instead of being replayed red and corrected in a second one.
        int frames = window.Window.FrameCount;
        window.SimulateMouseMove(new Point<Pixels>(25, 5));
        Assert.Equal(Blue, ChildColor(window));
        Assert.Equal(frames + 1, window.Window.FrameCount);
    }

    [Fact]
    public void ReusedChildIsCorrectedWhenAnOccluderAppearsOverItsGroup()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RootView
        {
            Parent = app.New(() => new ParentView
            {
                Child = app.New(() => new ChildView()),
                Unrelated = app.New(() => new UnrelatedView()),
                HasGroup = true,
            }),
        }));
        Entity<ParentView> parent = cx.Update(app => window.RootView.Read(app).Parent);
        window.SimulateMouseMove(new Point<Pixels>(30, 30));
        Assert.Equal(Blue, ChildColor(window));

        // No mouse event: the occluder only shows up in the new frame's hit test, after the child
        // was replayed. The replay notices the group isn't hovered anymore and draws it again.
        cx.Update(app => parent.Update(app, (p, pcx) =>
        {
            p.WithOccluder = true;
            pcx.Notify();
        }));
        cx.RunFrame();
        window.DrawIfDirty();
        Assert.Equal(Red, ChildColor(window));
    }

    private sealed class GroupHoverHost : IRender<GroupHoverHost>
    {
        public required Entity<ChildView> Child;

        public IIntoElement Render(Window window, Context<GroupHoverHost> cx) =>
            Div().Size(Px(100)).Child(Child.Cached(new StyleRefinement().Size(Px(20))));
    }

    // Rust's `should_insert_hitbox` gives a div with a group hover style a hitbox, group or not. Its own hover doesn't
    // change what it paints, so entering or leaving it doesn't render its (cached) view again: Rust notifies only from
    // listeners, and the group's listener isn't there without a group.
    [Fact]
    public void AGroupHoverDivGetsAHitboxWhoseHoverRendersNothing()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new GroupHoverHost { Child = app.New(() => new ChildView()) }));
        Assert.Equal(1, window.Window.RenderedHitboxCount);
        Entity<ChildView> child = cx.Update(app => window.RootView.Read(app).Child);
        int renders = cx.Update(app => child.Read(app).Renders);
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        window.SimulateMouseMove(new Point<Pixels>(50, 50));
        window.SimulateMouseMove(new Point<Pixels>(10, 10));
        Assert.Equal(renders, cx.Update(app => child.Read(app).Renders));
        Assert.Equal(Red, ChildColorIn(window.Scene));
    }

    private static uint ChildColorIn(Scene scene)
    {
        foreach (Quad quad in scene.Quads.AsSpan())
        {
            Hsla color = quad.Background.SolidColor;
            return color == (Hsla)Rgb(Blue) ? Blue : color == (Hsla)Rgb(Red) ? Red : 0;
        }
        return 0;
    }
}
