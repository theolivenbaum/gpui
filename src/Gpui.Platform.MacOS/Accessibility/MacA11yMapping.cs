namespace Gpui.Platform.MacOS.Accessibility;

/// <summary>The NSAccessibility notifications the adapter posts.</summary>
internal enum MacNotification : byte
{
    FocusedUIElementChanged,
    ValueChanged,
    TitleChanged,
    SelectedChildrenChanged,
    RowExpanded,
    RowCollapsed,
    /// <summary>Posted on the window's content view, once per update.</summary>
    LayoutChanged,
    UIElementDestroyed,
}

/// <summary>A notification to post on <see cref="Node"/>'s element (the content view for the root).</summary>
internal readonly record struct MacPost(A11yNodeId Node, MacNotification Notification);

/// <summary>An element's <c>accessibilityValue</c>, before it becomes an <c>NSString</c> or <c>NSNumber</c>.</summary>
internal readonly record struct MacValue(string? Text, double? Number)
{
    public static MacValue None => default;

    public bool IsNone => Text is null && Number is null;
}

/// <summary>The NSAccessibility selectors <c>isAccessibilitySelectorAllowed:</c> answers for, beyond "yes".</summary>
internal enum MacSelector : byte
{
    PerformPress,
    PerformIncrement,
    PerformDecrement,
    PerformShowMenu,
    SetFocused,
    SetValue,
    SetExpanded,
}

/// <summary>
/// How GPUI's accessibility nodes map to NSAccessibility (after AccessKit's <c>accesskit_macos</c>): roles and
/// subroles, labels and values, the actions offered, frames in screen coordinates, and the notifications tree changes
/// post. Pure functions, tested on every OS.
/// </summary>
internal static class MacA11yMapping
{
    /// <summary>The <c>NSAccessibilityRole</c> string.</summary>
    public static string Role(Gpui.Role role) => role switch
    {
        Gpui.Role.Unknown => "AXUnknown",
        Gpui.Role.GenericContainer => "AXGroup",
        Gpui.Role.Window => "AXGroup",
        Gpui.Role.Application => "AXGroup",
        Gpui.Role.Document => "AXGroup",
        Gpui.Role.Group => "AXGroup",
        Gpui.Role.Pane => "AXGroup",
        Gpui.Role.Dialog => "AXGroup",
        Gpui.Role.AlertDialog => "AXGroup",
        Gpui.Role.Alert => "AXGroup",
        Gpui.Role.Status => "AXGroup",
        Gpui.Role.Tooltip => "AXGroup",
        Gpui.Role.Toolbar => "AXToolbar",
        Gpui.Role.Label => "AXStaticText",
        Gpui.Role.Paragraph => "AXStaticText",
        Gpui.Role.Heading => "AXHeading",
        Gpui.Role.Link => "AXLink",
        Gpui.Role.Image => "AXImage",
        Gpui.Role.Button => "AXButton",
        Gpui.Role.CheckBox => "AXCheckBox",
        Gpui.Role.Switch => "AXCheckBox",
        Gpui.Role.RadioButton => "AXRadioButton",
        Gpui.Role.RadioGroup => "AXRadioGroup",
        Gpui.Role.SpinButton => "AXIncrementor",
        Gpui.Role.Slider => "AXSlider",
        Gpui.Role.ProgressIndicator => "AXProgressIndicator",
        Gpui.Role.ScrollBar => "AXScrollBar",
        Gpui.Role.ScrollView => "AXScrollArea",
        Gpui.Role.TextInput => "AXTextField",
        Gpui.Role.MultilineTextInput => "AXTextArea",
        Gpui.Role.SearchInput => "AXTextField",
        Gpui.Role.PasswordInput => "AXTextField",
        Gpui.Role.ComboBox => "AXComboBox",
        Gpui.Role.List => "AXList",
        Gpui.Role.ListItem => "AXGroup",
        Gpui.Role.ListBox => "AXList",
        Gpui.Role.ListBoxOption => "AXStaticText",
        Gpui.Role.Tree => "AXOutline",
        Gpui.Role.TreeItem => "AXRow",
        Gpui.Role.Table => "AXTable",
        Gpui.Role.Grid => "AXTable",
        Gpui.Role.Row => "AXRow",
        Gpui.Role.Cell => "AXCell",
        Gpui.Role.ColumnHeader => "AXCell",
        Gpui.Role.RowHeader => "AXCell",
        Gpui.Role.TabList => "AXTabGroup",
        Gpui.Role.Tab => "AXRadioButton",
        Gpui.Role.TabPanel => "AXGroup",
        Gpui.Role.Menu => "AXMenu",
        Gpui.Role.MenuBar => "AXMenuBar",
        Gpui.Role.MenuItem => "AXMenuItem",
        Gpui.Role.MenuItemCheckBox => "AXMenuItem",
        Gpui.Role.MenuItemRadio => "AXMenuItem",
        Gpui.Role.Separator => "AXSplitter",
        Gpui.Role.Splitter => "AXSplitter",
        Gpui.Role.Canvas => "AXImage",
        Gpui.Role.Terminal => "AXTextArea",
    };

