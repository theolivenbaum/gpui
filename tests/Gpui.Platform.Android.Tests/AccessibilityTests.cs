using Gpui.Platform.Android.Accessibility;
using Gpui.Platform.Android.Rendering;

namespace Gpui.Platform.Android.Tests;

/// <summary>The accessibility node provider's logic: GPUI's tree as Android virtual views, actions and events.</summary>
public sealed class AccessibilityTests
{
    private sealed class A11yView : IRender<A11yView>
    {
        public int Clicks;
        public bool Checked;
        public bool Expanded;
        public string Text = "";
        public int ScrolledDown;
        public int ScrolledUp;
        public required FocusHandle NameFocus { get; init; }

        public IIntoElement Render(Window window, Context<A11yView> cx) =>
            Div().WithId("root").Flex().FlexCol().SizeFull()
                .Child(Div().WithId("title").Role(Role.Heading).AriaLevel(1).AriaValue("Settings").H(Px(40)))
                .Child(Div().WithId("ok").Role(Role.Button).AriaLabel("OK").H(Px(40)).AriaDescription("Saves")
                    .OnClick((_, _, _) => Clicks++))
                .Child(Div().WithId("wifi").Role(Role.CheckBox).AriaLabel("Wi-Fi").H(Px(40))
                    .AriaToggled(Checked ? Toggled.True : Toggled.False)
                    .OnClick((_, _, app) =>
                    {
                        Checked = !Checked;
                        app.Refresh();
                    }))
                .Child(Div().WithId("name").Role(Role.TextInput).AriaLabel("Name").AriaPlaceholder("Your name").AriaValue(Text).H(Px(40))
                    .TrackFocus(NameFocus)
                    .OnA11yAction(AccessibleAction.SetValue, (data, _, app) =>
                    {
                        Text = data?.Value ?? "";
                        app.Refresh();
                    }))
                .Child(Div().WithId("more").Role(Role.Button).AriaLabel("More").AriaExpanded(Expanded).H(Px(40))
                    .OnA11yAction(AccessibleAction.Expand, (_, _, app) =>
                    {
                        Expanded = true;
                        app.Refresh();
                    })
                    .OnA11yAction(AccessibleAction.Collapse, (_, _, app) =>
                    {
                        Expanded = false;
                        app.Refresh();
                    }))
                .Children(Expanded ? new IIntoElement[] { Div().WithId("details").Role(Role.Label).AriaValue("Details").H(Px(20)) } : [])
                // A plain container: its children are lifted into the list.
                .Child(Div().WithId("list").Role(Role.List).H(Px(200))
                    .OnA11yAction(AccessibleAction.ScrollDown, (_, _, _) => ScrolledDown++)
                    .OnA11yAction(AccessibleAction.ScrollUp, (_, _, _) => ScrolledUp++)
                    .Child(Div().WithId("wrap").Role(Role.GenericContainer).Children(Enumerable.Range(0, 3).Select(i =>
                        (IIntoElement)Div().WithId($"row{i}").Role(Role.ListItem).AriaLabel($"Row {i}").H(Px(40))))));
    }

    private readonly FakeHost _host = new() { ViewLocationOnScreen = (0, 100) };
    private readonly FakeSurfaces _surfaces = new();
    private readonly AndroidPlatform _platform;
    private readonly WindowHandle<A11yView> _handle;
    private A11yView? _view;
    private App? _app;

    public AccessibilityTests()
    {
        _platform = new AndroidPlatform(new Gpui.Testing.TestTextSystem(), _host, _surfaces, AndroidRendererKind.Software);
        Task<WindowHandle<A11yView>>? opening = null;
        ApplicationHandle.Launch(_platform, _ => { }, cx => opening = cx.OpenWindow(new WindowOptions { Titlebar = new TitlebarOptions("Demo") },
            (_, app) =>
            {
                _app = app;
                Entity<A11yView> view = app.New(() => new A11yView { NameFocus = app.FocusHandle() });
                _view = view.Read(app);
                return view;
            }));
        _host.Pump();
        _handle = opening!.Result;
        _platform.OnSurfaceCreated(42, 1080, 1920);
        Frame();
    }

    private void Frame()
    {
        for (int i = 0; i < 4; i++)
        {
            _host.VsyncRequested = false;
            _platform.OnVsync();
            _host.Pump();
        }
    }

    private AndroidA11yAdapter Adapter => _platform.Accessibility ?? throw new InvalidOperationException("no adapter");

