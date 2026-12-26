namespace Gpui.Tests;

/// <summary>
/// <see cref="A11yMirror"/>, the tree copy the Windows and macOS adapters serve from: how updates (hand-built, and the
/// ones a real window sends) become the changes those adapters turn into UI Automation events and NSAccessibility
/// notifications.
/// </summary>
public class A11yMirrorTests
{
    private static readonly A11yNodeId Root = A11yNodeId.Root;
    private static readonly A11yNodeId A = new(1), B = new(2), C = new(3), D = new(4);

    private static A11yNode Node(A11yNodeId id, Role role, params A11yNodeId[] children)
    {
        var node = new A11yNode(id, role) { Bounds = new A11yRect(0, 0, 10, 10) };
        foreach (A11yNodeId child in children)
        {
            node.PushChild(child);
        }
        return node;
    }

    private static List<A11yChange> Apply(A11yMirror mirror, A11yNode[] nodes, A11yNodeId[]? removed = null, A11yNodeId? focus = null, bool full = false)
    {
        var changes = new List<A11yChange>();
        mirror.Apply(nodes, removed ?? [], focus ?? mirror.Focus, focus is not null, full, changes);
        return changes;
    }

    private static A11yMirror Mirror(params A11yNode[] nodes)
    {
        var mirror = new A11yMirror();
        Assert.Empty(Apply(mirror, nodes, full: true));
        return mirror;
    }