    /// <summary>The <c>NSAccessibilitySubrole</c> string, if the role has one.</summary>
    public static string? Subrole(Gpui.Role role) => role switch
    {
        Gpui.Role.Switch => "AXSwitch",
        Gpui.Role.SearchInput => "AXSearchField",
        Gpui.Role.PasswordInput => "AXSecureTextField",
        Gpui.Role.Tab => "AXTabButton",
        Gpui.Role.TreeItem => "AXOutlineRow",
        Gpui.Role.Row => "AXTableRow",
        Gpui.Role.Dialog => "AXApplicationDialog",
        Gpui.Role.AlertDialog => "AXApplicationAlertDialog",
        Gpui.Role.Alert => "AXApplicationAlert",
        Gpui.Role.Status => "AXApplicationStatus",
        Gpui.Role.Document => "AXDocument",
        Gpui.Role.Tooltip => "AXUserInterfaceTooltip",
        Gpui.Role.TabPanel => "AXTabPanel",
        Gpui.Role.Terminal => "AXTerminal",
        _ => null,
    };

    /// <summary>Whether the node is exposed at all: plain containers are skipped (their children are lifted).</summary>
    public static bool IsAccessibilityElement(A11yNode node) => node.Role != Gpui.Role.GenericContainer;

    /// <summary>
    /// <c>accessibilityLabel</c>: the name. Text roles have none: their text is their value, so VoiceOver doesn't read it
    /// twice.
    /// </summary>
    public static string? Label(A11yNode node) =>
        A11yMirror.IsTextRole(node.Role) && node.Label is null ? null : A11yMirror.Name(node) is { Length: > 0 } name ? name : null;

    /// <summary>
    /// <c>accessibilityValue</c>: check state as 0/1/2, selected tabs and radio buttons as 1/0, numbers, text, or nothing.
    /// </summary>
    public static MacValue Value(A11yNode node)
    {
        if (node.Toggled is { } toggled)
        {
            return new MacValue(null, toggled switch { Toggled.False => 0, Toggled.True => 1, Toggled.Mixed => 2 });
        }
        if (node.Role is Gpui.Role.Tab or Gpui.Role.RadioButton && node.Selected is { } selected)
        {
            return new MacValue(null, selected ? 1 : 0);
        }
        if (node.NumericValue is { } number && !A11yMirror.IsTextInput(node.Role))
        {
            return new MacValue(null, number);
        }
        if (A11yMirror.IsTextRole(node.Role))
        {
            return new MacValue(node.Value ?? node.Label ?? "", null);
        }
        if (node.Value is { } text)
        {
            return new MacValue(text, null);
        }
        return A11yMirror.IsTextInput(node.Role) ? new MacValue("", null) : MacValue.None;
    }

    /// <summary><c>NSAccessibilityOrientation</c>: unknown 0, vertical 1, horizontal 2.</summary>
    public static long OrientationValue(Orientation? orientation) => orientation switch
    {
        Orientation.Vertical => 1,
        Orientation.Horizontal => 2,
        null => 0,
    };

    public static bool IsSelectorAllowed(A11yNode node, MacSelector selector) => selector switch
    {
        MacSelector.PerformPress => node.SupportsAction(AccessibleAction.Click),
        MacSelector.PerformIncrement => node.SupportsAction(AccessibleAction.Increment),
        MacSelector.PerformDecrement => node.SupportsAction(AccessibleAction.Decrement),
        MacSelector.PerformShowMenu => node.SupportsAction(AccessibleAction.ShowContextMenu),
        MacSelector.SetFocused => node.SupportsAction(AccessibleAction.Focus),
        MacSelector.SetValue => node.SupportsAction(AccessibleAction.SetValue),
        MacSelector.SetExpanded => node.Expanded is not null
            && (node.SupportsAction(AccessibleAction.Expand) || node.SupportsAction(AccessibleAction.Collapse) || node.SupportsAction(AccessibleAction.Click)),
    };

    public static string SelectorName(MacSelector selector) => selector switch
    {
        MacSelector.PerformPress => "accessibilityPerformPress",
        MacSelector.PerformIncrement => "accessibilityPerformIncrement",
        MacSelector.PerformDecrement => "accessibilityPerformDecrement",
        MacSelector.PerformShowMenu => "accessibilityPerformShowMenu",
        MacSelector.SetFocused => "setAccessibilityFocused:",
        MacSelector.SetValue => "setAccessibilityValue:",
        MacSelector.SetExpanded => "setAccessibilityExpanded:",
    };