    private AndroidA11yNodeInfo Info(int id)
    {
        var info = new AndroidA11yNodeInfo();
        Assert.True(Adapter.CreateNodeInfo(id, info));
        return info;
    }

    /// <summary>Activates the tree as a service's first query does, then draws the frame that sends it.</summary>
    private AndroidA11yNodeInfo Activate()
    {
        AndroidA11yNodeInfo first = Info(AndroidA11yAdapter.HostViewId);
        // The first answer has only the root: the window draws the full tree on the next frame.
        Assert.Empty(first.Children);
        Frame();
        return Info(AndroidA11yAdapter.HostViewId);
    }

    private int Find(string label)
    {
        foreach ((A11yNodeId id, A11yNode node) in Adapter.Mirror.Nodes)
        {
            if (A11yMirror.Name(node) == label)
            {
                return Adapter.VirtualId(id) ?? throw new InvalidOperationException(label);
            }
        }
        throw new InvalidOperationException($"no node named {label}");
    }

    [Fact]
    public void NothingIsBuiltUntilAServiceAsks()
    {
        Assert.False(Adapter.IsActive);
        _handle.Update(App(), (window, _) => Assert.False(window.IsA11yActive));
        Activate();
        Assert.True(Adapter.IsActive);
        _handle.Update(App(), (window, _) => Assert.True(window.IsA11yActive));
    }

    [Fact]
    public void TheFullTreeArrivesAsASubtreeChangeOnTheView()
    {
        Info(AndroidA11yAdapter.HostViewId);
        _host.A11yEvents.Clear();
        Frame();
        Assert.Contains(new AndroidA11yEvent(AndroidA11yEventType.WindowContentChanged, AndroidA11yAdapter.HostViewId, AndroidContentChange.Subtree), _host.A11yEvents);
    }

    [Fact]
    public void RolesTextAndStatesBecomeNodeInfo()
    {
        AndroidA11yNodeInfo root = Activate();
        // The heading, button, check box, text field, disclosure button and list; plain containers are lifted.
        Assert.False(_view!.Expanded);
        Assert.Equal(6, root.Children.Count);

        AndroidA11yNodeInfo heading = Info(Find("Settings"));
        Assert.Equal("android.widget.TextView", heading.ClassName);
        Assert.Equal("Settings", heading.Text);
        Assert.Null(heading.ContentDescription);
        Assert.True(heading.Heading);
        Assert.Equal(AndroidA11yAdapter.HostViewId, heading.ParentId);

        AndroidA11yNodeInfo ok = Info(Find("OK"));
        Assert.Equal("android.widget.Button", ok.ClassName);
        Assert.Equal("OK", ok.ContentDescription);
        Assert.Equal("Saves", ok.TooltipText);
        Assert.True(ok.Clickable);
        Assert.True(ok.Enabled);
        Assert.Contains(AndroidA11yAction.Click, ok.Actions);
        Assert.Contains(AndroidA11yAction.AccessibilityFocus, ok.Actions);
        // Bounds in screen pixels: density 2, the view 100 px down the screen.
        Assert.Equal(new AndroidRect(0, 100 + 80, 1080, 100 + 160), ok.BoundsInScreen);
        Assert.Equal(new AndroidRect(0, 80, 1080, 160), ok.BoundsInParent);
        Assert.True(ok.VisibleToUser);

        AndroidA11yNodeInfo wifi = Info(Find("Wi-Fi"));
        Assert.Equal("android.widget.CheckBox", wifi.ClassName);
        Assert.True(wifi.Checkable);
        Assert.False(wifi.Checked);

        AndroidA11yNodeInfo name = Info(Find("Name"));
        Assert.Equal("android.widget.EditText", name.ClassName);
        Assert.Null(name.Text);
        Assert.Equal("Name, Your name", name.HintText);
        Assert.True(name.Editable);
        Assert.Contains(AndroidA11yAction.SetText, name.Actions);

        AndroidA11yNodeInfo more = Info(Find("More"));
        Assert.Contains(AndroidA11yAction.Expand, more.Actions);
        Assert.DoesNotContain(AndroidA11yAction.Collapse, more.Actions);

        int listId = root.Children[^1];
        AndroidA11yNodeInfo list = Info(listId);
        Assert.Equal("android.widget.ListView", list.ClassName);
        Assert.Equal(new AndroidCollectionInfo(3, 1, false), list.CollectionInfo);
        Assert.True(list.Scrollable);
        Assert.Contains(AndroidA11yAction.ScrollForward, list.Actions);
        Assert.Contains(AndroidA11yAction.ScrollBackward, list.Actions);
        Assert.Equal(3, list.Children.Count);
        AndroidA11yNodeInfo row = Info(list.Children[1]);
        Assert.Equal(listId, row.ParentId);
        Assert.Equal(new AndroidCollectionItemInfo(1, 0, false), row.CollectionItemInfo);
    }

