namespace Gpui.Tests;

/// <summary>
/// The accessibility tree (port of gpui's window/a11y.rs tests and the a11y tests in window.rs,
/// element.rs and interactivity.rs): which elements get nodes, the per-frame diff sent to the
/// platform adapter, focus, actions, and cached-view reuse.
/// </summary>
public class AccessibilityTests
{
    private sealed class FnView(Func<Window, Context<FnView>, IIntoElement> render) : IRender<FnView>
    {
        public int Renders;

        public IIntoElement Render(Window window, Context<FnView> cx)
        {
            Renders++;
            return render(window, cx);
        }
    }

    private static (TestAppContext Cx, TestWindowHandle<FnView> Window) Open(Func<Window, Context<FnView>, IIntoElement> render, bool activate = true)
    {
        var cx = new TestAppContext(0);
        TestWindowHandle<FnView> window = cx.OpenWindow((_, app) => app.New(() => new FnView(render)), new Size<Pixels>(400, 300));
        if (activate)
        {
            window.SimulateA11yActivation();
        }
        return (cx, window);
    }

    private static void Notify(TestAppContext cx, TestWindowHandle<FnView> window)
    {
        cx.Update(app => window.RootView.Update(app, (_, vcx) => vcx.Notify()));
        window.DrawIfDirty();
    }

    private static A11yNode NodeLabeled(TestWindowHandle<FnView> window, string label) =>
        window.Window.A11yNodes.Values.Single(n => n.Label == label);

    private static A11yNode Root(TestWindowHandle<FnView> window) => window.Window.A11yNodes[A11yNodeId.Root];

    private static string[] ChildLabels(TestWindowHandle<FnView> window, A11yNode node) =>
        [.. node.Children.Select(id => window.Window.A11yNodes[id].Label ?? window.Window.A11yNodes[id].Value ?? "")];