    /// <summary>The action <c>setAccessibilityExpanded:</c> sends: Expand/Collapse when the node handles it, else a click toggles it.</summary>
    public static AccessibleAction? ExpandAction(A11yNode node, bool expand)
    {
        if (node.Expanded == expand)
        {
            return null;
        }
        AccessibleAction direct = expand ? AccessibleAction.Expand : AccessibleAction.Collapse;
        return node.SupportsAction(direct) ? direct : node.SupportsAction(AccessibleAction.Click) ? AccessibleAction.Click : null;
    }

    /// <summary>
    /// A node's <c>accessibilityFrame</c>: its device-pixel rectangle (top-left origin, relative to the content view) in
    /// screen points with AppKit's bottom-left origin, given the content view's screen rectangle.
    /// </summary>
    public static (double X, double Y, double Width, double Height) ScreenFrame(A11yRect rect, double scale,
        (double X, double Y, double Width, double Height) contentOnScreen)
    {
        double width = rect.Width / scale, height = rect.Height / scale;
        double x = contentOnScreen.X + rect.X0 / scale;
        double y = contentOnScreen.Y + contentOnScreen.Height - rect.Y1 / scale;
        return (x, y, width, height);
    }

    /// <summary>A screen point (bottom-left origin, points) in device pixels relative to the content view's top-left corner.</summary>
    public static (double X, double Y) DevicePoint(double screenX, double screenY, double scale, (double X, double Y, double Width, double Height) contentOnScreen) =>
        ((screenX - contentOnScreen.X) * scale, (contentOnScreen.Y + contentOnScreen.Height - screenY) * scale);

    public static string NotificationName(MacNotification notification) => notification switch
    {
        MacNotification.FocusedUIElementChanged => "AXFocusedUIElementChanged",
        MacNotification.ValueChanged => "AXValueChanged",
        MacNotification.TitleChanged => "AXTitleChanged",
        MacNotification.SelectedChildrenChanged => "AXSelectedChildrenChanged",
        MacNotification.RowExpanded => "AXRowExpanded",
        MacNotification.RowCollapsed => "AXRowCollapsed",
        MacNotification.LayoutChanged => "AXLayoutChanged",
        MacNotification.UIElementDestroyed => "AXUIElementDestroyed",
    };

    /// <summary>
    /// The notifications a tree update's changes post (what <c>accesskit_macos</c>' <c>QueuedEvents</c> holds): destroyed
    /// elements, value and title changes, selection, row expansion, one layout change for structure and bounds, and focus
    /// last, only while the window is key.
    /// </summary>
    public static void PlanNotifications(A11yMirror mirror, IReadOnlyList<A11yChange> changes, bool windowFocused, List<MacPost> posts)
    {
        bool layout = false;
        A11yChange? focus = null;
        foreach (A11yChange change in changes)
        {
            if (change.Kind == A11yChangeKind.Removed)
            {
                posts.Add(new MacPost(change.Node, MacNotification.UIElementDestroyed));
                layout = true;
                continue;
            }
            if (!mirror.TryGetNode(change.Node, out A11yNode? node))
            {
                continue;
            }
            switch (change.Kind)
            {
                case A11yChangeKind.Focus:
                    focus = change;
                    break;
                case A11yChangeKind.Name when A11yMirror.IsTextRole(node.Role) && node.Label is null:
                case A11yChangeKind.Value or A11yChangeKind.NumericValue or A11yChangeKind.Toggled:
                    AddOnce(posts, new MacPost(node.Id, MacNotification.ValueChanged));
                    break;
                case A11yChangeKind.Selected when node.Role is Gpui.Role.Tab or Gpui.Role.RadioButton:
                    AddOnce(posts, new MacPost(node.Id, MacNotification.ValueChanged));
                    break;
                case A11yChangeKind.Name:
                    posts.Add(new MacPost(node.Id, MacNotification.TitleChanged));
                    break;
                case A11yChangeKind.SelectionChanged:
                    posts.Add(new MacPost(node.Id, MacNotification.SelectedChildrenChanged));
                    break;
                case A11yChangeKind.Expanded when node.Role == Gpui.Role.TreeItem && node.Expanded is { } expanded:
                    posts.Add(new MacPost(node.Id, expanded ? MacNotification.RowExpanded : MacNotification.RowCollapsed));
                    layout = true;
                    break;
                case A11yChangeKind.ChildAdded or A11yChangeKind.ChildRemoved or A11yChangeKind.ChildrenReordered or A11yChangeKind.Bounds
                    or A11yChangeKind.Shape:
                    layout = true;
                    break;
                default:
                    break;
            }
        }
        if (layout)
        {
            posts.Add(new MacPost(A11yNodeId.Root, MacNotification.LayoutChanged));
        }
        if (focus is { } moved && windowFocused)
        {
            posts.Add(new MacPost(moved.Node, MacNotification.FocusedUIElementChanged));
        }
    }

    private static void AddOnce(List<MacPost> posts, MacPost post)
    {
        if (!posts.Contains(post))
        {
            posts.Add(post);
        }
    }
}