    [Fact]
    public void TheFirstTreeReportsNothingAndLinksParents()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.Button), Node(B, Role.List, C), Node(C, Role.ListItem));
        Assert.True(mirror.HasTree);
        Assert.Equal(B, mirror.Parent(C)!.Id);
        Assert.Equal(1, mirror.IndexInParent(B));
        Assert.Equal(A, mirror.Sibling(B, -1)!.Id);
        Assert.Null(mirror.Sibling(B, 1));
        Assert.Null(mirror.Parent(Root));
    }

    [Fact]
    public void ChangedPropertiesAreReportedPerNode()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.CheckBox), Node(B, Role.Slider));
        A11yNode a = Node(A, Role.CheckBox);
        a.Label = "Wifi";
        a.Toggled = Toggled.True;
        a.Disabled = true;
        A11yNode b = Node(B, Role.Slider);
        b.NumericValue = 3;
        b.Bounds = new A11yRect(0, 0, 20, 10);
        b.AddAction(AccessibleAction.Increment);
        List<A11yChange> changes = Apply(mirror, [a, b]);
        Assert.Equal(
            [
                new(A11yChangeKind.Name, A), new(A11yChangeKind.Toggled, A), new(A11yChangeKind.Enabled, A),
                new(A11yChangeKind.Shape, B), new(A11yChangeKind.NumericValue, B), new(A11yChangeKind.Bounds, B),
            ],
            changes);
        Assert.Equal("Wifi", mirror.Nodes[A].Label);
        // Sending the same nodes again changes nothing.
        Assert.Empty(Apply(mirror, [a, b]));
    }

    [Fact]
    public void ALabelsTextIsItsName()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A), Node(A, Role.Label));
        A11yNode a = Node(A, Role.Label);
        a.Value = "Hello";
        Assert.Equal([new(A11yChangeKind.Name, A), new(A11yChangeKind.Value, A)], Apply(mirror, [a]));
        Assert.Equal("Hello", A11yMirror.Name(mirror.Nodes[A]));
    }

    [Fact]
    public void ChildrenChangesComeWithIndexesAndRemovedNodes()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B, C), Node(A, Role.Button), Node(B, Role.Button), Node(C, Role.Button));
        List<A11yChange> changes = Apply(mirror, [Node(Root, Role.Window, A, D, C), Node(D, Role.Link)], removed: [B]);
        Assert.Equal(
            [
                new(A11yChangeKind.ChildRemoved, Root, B, 1),
                new(A11yChangeKind.ChildAdded, Root, D, 1),
                new(A11yChangeKind.Removed, B),
            ],
            changes);
        Assert.False(mirror.TryGetNode(B, out _));
        Assert.Null(mirror.Parent(B));
        Assert.Equal(Root, mirror.Parent(D)!.Id);
    }

    [Fact]
    public void AReorderIsOneEvent()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.Button), Node(B, Role.Button));
        Assert.Equal([new A11yChange(A11yChangeKind.ChildrenReordered, Root)], Apply(mirror, [Node(Root, Role.Window, B, A)]));
        Assert.Equal(0, mirror.IndexInParent(B));
    }

    [Fact]
    public void ANodeThatMovesKeepsItsNewParent()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.Group, C), Node(B, Role.Group), Node(C, Role.Button));
        // The new parent comes first in the update, the old one after.
        Apply(mirror, [Node(B, Role.Group, C), Node(A, Role.Group)]);
        Assert.Equal(B, mirror.Parent(C)!.Id);
    }

    [Fact]
    public void FocusIsReportedLastWithWhereItCameFrom()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.Button), Node(B, Role.Button));
        A11yNode a = Node(A, Role.Button);
        a.Label = "First";
        Assert.Equal([new(A11yChangeKind.Name, A), new(A11yChangeKind.Focus, B, Root)], Apply(mirror, [a], focus: B));
        Assert.Equal(B, mirror.Focus);
        // A focused node that leaves takes focus back to the root.
        Apply(mirror, [Node(Root, Role.Window, A)], removed: [B]);
        Assert.Equal(Root, mirror.Focus);
        // Focus on a node the mirror doesn't have lands on the root.
        Assert.Empty(Apply(mirror, [], focus: new A11yNodeId(99)));
    }

    [Fact]
    public void AFullTreeAfterTheFirstReportsWhatItDropped()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.Button), Node(B, Role.Button));
        List<A11yChange> changes = Apply(mirror, [Node(Root, Role.Window, A), Node(A, Role.Button)], full: true);
        Assert.Equal([new(A11yChangeKind.ChildRemoved, Root, B, 1), new(A11yChangeKind.Removed, B)], changes);
        Assert.Equal(2, mirror.Nodes.Count);
    }

    [Fact]
    public void SelectionChangesAreReportedOncePerContainer()
    {
        A11yNode Tab(A11yNodeId id, bool selected)
        {
            A11yNode tab = Node(id, Role.Tab);
            tab.Selected = selected;
            return tab;
        }
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A), Node(A, Role.TabList, B, C), Tab(B, true), Tab(C, false));
        List<A11yChange> changes = Apply(mirror, [Tab(B, false), Tab(C, true)]);
        Assert.Equal(
            [new(A11yChangeKind.Selected, B), new(A11yChangeKind.Selected, C), new(A11yChangeKind.SelectionChanged, A)],
            changes);
        Assert.Equal(A, mirror.SelectionContainerOf(C));
        var items = new List<A11yNode>();
        mirror.Items(mirror.Nodes[A], items);
        Assert.Equal([B, C], items.Select(item => item.Id));
    }

    [Fact]
    public void HitTestingFindsTheDeepestNodeUnderThePoint()
    {
        A11yNode root = Node(Root, Role.Window, A, B);
        root.Bounds = new A11yRect(0, 0, 100, 100);
        A11yNode a = Node(A, Role.Group, C);
        a.Bounds = new A11yRect(0, 0, 50, 50);
        A11yNode c = Node(C, Role.Button);
        c.Bounds = new A11yRect(10, 10, 20, 20);
        A11yNode b = Node(B, Role.Button);
        b.Bounds = new A11yRect(40, 40, 60, 60);
        A11yMirror mirror = Mirror(root, a, c, b);
        Assert.Equal(C, mirror.HitTest(15, 15)!.Id);
        // Later siblings are on top.
        Assert.Equal(B, mirror.HitTest(45, 45)!.Id);
        Assert.Equal(A, mirror.HitTest(5, 5)!.Id);
        Assert.Equal(Root, mirror.HitTest(90, 90)!.Id);
    }

    [Fact]
    public void ApplyingSmallUpdatesAllocatesNothingOnceWarm()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.Button), Node(B, Role.Button));
        A11yNode first = Node(A, Role.Button);
        first.Label = "one";
        A11yNode second = Node(A, Role.Button);
        second.Label = "two";
        A11yNode[] one = [first], two = [second];
        A11yNodeId[] none = [];
        var changes = new List<A11yChange>(16);
        for (int i = 0; i < 4; i++)
        {
            changes.Clear();
            mirror.Apply(i % 2 == 0 ? one : two, none, Root, focusChanged: false, isFullTree: false, changes);
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            changes.Clear();
            mirror.Apply(i % 2 == 0 ? one : two, none, Root, focusChanged: false, isFullTree: false, changes);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal([new A11yChange(A11yChangeKind.Name, A)], changes);
    }

    // ---- What a real window sends ---------------------------------------------------------------

    private sealed class Checkbox : IRender<Checkbox>
    {
        public bool Checked;
        public bool ShowExtra;

        public IIntoElement Render(Window window, Context<Checkbox> cx) => Div()
            .Child(Div().WithId("wifi").Role(Role.CheckBox).AriaLabel("Wi-Fi").AriaToggled(Checked ? Toggled.True : Toggled.False))
            .Child(Div().WithId("ok").Role(Role.Button).AriaLabel("OK"))
            .When(ShowExtra, d => d.Child(Div().WithId("extra").Role(Role.Button).AriaLabel("Extra")));
    }

    private static void Feed(A11yMirror mirror, TestA11yUpdate update, List<A11yChange> changes) =>
        mirror.Apply(update.Nodes, update.Removed, update.Focus, update.FocusChanged, update.IsFullTree, changes);

    [Fact]
    public void AWindowsUpdatesBecomeChangesForThePlatform()
    {
        var cx = new TestAppContext(0);
        TestWindowHandle<Checkbox> window = cx.OpenWindow((_, app) => app.New(() => new Checkbox()), new Size<Pixels>(400, 300));
        var mirror = new A11yMirror();
        var changes = new List<A11yChange>();

        // Activation: the adapter gets just the root, then the first frame's full tree.
        Feed(mirror, window.PlatformWindow.SimulateA11yActivation(), changes);
        Assert.Empty(changes);
        int seen = window.PlatformWindow.A11yUpdates.Count;
        window.Visual.RunUntilParkedWithFrame();
        Assert.True(window.PlatformWindow.A11yUpdates.Count > seen);
        foreach (TestA11yUpdate update in window.PlatformWindow.A11yUpdates.Skip(seen))
        {
            Feed(mirror, update, changes);
        }
        A11yNode wifi = mirror.Nodes.Values.Single(n => n.Label == "Wi-Fi");
        A11yNode ok = mirror.Nodes.Values.Single(n => n.Label == "OK");
        Assert.Equal([new(A11yChangeKind.ChildAdded, Root, wifi.Id, 0), new(A11yChangeKind.ChildAdded, Root, ok.Id, 1)],
            changes.Where(c => c.Kind != A11yChangeKind.Bounds));

        // Toggling the check box changes only it.
        changes.Clear();
        seen = window.PlatformWindow.A11yUpdates.Count;
        cx.Update(app => window.RootView.Update(app, (view, vcx) =>
        {
            view.Checked = true;
            vcx.Notify();
        }));
        window.DrawIfDirty();
        foreach (TestA11yUpdate update in window.PlatformWindow.A11yUpdates.Skip(seen))
        {
            Feed(mirror, update, changes);
        }
        Assert.Equal([new A11yChange(A11yChangeKind.Toggled, wifi.Id)], changes);
        Assert.Equal(Toggled.True, mirror.Nodes[wifi.Id].Toggled);

        // A new button is a child added at the end; hiding it again removes it.
        changes.Clear();
        seen = window.PlatformWindow.A11yUpdates.Count;
        cx.Update(app => window.RootView.Update(app, (view, vcx) =>
        {
            view.ShowExtra = true;
            vcx.Notify();
        }));
        window.DrawIfDirty();
        cx.Update(app => window.RootView.Update(app, (view, vcx) =>
        {
            view.ShowExtra = false;
            vcx.Notify();
        }));
        window.DrawIfDirty();
        foreach (TestA11yUpdate update in window.PlatformWindow.A11yUpdates.Skip(seen))
        {
            Feed(mirror, update, changes);
        }
        Assert.Equal(3, changes.Count);
        Assert.Equal(A11yChangeKind.ChildAdded, changes[0].Kind);
        Assert.Equal(2, changes[0].Index);
        Assert.Equal(new A11yChange(A11yChangeKind.ChildRemoved, Root, changes[0].Other, 2), changes[1]);
        Assert.Equal(new A11yChange(A11yChangeKind.Removed, changes[0].Other), changes[2]);
    }
}
