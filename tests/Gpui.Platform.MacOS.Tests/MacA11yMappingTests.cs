using Gpui.Platform.MacOS.Accessibility;

namespace Gpui.Platform.MacOS.Tests;

/// <summary>The NSAccessibility adapter's pure parts: roles, labels and values, actions, frames and the notifications tree changes post.</summary>
public sealed class MacA11yMappingTests
{
    private static readonly A11yNodeId Root = A11yNodeId.Root;
    private static readonly A11yNodeId A = new(1), B = new(2), C = new(3);

    private static A11yNode Node(A11yNodeId id, Role role, params A11yNodeId[] children)
    {
        var node = new A11yNode(id, role) { Bounds = new A11yRect(0, 0, 10, 10) };
        foreach (A11yNodeId child in children)
        {
            node.PushChild(child);
        }
        return node;
    }

    private static A11yMirror Mirror(params A11yNode[] nodes)
    {
        var mirror = new A11yMirror();
        mirror.Apply(nodes, [], Root, focusChanged: true, isFullTree: true);
        return mirror;
    }

    private static List<MacPost> Posts(A11yMirror mirror, A11yNode[] nodes, A11yNodeId[]? removed = null, A11yNodeId? focus = null, bool windowFocused = true)
    {
        var changes = new List<A11yChange>();
        mirror.Apply(nodes, removed ?? [], focus ?? mirror.Focus, focus is not null, isFullTree: false, changes);
        var posts = new List<MacPost>();
        MacA11yMapping.PlanNotifications(mirror, changes, windowFocused, posts);
        return posts;
    }

    [Fact]
    public void EveryRoleHasAnAXRole()
    {
        foreach (Role role in Enum.GetValues<Role>())
        {
            Assert.StartsWith("AX", MacA11yMapping.Role(role), StringComparison.Ordinal);
        }
        Assert.Equal("AXButton", MacA11yMapping.Role(Role.Button));
        Assert.Equal(("AXCheckBox", "AXSwitch"), (MacA11yMapping.Role(Role.Switch), MacA11yMapping.Subrole(Role.Switch)));
        Assert.Equal(("AXTextField", "AXSecureTextField"), (MacA11yMapping.Role(Role.PasswordInput), MacA11yMapping.Subrole(Role.PasswordInput)));
        Assert.Equal(("AXRadioButton", "AXTabButton"), (MacA11yMapping.Role(Role.Tab), MacA11yMapping.Subrole(Role.Tab)));
        Assert.Equal(("AXRow", "AXOutlineRow"), (MacA11yMapping.Role(Role.TreeItem), MacA11yMapping.Subrole(Role.TreeItem)));
        Assert.Null(MacA11yMapping.Subrole(Role.Button));
        Assert.False(MacA11yMapping.IsAccessibilityElement(Node(A, Role.GenericContainer)));
    }

    [Fact]
    public void TextIsAValueAndControlsHaveLabels()
    {
        A11yNode label = Node(A, Role.Label);
        label.Value = "Hello";
        Assert.Null(MacA11yMapping.Label(label));
        Assert.Equal(new MacValue("Hello", null), MacA11yMapping.Value(label));

        A11yNode button = Node(A, Role.Button);
        button.Label = "OK";
        Assert.Equal("OK", MacA11yMapping.Label(button));
        Assert.True(MacA11yMapping.Value(button).IsNone);

        A11yNode check = Node(A, Role.CheckBox);
        check.Toggled = Toggled.Mixed;
        Assert.Equal(new MacValue(null, 2), MacA11yMapping.Value(check));

        A11yNode tab = Node(A, Role.Tab);
        tab.Selected = true;
        Assert.Equal(new MacValue(null, 1), MacA11yMapping.Value(tab));

        A11yNode slider = Node(A, Role.Slider);
        slider.NumericValue = 0.25;
        Assert.Equal(new MacValue(null, 0.25), MacA11yMapping.Value(slider));

        // An empty text field still has a (empty) value.
        Assert.Equal(new MacValue("", null), MacA11yMapping.Value(Node(A, Role.TextInput)));
        Assert.Equal(2, MacA11yMapping.OrientationValue(Orientation.Horizontal));
    }