    [Fact]
    public void ActionsAreDeferredToTheForegroundAndChangesSendEvents()
    {
        Activate();
        int ok = Find("OK");
        Assert.True(Adapter.PerformAction(ok, AndroidA11yAction.Click));
        // Not inside the Java callback...
        Assert.Equal(0, _view!.Clicks);
        _host.Pump();
        // ...but in a looper message of its own.
        Assert.Equal(1, _view.Clicks);

        int wifi = Find("Wi-Fi");
        _host.A11yEvents.Clear();
        Assert.True(Adapter.PerformAction(wifi, AndroidA11yAction.Click));
        _host.Pump();
        Frame();
        Assert.True(Info(wifi).Checked);
        Assert.Contains(_host.A11yEvents, e => e.Type == AndroidA11yEventType.ViewClicked && e.VirtualId == wifi);
        Assert.Contains(_host.A11yEvents, e => e.Type == AndroidA11yEventType.WindowContentChanged && e.VirtualId == wifi
            && e.ContentChanges.HasFlag(AndroidContentChange.StateDescription));

        int name = Find("Name");
        _host.A11yEvents.Clear();
        Assert.True(Adapter.PerformAction(name, AndroidA11yAction.SetText, "Ada"));
        _host.Pump();
        Frame();
        Assert.Equal("Ada", _view.Text);
        Assert.Equal("Ada", Info(name).Text);
        Assert.Contains(_host.A11yEvents, e => e.Type == AndroidA11yEventType.ViewTextChanged && e.VirtualId == name && e.Text == "Ada");

        int more = Find("More");
        Assert.True(Adapter.PerformAction(more, AndroidA11yAction.Expand));
        _host.Pump();
        Frame();
        Assert.True(_view.Expanded);
        Assert.Contains(AndroidA11yAction.Collapse, Info(more).Actions);
        Assert.True(Adapter.PerformAction(more, AndroidA11yAction.Collapse));
        _host.Pump();
        Assert.False(_view.Expanded);

        int list = Info(AndroidA11yAdapter.HostViewId).Children[^1];
        Assert.True(Adapter.PerformAction(list, AndroidA11yAction.ScrollForward));
        Assert.True(Adapter.PerformAction(list, AndroidA11yAction.ScrollBackward));
        Assert.True(Adapter.PerformAction(list, AndroidA11yAction.ScrollDown));
        _host.Pump();
        Assert.Equal((2, 1), (_view.ScrolledDown, _view.ScrolledUp));

        // What a node doesn't offer is refused.
        Assert.False(Adapter.PerformAction(Find("Settings"), AndroidA11yAction.Click));
        Assert.False(Adapter.PerformAction(12345, AndroidA11yAction.Click));
    }

    [Fact]
    public void AccessibilityFocusBelongsToTheProvider()
    {
        Activate();
        int ok = Find("OK");
        int wifi = Find("Wi-Fi");
        _host.A11yEvents.Clear();
        Assert.True(Adapter.PerformAction(ok, AndroidA11yAction.AccessibilityFocus));
        Assert.True(Info(ok).AccessibilityFocused);
        Assert.Contains(AndroidA11yAction.ClearAccessibilityFocus, Info(ok).Actions);
        Assert.Equal(ok, Adapter.FindFocus(accessibility: true));
        Assert.True(Adapter.PerformAction(wifi, AndroidA11yAction.AccessibilityFocus));
        Assert.False(Info(ok).AccessibilityFocused);
        Assert.Equal(
            [AndroidA11yEventType.ViewAccessibilityFocused, AndroidA11yEventType.ViewAccessibilityFocusCleared, AndroidA11yEventType.ViewAccessibilityFocused],
            _host.A11yEvents.Select(e => e.Type));
        Assert.Equal("Wi-Fi", _host.A11yEvents[^1].ContentDescription);
        Assert.True(Adapter.PerformAction(wifi, AndroidA11yAction.ClearAccessibilityFocus));
        Assert.Null(Adapter.FindFocus(accessibility: true));
    }