    [Fact]
    public void NoTreeIsBuiltOrSentUntilAssistiveTechnologyConnects()
    {
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div().WithId("b").Role(Role.Button).AriaLabel("Go"), activate: false);
        Notify(cx, window);
        Assert.False(window.Window.IsA11yActive);
        Assert.Empty(window.PlatformWindow.A11yUpdates);
        Assert.Empty(window.Window.A11yNodes);
        Assert.NotNull(window.PlatformWindow.A11yCallbacks);
    }

    // Rust's Application::new_inaccessible: the window never initializes the adapter, so no tree is ever built.
    [Fact]
    public void AnInaccessibleAppNeverOffersATree()
    {
        var cx = new TestAppContext(0);
        cx.Update(app => app.AccessibilityForceDisabled = true);
        TestWindowHandle<FnView> window = cx.OpenWindow((_, app) => app.New(() => new FnView((_, _) => Div().WithId("b").Role(Role.Button).AriaLabel("Go"))));
        Assert.False(window.Window.IsA11yEnabled);
        Assert.Null(window.PlatformWindow.A11yCallbacks);
        Notify(cx, window);
        Assert.False(window.Window.IsA11yActive);
        Assert.Empty(window.Window.A11yNodes);
        Assert.Empty(window.PlatformWindow.A11yUpdates);
    }

    [Fact]
    public void ActivationReturnsTheRootAndTheNextFrameSendsTheWholeTree()
    {
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div().WithId("b").Role(Role.Button).AriaLabel("Go"), activate: false);
        window.Window.SetTitle("Demo");
        window.PlatformWindow.ScaleFactor = 2;
        TestA11yUpdate initial = window.PlatformWindow.SimulateA11yActivation();
        Assert.True(initial.IsFullTree);
        A11yNode initialRoot = Assert.Single(initial.Nodes);
        Assert.Equal((A11yNodeId.Root, Role.Window, "Demo"), (initialRoot.Id, initialRoot.Role, initialRoot.Label));

        cx.RunUntilParked();
        window.DrawIfDirty();
        TestA11yUpdate update = Assert.Single(window.PlatformWindow.A11yUpdates);
        Assert.True(update.IsFullTree);
        Assert.Equal(2, update.Nodes.Count);
        A11yNode root = update.Node(A11yNodeId.Root)!;
        Assert.Equal("Demo", root.Label);
        // The root covers the content area, in device pixels.
        Assert.Equal(new A11yRect(0, 0, 800, 600), root.Bounds);
        A11yNode button = update.Nodes.Single(n => n.Role == Role.Button);
        Assert.Equal("Go", button.Label);
        Assert.Equal([button.Id], root.Children);
        Assert.Equal(A11yNodeId.Root, update.Focus);
        Assert.True(window.Window.IsA11yActive);
    }

    [Fact]
    public void OnlyElementsWithAnIdAndARoleGetNodes()
    {
        (_, TestWindowHandle<FnView> window) = Open((_, _) => Div()
            .Child(Div().Role(Role.Button).AriaLabel("no id"))
            .Child(Div().WithId("no-role").AriaLabel("no role"))
            .Child(Div().WithId("generic").Role(Role.GenericContainer).AriaLabel("generic"))
            .Child(Div().WithId("kept").Role(Role.Button).AriaLabel("kept")));
        Assert.Equal(["kept"], ChildLabels(window, Root(window)));
        Assert.Equal(2, window.Window.A11yNodes.Count);
    }

    [Fact]
    public void NodesNestUnderTheNearestAncestorWithANode()
    {
        (_, TestWindowHandle<FnView> window) = Open((_, _) => Div().WithId("list").Role(Role.List).AriaLabel("list")
            .Child(Div().WithId("wrapper") // no role: transparent
                .Child(Div().WithId("a").Role(Role.ListItem).AriaLabel("a"))
                .Child(Div().WithId("b").Role(Role.ListItem).AriaLabel("b")
                    .Child(Div().WithId("inner").Role(Role.Button).AriaLabel("inner"))))
            .Child(Div().WithId("c").Role(Role.ListItem).AriaLabel("c")));
        Assert.Equal(["list"], ChildLabels(window, Root(window)));
        Assert.Equal(["a", "b", "c"], ChildLabels(window, NodeLabeled(window, "list")));
        Assert.Equal(["inner"], ChildLabels(window, NodeLabeled(window, "b")));
        Assert.Empty(NodeLabeled(window, "a").Children);
    }

    [Fact]
    public void TextWithAnIdIsALabelWithItsTextAsValue()
    {
        (_, TestWindowHandle<FnView> window) = Open((_, _) => Div()
            .Child(AccessibleText("Hello"))
            .Child("plain text is not exposed")
            .Child(Elements.Text("t", "Named")));
        A11yNode[] labels = [.. Root(window).Children.Select(id => window.Window.A11yNodes[id])];
        Assert.Equal([(Role.Label, "Hello"), (Role.Label, "Named")], labels.Select(n => (n.Role, n.Value)));
    }

    [Fact]
    public void NodeBoundsAreDevicePixelsRoundedPerEdge()
    {
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div().P(Px(10.3f))
            .Child(Div().WithId("b").Role(Role.Button).AriaLabel("b").W(Px(20.2f)).H(Px(10))));
        window.PlatformWindow.ScaleFactor = 2;
        window.Refresh();
        _ = cx;
        A11yNode button = NodeLabeled(window, "b");
        Assert.Equal(new A11yRect(21, 21, 61, 41), button.Bounds);
    }

    [Fact]
    public void FramesThatChangeNothingSendNothing()
    {
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div().WithId("b").Role(Role.Button).AriaLabel("Go"));
        int sent = window.PlatformWindow.A11yUpdates.Count;
        Notify(cx, window);
        Notify(cx, window);
        window.Refresh();
        Assert.Equal(sent, window.PlatformWindow.A11yUpdates.Count);
    }

    [Fact]
    public void AChangedNodeIsTheOnlyOneSent()
    {
        string label = "Count: 0";
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div().WithId("root").Role(Role.Group).AriaLabel("group")
            .Child(Div().WithId("counter").Role(Role.SpinButton).AriaLabel(label))
            .Child(Div().WithId("other").Role(Role.Button).AriaLabel("other")));
        label = "Count: 1";
        Notify(cx, window);
        TestA11yUpdate update = window.LastA11yUpdate!;
        Assert.False(update.IsFullTree);
        A11yNode changed = Assert.Single(update.Nodes);
        Assert.Equal("Count: 1", changed.Label);
        Assert.Empty(update.Removed);
        Assert.False(update.FocusChanged);
    }

    [Fact]
    public void RemovedNodesAreReportedWithTheirParentsNewChildren()
    {
        bool show = true;
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div().WithId("list").Role(Role.List).AriaLabel("list")
            .Child(Div().WithId("a").Role(Role.ListItem).AriaLabel("a"))
            .When(show, d => d.Child(Div().WithId("b").Role(Role.ListItem).AriaLabel("b")
                .Child(Div().WithId("b-inner").Role(Role.Button).AriaLabel("b-inner")))));
        A11yNodeId b = NodeLabeled(window, "b").Id;
        A11yNodeId inner = NodeLabeled(window, "b-inner").Id;
        show = false;
        Notify(cx, window);
        TestA11yUpdate update = window.LastA11yUpdate!;
        Assert.Equal(new[] { b, inner }.OrderBy(id => id.Value), update.Removed.OrderBy(id => id.Value));
        A11yNode list = Assert.Single(update.Nodes);
        Assert.Equal("list", list.Label);
        Assert.Single(list.Children);
        Assert.Equal(3, window.Window.A11yNodes.Count);
    }

    [Fact]
    public void FocusIsReportedAndAFocusChangeAloneIsSent()
    {
        var first = new FocusHandle();
        var second = new FocusHandle();
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div()
            .Child(Div().WithId("first").Role(Role.Button).AriaLabel("first").TrackFocus(first))
            .Child(Div().WithId("second").Role(Role.Button).AriaLabel("second").TrackFocus(second))
            .Child(Div().WithId("unexposed").TrackFocus(new FocusHandle())));
        Assert.Equal(A11yNodeId.Root, window.Window.A11yFocus);
        Assert.True(NodeLabeled(window, "first").SupportsAction(AccessibleAction.Focus));

        cx.Update(_ => window.Window.Focus(second));
        window.DrawIfDirty();
        TestA11yUpdate update = window.LastA11yUpdate!;
        Assert.True(update.FocusChanged);
        Assert.Equal(NodeLabeled(window, "second").Id, update.Focus);
        Assert.Empty(update.Nodes);

        cx.Update(_ => window.Window.Blur());
        window.DrawIfDirty();
        Assert.Equal(A11yNodeId.Root, window.LastA11yUpdate!.Focus);
    }

    [Fact]
    public void TheActiveDescendantOfTheFocusedNodeIsReportedFocused()
    {
        var list = new FocusHandle();
        var other = new FocusHandle();
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div()
            .Child(Div().WithId("other").Role(Role.Button).AriaLabel("other").TrackFocus(other)
                .Child(Div().WithId("o3").Role(Role.ListBoxOption).AriaLabel("o3")))
            .Child(Div().WithId("list").Role(Role.ListBox).AriaLabel("list").TrackFocus(list)
                .Child(Div().WithId("o1").Role(Role.ListBoxOption).AriaLabel("o1"))
                .Child(Div().WithId("o2").Role(Role.ListBoxOption).AriaLabel("o2").AriaActiveDescendant())));
        cx.Update(_ => window.Window.Focus(list));
        window.DrawIfDirty();
        Assert.Equal(NodeLabeled(window, "o2").Id, window.Window.A11yFocus);
        // The claim only counts inside the focused node.
        cx.Update(_ => window.Window.Focus(other));
        window.DrawIfDirty();
        Assert.Equal(NodeLabeled(window, "other").Id, window.Window.A11yFocus);
    }

    [Fact]
    public void DuplicateIdsKeepTheFirstNode()
    {
        (_, TestWindowHandle<FnView> window) = Open((_, _) => Div()
            .Child(Div().WithId("same").Role(Role.Button).AriaLabel("first"))
            .Child(Div().WithId("same").Role(Role.Button).AriaLabel("second")));
        Assert.Equal(["first"], ChildLabels(window, Root(window)));
    }

    [Fact]
    public void AriaPropertiesAndActionsAreWritten()
    {
        (_, TestWindowHandle<FnView> window) = Open((_, _) => Div()
            .Child(Div().WithId("spin").Role(Role.SpinButton).AriaLabel("spin")
                .AriaNumericValue(3).AriaMinNumericValue(0).AriaMaxNumericValue(10).AriaNumericValueStep(1)
                .AriaDescription("desc").AriaKeyShortcuts("ctrl-k").AriaId("spin-id").AriaValue("three").AriaPlaceholder("n")
                .OnA11yAction(AccessibleAction.Increment, (_, _, _) => { })
                .OnClick((_, _, _) => { }))
            .Child(Div().WithId("switch").Role(Role.Switch).AriaLabel("switch").AriaToggled(Toggled.True).AriaDisabled(true))
            .Child(Div().WithId("item").Role(Role.TreeItem).AriaLabel("item").AriaLevel(2).AriaPositionInSet(3).AriaSizeOfSet(5)
                .AriaExpanded(false).AriaSelected(true).AriaOrientation(Orientation.Vertical))
            .Child(Div().WithId("cell").Role(Role.Cell).AriaLabel("cell").AriaRowIndex(1).AriaColumnIndex(2).AriaRowCount(3).AriaColumnCount(4)));
        A11yNode spin = NodeLabeled(window, "spin");
        Assert.Equal((3d, 0d, 10d, 1d), (spin.NumericValue, spin.MinNumericValue, spin.MaxNumericValue, spin.NumericValueStep));
        Assert.Equal(("desc", "ctrl-k", "spin-id", "three", "n"), (spin.Description, spin.KeyboardShortcut, spin.AuthorId, spin.Value, spin.Placeholder));
        Assert.True(spin.SupportsAction(AccessibleAction.Increment));
        Assert.True(spin.SupportsAction(AccessibleAction.Click));
        Assert.False(spin.SupportsAction(AccessibleAction.Focus));
        A11yNode toggle = NodeLabeled(window, "switch");
        Assert.Equal((Toggled.True, true), (toggle.Toggled, toggle.Disabled));
        Assert.False(toggle.SupportsAction(AccessibleAction.Click));
        A11yNode item = NodeLabeled(window, "item");
        // aria-posinset is 1-based; the node's position is 0-based.
        Assert.Equal((2, 2, 5), (item.Level, item.PositionInSet, item.SizeOfSet));
        Assert.Equal((false, true, Orientation.Vertical), (item.Expanded, item.Selected, item.Orientation));
        A11yNode cell = NodeLabeled(window, "cell");
        Assert.Equal((1, 2, 3, 4), (cell.RowIndex, cell.ColumnIndex, cell.RowCount, cell.ColumnCount));
    }

    [Fact]
    public void ActionListenersRunOnTheForegroundExecutor()
    {
        int count = 0;
        A11yActionData? received = null;
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, vcx) => Div().WithId("spin").Role(Role.SpinButton).AriaLabel($"Count: {count}")
            .OnA11yAction(AccessibleAction.Increment, (data, _, _) =>
            {
                count++;
                received = data;
                vcx.Notify();
            }));
        A11yNodeId spin = NodeLabeled(window, "Count: 0").Id;
        window.PlatformWindow.SimulateA11yAction(new A11yActionRequest(spin, AccessibleAction.Increment, new A11yActionData(NumericValue: 2)));
        Assert.Equal(0, count); // queued, not run from the adapter's thread
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(1, count);
        Assert.Equal(2, received?.NumericValue);
        Assert.Equal("Count: 1", window.Window.A11yNodes[spin].Label);

        // Other actions and unknown nodes do nothing.
        window.SimulateA11yAction(spin, AccessibleAction.Decrement);
        window.SimulateA11yAction(new A11yNodeId(12345), AccessibleAction.Increment);
        Assert.Equal(1, count);
    }

    [Fact]
    public void ClickWithoutAListenerClicksTheNodesCenter()
    {
        int clicks = 0;
        (_, TestWindowHandle<FnView> window) = Open((_, _) => Div()
            .Child(Div().Size(Px(50)))
            .Child(Div().WithId("b").Role(Role.Button).AriaLabel("b").Size(Px(20)).OnClick((_, _, _) => clicks++)));
        window.SimulateA11yAction(NodeLabeled(window, "b").Id, AccessibleAction.Click);
        Assert.Equal(1, clicks);
        Assert.Equal(new Point<Pixels>(10, 60), window.Window.MousePosition);
    }

    [Fact]
    public void FocusAndBlurWithoutListenersMoveTheWindowsFocus()
    {
        var handle = new FocusHandle();
        (_, TestWindowHandle<FnView> window) = Open((_, _) => Div().WithId("b").Role(Role.Button).AriaLabel("b").TrackFocus(handle));
        A11yNodeId b = NodeLabeled(window, "b").Id;
        window.SimulateA11yAction(b, AccessibleAction.Focus);
        Assert.Equal(handle.Id, window.Window.FocusedId);
        Assert.Equal(b, window.Window.A11yFocus);
        window.SimulateA11yAction(b, AccessibleAction.Blur);
        Assert.Null(window.Window.FocusedId);
        Assert.Equal(A11yNodeId.Root, window.Window.A11yFocus);
    }

    [Fact]
    public void SyntheticChildrenAreAddedUnderTheElementsNode()
    {
        (_, TestWindowHandle<FnView> window) = Open((_, _) => Div().WithId("field").Role(Role.TextInput).AriaLabel("field")
            .A11ySyntheticChildren(builder =>
            {
                A11yNode? run = builder.PushChild(builder.SyntheticNodeId(0), Role.Label);
                run!.Value = "hello";
                Assert.Null(builder.PushChild(builder.SyntheticNodeId(0), Role.Label));
                builder.PushChild(builder.SyntheticNodeId("second"), Role.Label)!.Value = "world";
                builder.ParentNode.Description = "two runs";
            }));
        A11yNode field = NodeLabeled(window, "field");
        Assert.Equal("two runs", field.Description);
        Assert.Equal(["hello", "world"], ChildLabels(window, field));
    }

    [Fact]
    public void EphemeralIdsCountInBijectiveBase26()
    {
        int[] ids = [0, 1, 25, 26, 27, 51, 52, 701, 702];
        Assert.Equal(["a", "b", "z", "aa", "ab", "az", "ba", "zz", "aaa"], ids.Select(Window.EphemeralId));
    }

    private sealed class LeafView(string label) : IRender<LeafView>
    {
        public int Renders;
        public int Presses;
        public string Label = label;

        public IIntoElement Render(Window window, Context<LeafView> cx)
        {
            Renders++;
            return Div().Size(Px(50)).WithId("leaf-root").Role(Role.Group).AriaLabel(Label)
                .Child(Div().WithId("btn").Role(Role.Button).AriaLabel(Label + " button")
                    .OnA11yAction(AccessibleAction.Click, (_, _, _) => Presses++));
        }
    }

    [Fact]
    public void ReusedCachedViewsKeepTheirNodesWithoutRenderingAgain()
    {
        Entity<LeafView>? leaf = null;
        Entity<LeafView>? other = null;
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, vcx) =>
        {
            leaf ??= vcx.App.New(() => new LeafView("cached"));
            other ??= vcx.App.New(() => new LeafView("other"));
            return Div().WithId("outer").Role(Role.Group).AriaLabel("outer")
                .Child(leaf.Value.Cached(new StyleRefinement().Size(Px(50))))
                .Child(other.Value.Cached(new StyleRefinement().Size(Px(50))));
        });
        string tree = window.Window.DebugA11yTree();
        Assert.Contains("Button \"cached button\"", tree);
        int renders = cx.Update(app => leaf!.Value.Read(app).Renders);
        int nodes = window.Window.A11yNodes.Count;
        Assert.Equal(6, nodes);

        Notify(cx, window);
        Assert.Equal(renders, cx.Update(app => leaf!.Value.Read(app).Renders));
        Assert.Equal(nodes, window.Window.A11yNodes.Count);
        Assert.Equal(tree, window.Window.DebugA11yTree());
        Assert.Equal(["cached", "other"], ChildLabels(window, NodeLabeled(window, "outer")));
        // The reused nodes keep their action listeners.
        window.SimulateA11yAction(NodeLabeled(window, "cached button").Id, AccessibleAction.Click);
        Assert.Equal(1, cx.Update(app => leaf!.Value.Read(app).Presses));

        // Notifying one cached view re-renders it alone; its sibling is still reused.
        int otherRenders = cx.Update(app => other!.Value.Read(app).Renders);
        cx.Update(app => leaf!.Value.Update(app, (v, c) =>
        {
            v.Label = "changed";
            c.Notify();
        }));
        window.DrawIfDirty();
        Assert.Equal(nodes, window.Window.A11yNodes.Count);
        Assert.Equal(["changed", "other"], ChildLabels(window, NodeLabeled(window, "outer")));
        Assert.Equal(otherRenders, cx.Update(app => other!.Value.Read(app).Renders));
        Assert.Equal(["other button"], ChildLabels(window, NodeLabeled(window, "other")));
    }

    [Fact]
    public void ActivationRendersCachedViewsAgainSoTheirNodesExist()
    {
        Entity<LeafView>? leaf = null;
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, vcx) =>
        {
            leaf ??= vcx.App.New(() => new LeafView("cached"));
            return Div().Child(leaf.Value.Cached(new StyleRefinement().Size(Px(50))));
        }, activate: false);
        Notify(cx, window);
        // An unrelated redraw lands before the posted refresh runs.
        window.PlatformWindow.SimulateA11yActivation();
        window.Window.Draw();
        Assert.Contains(window.Window.A11yNodes.Values, n => n.Label == "cached button");
        Assert.Equal(2, cx.Update(app => leaf!.Value.Read(app).Renders));
    }

    [Fact]
    public void DeactivationStopsUpdatesAndReactivationSendsTheWholeTreeAgain()
    {
        string label = "a";
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div().WithId("b").Role(Role.Button).AriaLabel(label));
        window.SimulateA11yDeactivation();
        Assert.False(window.Window.IsA11yActive);
        Assert.Empty(window.Window.A11yNodes);
        int sent = window.PlatformWindow.A11yUpdates.Count;
        label = "b";
        Notify(cx, window);
        Assert.Equal(sent, window.PlatformWindow.A11yUpdates.Count);

        window.SimulateA11yActivation();
        TestA11yUpdate update = window.LastA11yUpdate!;
        Assert.True(update.IsFullTree);
        Assert.Equal(2, update.Nodes.Count);
        Assert.Equal("b", update.Nodes.Single(n => n.Role == Role.Button).Label);
    }

    [Fact]
    public void TitleChangesRelabelTheRoot()
    {
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, _) => Div());
        cx.Update(_ => window.Window.SetTitle("New title"));
        window.DrawIfDirty();
        Assert.Equal("New title", Assert.Single(window.LastA11yUpdate!.Nodes).Label);
    }

    [Fact]
    public void SteadyStateFramesAllocateNothingForTheTree()
    {
        static IIntoElement Tree() => Div().WithId("list").Role(Role.List).AriaLabel("list")
            .Child(Div().WithId("a").Role(Role.ListItem).AriaLabel("a"))
            .Child(Div().WithId("b").Role(Role.ListItem).AriaLabel("b")
                .Child(Div().WithId("c").Role(Role.Button).AriaLabel("c")))
            .Child(Elements.Text("t", "text"));

        long Measure(bool active)
        {
            (_, TestWindowHandle<FnView> window) = Open((_, _) => Tree(), activate: active);
            for (int i = 0; i < 20; i++)
            {
                window.Window.Refresh();
                window.Window.Draw();
            }
            long best = long.MaxValue;
            for (int i = 0; i < 10; i++)
            {
                window.Window.Refresh();
                long before = GC.GetAllocatedBytesForCurrentThread();
                window.Window.Draw();
                best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
            }
            Assert.Equal(active, window.Window.IsA11yActive);
            return best;
        }

        long inactive = Measure(active: false);
        long active = Measure(active: true);
        Assert.True(active <= inactive, $"A frame allocates {active} bytes with the tree and {inactive} without.");
    }

    // Port of window/a11y/debug.rs: `Window::debug_a11y_tree_json`, with per-node provenance.
    [Fact]
    public void TheDebugJsonDumpNamesNodesShortlyAndRecordsWhereEachCameFrom()
    {
        Entity<LeafView>? leaf = null;
        (TestAppContext cx, TestWindowHandle<FnView> window) = Open((_, vcx) =>
        {
            leaf ??= vcx.App.New(() => new LeafView("cached"));
            return Div().WithId("field").Role(Role.TextInput).AriaLabel("field").Size(Px(100))
                .A11ySyntheticChildren(builder => builder.PushChild(builder.SyntheticNodeId(0), Role.Label)!.Value = "run")
                .Child(Div().WithId("slider").Role(Role.Slider).AriaLabel("volume").AriaNumericValue(0.5).AriaMinNumericValue(0)
                    .AriaMaxNumericValue(1).AriaExpanded(false).OnA11yAction(AccessibleAction.Increment, (_, _, _) => { }))
                .Child(leaf.Value.Cached(new StyleRefinement().Size(Px(50))));
        }, activate: false);
        Assert.Null(window.Window.DebugA11yTreeJson());
        window.Window.SetTitle("Demo");
        window.SimulateA11yActivation();

        System.Text.Json.Nodes.JsonNode dump = System.Text.Json.Nodes.JsonNode.Parse(window.Window.DebugA11yTreeJson()!)!;
        System.Text.Json.Nodes.JsonObject nodes = dump["nodes"]!.AsObject();
        // Ephemeral ids in tree order (pre-order from the root): a, b, c, ...
        Assert.Equal(["a", "b", "c", "d", "e", "f"], nodes.Select(n => n.Key));
        Assert.Equal("a", dump["root"]!.GetValue<string>());
        // Nothing is focused: GPUI's focus and the active descendant are both absent.
        Assert.Null(dump["gpui_focus"]);
        Assert.Null(dump["active_descendant_focus"]);
        Assert.Equal(["b"], nodes["a"]!["children"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal("Window", nodes["a"]!["aria"]!["role"]!.GetValue<string>());
        Assert.Equal("Demo", nodes["a"]!["aria"]!["label"]!.GetValue<string>());
        Assert.Null(nodes["a"]!["element_id"]);

        System.Text.Json.Nodes.JsonNode field = nodes["b"]!;
        A11yNode fieldNode = window.Window.A11yNodes.Values.Single(n => n.Label == "field");
        Assert.Equal(fieldNode.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), field["accesskit_id"]!.GetValue<string>());
        Assert.Equal(["c", "d", "f"], field["children"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal("field", field["element_id"]!.GetValue<string>());
        Assert.Equal(typeof(FnView).FullName, field["view"]!.GetValue<string>());
        Assert.Contains("AccessibilityTests.cs:", field["source_location"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Null(field["synthetic"]);
        Assert.Equal("TextInput", field["aria"]!["role"]!.GetValue<string>());

        // The synthetic child (added after the element's own children, as in Rust) names the element that made it.
        System.Text.Json.Nodes.JsonNode run = nodes["f"]!;
        Assert.True(run["synthetic"]!.GetValue<bool>());
        Assert.Equal("field", run["element_id"]!.GetValue<string>());
        Assert.Equal("run", run["aria"]!["value"]!.GetValue<string>());

        System.Text.Json.Nodes.JsonNode slider = nodes["c"]!["aria"]!;
        Assert.Contains("Increment", slider["on_action"]!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.Equal(0.5, slider["numeric_value"]!.GetValue<double>());
        Assert.Equal(1, slider["max_numeric_value"]!.GetValue<double>());
        Assert.False(slider["expanded"]!.GetValue<bool>());

        // Nodes of a cached view name it, also when the view is reused without rendering.
        Assert.Equal(typeof(LeafView).FullName, nodes["d"]!["view"]!.GetValue<string>());
        Assert.Equal("leaf-root", nodes["d"]!["element_id"]!.GetValue<string>());
        Assert.Equal("btn", nodes["e"]!["element_id"]!.GetValue<string>());

        System.Text.Json.Nodes.JsonNode frame = dump["frame"]!;
        Assert.Equal(6, frame["node_count"]!.GetValue<int>());
        Assert.Equal("Demo", frame["window_title"]!.GetValue<string>());
        Assert.Equal(400, frame["viewport_size"]!["width"]!.GetValue<float>());
        Assert.Equal(300, frame["viewport_size"]!["height"]!.GetValue<float>());
        Assert.Equal(1, frame["scale_factor"]!.GetValue<float>());
        Assert.True(DateTimeOffset.TryParse(frame["rendered_at"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture, out _));
        long frameNumber = frame["frame_number"]!.GetValue<long>();

        int renders = cx.Update(app => leaf!.Value.Read(app).Renders);
        Notify(cx, window);
        Assert.Equal(renders, cx.Update(app => leaf!.Value.Read(app).Renders));
        dump = System.Text.Json.Nodes.JsonNode.Parse(window.Window.DebugA11yTreeJson()!)!;
        Assert.Equal(frameNumber + 1, dump["frame"]!["frame_number"]!.GetValue<long>());
        Assert.Equal(typeof(LeafView).FullName, dump["nodes"]!["e"]!["view"]!.GetValue<string>());
        Assert.Equal("btn", dump["nodes"]!["e"]!["element_id"]!.GetValue<string>());
    }
}