    [Fact]
    public void OnlySupportedActionsAreOffered()
    {
        A11yNode stepper = Node(A, Role.SpinButton);
        stepper.AddAction(AccessibleAction.Increment);
        Assert.True(MacA11yMapping.IsSelectorAllowed(stepper, MacSelector.PerformIncrement));
        Assert.False(MacA11yMapping.IsSelectorAllowed(stepper, MacSelector.PerformDecrement));
        Assert.False(MacA11yMapping.IsSelectorAllowed(stepper, MacSelector.PerformPress));
        Assert.False(MacA11yMapping.IsSelectorAllowed(stepper, MacSelector.SetExpanded));

        A11yNode disclosure = Node(A, Role.TreeItem);
        disclosure.AddAction(AccessibleAction.Click);
        disclosure.Expanded = false;
        Assert.True(MacA11yMapping.IsSelectorAllowed(disclosure, MacSelector.SetExpanded));
        // It only clicks: expanding clicks it, and asking for the state it's in does nothing.
        Assert.Equal(AccessibleAction.Click, MacA11yMapping.ExpandAction(disclosure, expand: true));
        Assert.Null(MacA11yMapping.ExpandAction(disclosure, expand: false));
        disclosure.AddAction(AccessibleAction.Expand);
        Assert.Equal(AccessibleAction.Expand, MacA11yMapping.ExpandAction(disclosure, expand: true));
        Assert.Equal("setAccessibilityExpanded:", MacA11yMapping.SelectorName(MacSelector.SetExpanded));
    }

    [Fact]
    public void FramesAreFlippedIntoScreenPoints()
    {
        // A 400×300-point content view whose bottom-left corner is at (100, 50) on screen, at 2x.
        (double, double, double, double) content = (100, 50, 400, 300);
        var rect = new A11yRect(20, 40, 220, 140); // device pixels from the top-left: points (10, 20) to (110, 70)
        Assert.Equal((110.0, 280.0, 100.0, 50.0), MacA11yMapping.ScreenFrame(rect, 2, content));
        // The frame's top-left corner, back in device pixels.
        Assert.Equal((20.0, 40.0), MacA11yMapping.DevicePoint(110, 330, 2, content));
    }

    [Fact]
    public void ValueAndTitleChangesPostOnTheirElement()
    {
        A11yNode check = Node(A, Role.CheckBox);
        check.Toggled = Toggled.False;
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), check, Node(B, Role.Button));
        A11yNode checkedNow = Node(A, Role.CheckBox);
        checkedNow.Toggled = Toggled.True;
        A11yNode renamed = Node(B, Role.Button);
        renamed.Label = "Save";
        Assert.Equal([new(A, MacNotification.ValueChanged), new(B, MacNotification.TitleChanged)], Posts(mirror, [checkedNow, renamed]));
    }

    [Fact]
    public void StructureChangesPostOneLayoutChangeAndDestroyedElements()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A), Node(A, Role.List, B), Node(B, Role.ListItem));
        Assert.Equal([new(Root, MacNotification.LayoutChanged)], Posts(mirror, [Node(A, Role.List, B, C), Node(C, Role.ListItem)]));
        Assert.Equal([new(B, MacNotification.UIElementDestroyed), new(C, MacNotification.UIElementDestroyed), new(Root, MacNotification.LayoutChanged)],
            Posts(mirror, [Node(A, Role.List)], removed: [B, C]));
    }

    [Fact]
    public void SelectionAndRowsPostTheirNotifications()
    {
        A11yNode Row(A11yNodeId id, bool selected, bool expanded)
        {
            A11yNode row = Node(id, Role.TreeItem);
            row.Selected = selected;
            row.Expanded = expanded;
            return row;
        }
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A), Node(A, Role.Tree, B, C), Row(B, true, false), Row(C, false, false));
        Assert.Equal(
            [new(B, MacNotification.RowExpanded), new(A, MacNotification.SelectedChildrenChanged), new(Root, MacNotification.LayoutChanged)],
            Posts(mirror, [Row(B, false, true), Row(C, true, false)]));
    }

    [Fact]
    public void FocusIsPostedLastAndOnlyInTheKeyWindow()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.Button), Node(B, Role.Button));
        Assert.Equal([new MacPost(B, MacNotification.FocusedUIElementChanged)], Posts(mirror, [], focus: B));
        Assert.Empty(Posts(mirror, [], focus: A, windowFocused: false));
    }
}