    [Fact]
    public void ExploreByTouchHoversTheNodeUnderTheFinger()
    {
        Activate();
        int ok = Find("OK");
        int wifi = Find("Wi-Fi");
        _host.A11yEvents.Clear();
        // Physical pixels in the view: the button is at y 80..160, the check box at 160..240.
        Assert.True(Adapter.OnHover(exit: false, 100, 100));
        Assert.True(Adapter.OnHover(exit: false, 100, 120));
        Assert.True(Adapter.OnHover(exit: false, 100, 200));
        Assert.True(Adapter.OnHover(exit: true, 100, 200));
        Assert.Equal(
            [(AndroidA11yEventType.ViewHoverEnter, ok), (AndroidA11yEventType.ViewHoverEnter, wifi), (AndroidA11yEventType.ViewHoverExit, ok),
                (AndroidA11yEventType.ViewHoverExit, wifi)],
            _host.A11yEvents.Select(e => (e.Type, e.VirtualId)));
        Assert.Equal(AndroidA11yAdapter.HostViewId, Adapter.HitTest(100, 1900));
    }

    [Fact]
    public void InputFocusIsReportedAndRequested()
    {
        Activate();
        Assert.Null(Adapter.FindFocus(accessibility: false));
        // Only a node that tracks a focus handle offers input focus.
        Assert.DoesNotContain(AndroidA11yAction.Focus, Info(Find("OK")).Actions);
        int name = Find("Name");
        Assert.True(Info(name).Focusable);
        Assert.True(Adapter.PerformAction(name, AndroidA11yAction.Focus));
        _host.A11yEvents.Clear();
        _host.Pump();
        Frame();
        Assert.Equal(name, Adapter.FindFocus(accessibility: false));
        Assert.True(Info(name).Focused);
        Assert.Contains(AndroidA11yAction.ClearFocus, Info(name).Actions);
        Assert.Contains(_host.A11yEvents, e => e.Type == AndroidA11yEventType.ViewFocused && e.VirtualId == name);

        Assert.True(Adapter.PerformAction(name, AndroidA11yAction.ClearFocus));
        _host.Pump();
        Frame();
        Assert.Null(Adapter.FindFocus(accessibility: false));
    }

    [Fact]
    public void RemovedNodesLoseTheirIdsAndFocus()
    {
        _view!.Expanded = true;
        Activate();
        int details = Find("Details");
        Assert.True(Adapter.PerformAction(details, AndroidA11yAction.AccessibilityFocus));
        Assert.True(Adapter.PerformAction(Find("More"), AndroidA11yAction.Collapse));
        _host.Pump();
        Frame();
        Assert.Null(Adapter.AccessibilityFocus);
        Assert.False(Adapter.CreateNodeInfo(details, new AndroidA11yNodeInfo()));
    }

    private App App() => _app ?? throw new InvalidOperationException("The window wasn't built.");
}

/// <summary>The mapping's pure parts, on hand-built nodes.</summary>
public sealed class AccessibilityMappingTests
{
    private static A11yNode Node(ulong id, Role role, params ulong[] children)
    {
        var node = new A11yNode(new A11yNodeId(id), role) { Bounds = new A11yRect(0, 0, 10, 10) };
        foreach (ulong child in children)
        {
            node.PushChild(new A11yNodeId(child));
        }
        return node;
    }

    [Fact]
    public void EveryRoleHasAWidgetClass()
    {
        foreach (Role role in Enum.GetValues<Role>())
        {
            Assert.StartsWith("android.", AndroidA11yMapping.ClassName(role), StringComparison.Ordinal);
        }
        Assert.Equal("android.widget.SeekBar", AndroidA11yMapping.ClassName(Role.Slider));
        Assert.Equal("android.widget.Switch", AndroidA11yMapping.ClassName(Role.Switch));
    }

    [Fact]
    public void PasswordsAreMaskedAndMixedChecksDescribed()
    {
        A11yNode password = Node(1, Role.PasswordInput);
        password.Value = "hunter2";
        Assert.Equal("•••••••", AndroidA11yMapping.Texts(password).Text);

        A11yNode check = Node(2, Role.CheckBox);
        check.Toggled = Toggled.Mixed;
        Assert.Equal("partially checked", AndroidA11yMapping.StateDescription(check));

        A11yNode combo = Node(3, Role.Button);
        combo.Label = "Size";
        combo.Value = "Large";
        Assert.Equal(("Large", "Size", (string?)null), AndroidA11yMapping.Texts(combo));
    }

    [Fact]
    public void SlidersScrollByIncrementingAndTakeProgress()
    {
        A11yNode slider = Node(1, Role.Slider);
        slider.NumericValue = 30;
        slider.MinNumericValue = 0;
        slider.MaxNumericValue = 50;
        slider.AddAction(AccessibleAction.Increment);
        slider.AddAction(AccessibleAction.Decrement);
        slider.AddAction(AccessibleAction.SetValue);
        Assert.Equal(new AndroidRangeInfo(0, 50, 30), AndroidA11yMapping.Range(slider));
        var actions = new List<AndroidA11yAction>();
        AndroidA11yMapping.Actions(slider, focused: false, accessibilityFocused: false, actions);
        Assert.Contains(AndroidA11yAction.SetProgress, actions);
        Assert.DoesNotContain(AndroidA11yAction.SetText, actions);
        Assert.Equal(new A11yActionRequest(slider.Id, AccessibleAction.Increment), AndroidA11yMapping.Request(slider, AndroidA11yAction.ScrollForward, null, null));
        Assert.Equal(new A11yActionRequest(slider.Id, AccessibleAction.Decrement), AndroidA11yMapping.Request(slider, AndroidA11yAction.ScrollBackward, null, null));
        Assert.Equal(new A11yActionRequest(slider.Id, AccessibleAction.SetValue, new A11yActionData(NumericValue: 12)),
            AndroidA11yMapping.Request(slider, AndroidA11yAction.SetProgress, null, 12));
        Assert.Null(AndroidA11yMapping.Request(slider, AndroidA11yAction.SetProgress, null, null));
        slider.Disabled = true;
        Assert.Null(AndroidA11yMapping.Request(slider, AndroidA11yAction.ScrollForward, null, null));
    }

    [Fact]
    public void ScrollingContainersClipWhatTheyHide()
    {
        var mirror = new A11yMirror();
        A11yNode root = Node(0, Role.Window, 1, 4);
        A11yNode list = Node(1, Role.List, 2, 3);
        list.Bounds = new A11yRect(0, 100, 500, 300);
        A11yNode partly = Node(2, Role.ListItem);
        partly.Bounds = new A11yRect(0, 50, 500, 150);
        A11yNode hidden = Node(3, Role.ListItem);
        hidden.Bounds = new A11yRect(0, 0, 500, 50);
        // A plain group doesn't clip what overflows it.
        A11yNode group = Node(4, Role.Group, 5);
        group.Bounds = new A11yRect(0, 0, 10, 10);
        A11yNode overflowing = Node(5, Role.Button);
        overflowing.Bounds = new A11yRect(0, 0, 100, 100);
        mirror.Apply([root, list, partly, hidden, group, overflowing], [], A11yNodeId.Root, focusChanged: true, isFullTree: true);
        Assert.Equal(new A11yRect(0, 100, 500, 150), AndroidA11yMapping.Clip(mirror, partly));
        Assert.False(AndroidA11yMapping.IsVisible(AndroidA11yMapping.Clip(mirror, hidden), 1000, 1000));
        Assert.Equal(overflowing.Bounds, AndroidA11yMapping.Clip(mirror, overflowing));
    }

    [Fact]
    public void ManyStructureChangesBecomeOneSubtreeChangeOnTheView()
    {
        var mirror = new A11yMirror();
        A11yNode root = Node(0, Role.Window, 1);
        A11yNode list = Node(1, Role.List);
        mirror.Apply([root, list], [], A11yNodeId.Root, focusChanged: true, isFullTree: true);
        var ids = new Dictionary<A11yNodeId, int> { [A11yNodeId.Root] = AndroidA11yAdapter.HostViewId, [list.Id] = 7 };
        int? Id(A11yNodeId id) => ids.TryGetValue(id, out int v) ? v : 100 + (int)id.Value;

        var changes = new List<A11yChange>();
        A11yNode grown = Node(1, Role.List, 2);
        mirror.Apply([grown, Node(2, Role.ListItem)], [], A11yNodeId.Root, focusChanged: false, isFullTree: false, changes);
        var events = new List<AndroidA11yEvent>();
        AndroidA11yMapping.PlanEvents(mirror, changes, windowFocused: true, Id, events);
        Assert.Equal([new AndroidA11yEvent(AndroidA11yEventType.WindowContentChanged, 7, AndroidContentChange.Subtree, "android.widget.ListView")], events);

        events.Clear();
        AndroidA11yMapping.PlanEvents(mirror, changes, windowFocused: true, Id, events, maxStructureEvents: 0);
        Assert.Equal([new AndroidA11yEvent(AndroidA11yEventType.WindowContentChanged, AndroidA11yAdapter.HostViewId, AndroidContentChange.Subtree)], events);
    }
}
