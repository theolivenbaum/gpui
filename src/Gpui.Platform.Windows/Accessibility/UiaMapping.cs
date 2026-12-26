namespace Gpui.Platform.Windows.Accessibility;

/// <summary>UI Automation constants (UIAutomationClient.h / UIAutomationCoreApi.h) the provider uses.</summary>
internal static class Uia
{
    // Control type ids.
    public const int ButtonControlTypeId = 50000, CheckBoxControlTypeId = 50002, ComboBoxControlTypeId = 50003, EditControlTypeId = 50004,
        HyperlinkControlTypeId = 50005, ImageControlTypeId = 50006, ListItemControlTypeId = 50007, ListControlTypeId = 50008,
        MenuControlTypeId = 50009, MenuBarControlTypeId = 50010, MenuItemControlTypeId = 50011, ProgressBarControlTypeId = 50012,
        RadioButtonControlTypeId = 50013, ScrollBarControlTypeId = 50014, SliderControlTypeId = 50015, SpinnerControlTypeId = 50016,
        StatusBarControlTypeId = 50017, TabControlTypeId = 50018, TabItemControlTypeId = 50019, TextControlTypeId = 50020,
        ToolBarControlTypeId = 50021, ToolTipControlTypeId = 50022, TreeControlTypeId = 50023, TreeItemControlTypeId = 50024,
        CustomControlTypeId = 50025, GroupControlTypeId = 50026, DataGridControlTypeId = 50028, DataItemControlTypeId = 50029,
        DocumentControlTypeId = 50030, WindowControlTypeId = 50032, PaneControlTypeId = 50033, HeaderItemControlTypeId = 50035,
        TableControlTypeId = 50036, SeparatorControlTypeId = 50038;

    // Pattern ids.
    public const int InvokePatternId = 10000, SelectionPatternId = 10001, ValuePatternId = 10002, RangeValuePatternId = 10003,
        ExpandCollapsePatternId = 10005, SelectionItemPatternId = 10010, TogglePatternId = 10015;

    // Property ids.
    public const int BoundingRectanglePropertyId = 30001, ControlTypePropertyId = 30003, LocalizedControlTypePropertyId = 30004,
        NamePropertyId = 30005, AcceleratorKeyPropertyId = 30006, HasKeyboardFocusPropertyId = 30008,
        IsKeyboardFocusablePropertyId = 30009, IsEnabledPropertyId = 30010, AutomationIdPropertyId = 30011,
        HelpTextPropertyId = 30013, IsControlElementPropertyId = 30016, IsContentElementPropertyId = 30017,
        IsPasswordPropertyId = 30019, IsOffscreenPropertyId = 30022, OrientationPropertyId = 30023, FrameworkIdPropertyId = 30024,
        ValueValuePropertyId = 30045, ValueIsReadOnlyPropertyId = 30046, RangeValueValuePropertyId = 30047,
        ExpandCollapseExpandCollapseStatePropertyId = 30070, SelectionItemIsSelectedPropertyId = 30079,
        ToggleToggleStatePropertyId = 30086, PositionInSetPropertyId = 30152, SizeOfSetPropertyId = 30153, LevelPropertyId = 30154,
        HeadingLevelPropertyId = 30173, IsDialogPropertyId = 30174;

    // Event ids.
    public const int AutomationFocusChangedEventId = 20005, SelectionItemElementSelectedEventId = 20012;

    // Heading levels (HeadingLevel1 is HeadingLevelNone + 1).
    public const int HeadingLevelNone = 80050;

    // StructureChangeType.
    public const int ChildAdded = 0, ChildRemoved = 1, ChildrenInvalidated = 2, ChildrenReordered = 5;

    // NavigateDirection.
    public const int NavigateParent = 0, NavigateNextSibling = 1, NavigatePreviousSibling = 2, NavigateFirstChild = 3, NavigateLastChild = 4;

    // ProviderOptions.
    public const int ProviderOptionsServerSideProvider = 0x1, ProviderOptionsUseComThreading = 0x20;

    // ToggleState / ExpandCollapseState / OrientationType.
    public const int ToggleStateOff = 0, ToggleStateOn = 1, ToggleStateIndeterminate = 2;
    public const int ExpandCollapseStateCollapsed = 0, ExpandCollapseStateExpanded = 1, ExpandCollapseStateLeafNode = 3;
    public const int OrientationNone = 0, OrientationHorizontal = 1, OrientationVertical = 2;

    /// <summary>The first element of a fragment's runtime id: "append to the host's id".</summary>
    public const int AppendRuntimeId = 3;

    /// <summary><c>WM_GETOBJECT</c>'s object id for UI Automation (<c>UiaRootObjectId</c>), and <c>OBJID_TITLEBAR</c>.</summary>
    public const int RootObjectId = -25, ObjIdTitlebar = -2;

    // HRESULTs.
    public const int E_NOINTERFACE = unchecked((int)0x80004002), E_INVALIDARG = unchecked((int)0x80070057);
    public const int UIA_E_ELEMENTNOTENABLED = unchecked((int)0x80040200), UIA_E_ELEMENTNOTAVAILABLE = unchecked((int)0x80040201),
        UIA_E_INVALIDOPERATION = unchecked((int)0x80131509);
}

/// <summary>The control patterns a node's provider offers.</summary>
[Flags]
internal enum UiaPatterns : byte
{
    None = 0,
    Invoke = 1 << 0,
    Toggle = 1 << 1,
    Value = 1 << 2,
    RangeValue = 1 << 3,
    ExpandCollapse = 1 << 4,
    SelectionItem = 1 << 5,
    Selection = 1 << 6,
}

/// <summary>A property value, before it becomes a <c>VARIANT</c>.</summary>
internal enum UiaValueKind : byte
{
    /// <summary><c>VT_EMPTY</c>: UI Automation uses its default.</summary>
    Empty,
    String,
    Int,
    Bool,
    Double,
}

internal readonly record struct UiaValue(UiaValueKind Kind, string? Text = null, int Int = 0, bool Bool = false, double Double = 0)
{
    public static UiaValue Empty => default;

    public static UiaValue Of(string? text) => text is null ? default : new(UiaValueKind.String, Text: text);

    public static UiaValue Of(int value) => new(UiaValueKind.Int, Int: value);

    public static UiaValue Of(bool value) => new(UiaValueKind.Bool, Bool: value);

    public static UiaValue Of(double value) => new(UiaValueKind.Double, Double: value);

    public override string ToString() => Kind switch
    {
        UiaValueKind.Empty => "empty",
        UiaValueKind.String => $"\"{Text}\"",
        UiaValueKind.Int => Int.ToString(System.Globalization.CultureInfo.InvariantCulture),
        UiaValueKind.Bool => Bool ? "true" : "false",
        UiaValueKind.Double => Double.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}

internal enum UiaEventKind : byte
{
    /// <summary><c>UiaRaiseAutomationEvent</c> with <see cref="UiaEvent.Id"/> as the event id.</summary>
    Automation,
    /// <summary><c>UiaRaiseAutomationPropertyChangedEvent</c> with <see cref="UiaEvent.Id"/> as the property id.</summary>
    Property,
    /// <summary><c>UiaRaiseStructureChangedEvent</c> with <see cref="UiaEvent.Id"/> as the StructureChangeType.</summary>
    Structure,
}

/// <summary>
/// One UI Automation event to raise on <see cref="Node"/>'s provider. Structure events carry the runtime id of
/// <see cref="RuntimeIdOf"/> (the removed child for ChildRemoved).
/// </summary>
internal readonly record struct UiaEvent(UiaEventKind Kind, A11yNodeId Node, int Id, UiaValue Value = default, A11yNodeId RuntimeIdOf = default);

/// <summary>What a <c>WM_GETOBJECT</c> asks for.</summary>
internal enum GetObjectTarget : byte
{
    /// <summary>UI Automation's root (<c>UiaRootObjectId</c>): answer with the window's fragment root.</summary>
    UiaRoot,
    /// <summary>The native titlebar of a window that draws its own (answer <c>E_NOINTERFACE</c>, Rust's <c>hidden_titlebar_getobject_result</c>).</summary>
    HiddenTitlebar,
    /// <summary>Anything else (MSAA clients, OBJID_CLIENT): left to <c>DefWindowProc</c>.</summary>
    Other,
}

/// <summary>
/// How GPUI's accessibility nodes map to UI Automation (after AccessKit's <c>accesskit_windows</c>): control types,
/// properties, patterns, navigation, coordinates and the events tree changes raise. Pure functions over an
/// <see cref="A11yMirror"/>, so they're tested on every OS.
/// </summary>
internal static class UiaMapping
{
    public static int ControlType(Role role) => role switch
    {
        Role.Unknown => Uia.CustomControlTypeId,
        Role.GenericContainer => Uia.GroupControlTypeId,
        Role.Window => Uia.WindowControlTypeId,
        Role.Application => Uia.PaneControlTypeId,
        Role.Document => Uia.DocumentControlTypeId,
        Role.Group => Uia.GroupControlTypeId,
        Role.Pane => Uia.PaneControlTypeId,
        Role.Dialog => Uia.PaneControlTypeId,
        Role.AlertDialog => Uia.PaneControlTypeId,
        Role.Alert => Uia.TextControlTypeId,
        Role.Status => Uia.StatusBarControlTypeId,
        Role.Tooltip => Uia.ToolTipControlTypeId,
        Role.Toolbar => Uia.ToolBarControlTypeId,
        Role.Label => Uia.TextControlTypeId,
        Role.Paragraph => Uia.TextControlTypeId,
        Role.Heading => Uia.TextControlTypeId,
        Role.Link => Uia.HyperlinkControlTypeId,
        Role.Image => Uia.ImageControlTypeId,
        Role.Button => Uia.ButtonControlTypeId,
        Role.CheckBox => Uia.CheckBoxControlTypeId,
        // A toggle switch is a button with the Toggle pattern (WinUI's ToggleSwitch, AccessKit's Switch).
        Role.Switch => Uia.ButtonControlTypeId,
        Role.RadioButton => Uia.RadioButtonControlTypeId,
        Role.RadioGroup => Uia.GroupControlTypeId,
        Role.SpinButton => Uia.SpinnerControlTypeId,
        Role.Slider => Uia.SliderControlTypeId,
        Role.ProgressIndicator => Uia.ProgressBarControlTypeId,
        Role.ScrollBar => Uia.ScrollBarControlTypeId,
        Role.ScrollView => Uia.PaneControlTypeId,
        Role.TextInput => Uia.EditControlTypeId,
        Role.MultilineTextInput => Uia.EditControlTypeId,
        Role.SearchInput => Uia.EditControlTypeId,
        Role.PasswordInput => Uia.EditControlTypeId,
        Role.ComboBox => Uia.ComboBoxControlTypeId,
        Role.List => Uia.ListControlTypeId,
        Role.ListItem => Uia.ListItemControlTypeId,
        Role.ListBox => Uia.ListControlTypeId,
        Role.ListBoxOption => Uia.ListItemControlTypeId,
        Role.Tree => Uia.TreeControlTypeId,
        Role.TreeItem => Uia.TreeItemControlTypeId,
        Role.Table => Uia.TableControlTypeId,
        Role.Grid => Uia.DataGridControlTypeId,
        Role.Row => Uia.DataItemControlTypeId,
        Role.Cell => Uia.DataItemControlTypeId,
        Role.ColumnHeader => Uia.HeaderItemControlTypeId,
        Role.RowHeader => Uia.HeaderItemControlTypeId,
        Role.TabList => Uia.TabControlTypeId,
        Role.Tab => Uia.TabItemControlTypeId,
        Role.TabPanel => Uia.PaneControlTypeId,
        Role.Menu => Uia.MenuControlTypeId,
        Role.MenuBar => Uia.MenuBarControlTypeId,
        Role.MenuItem => Uia.MenuItemControlTypeId,
        Role.MenuItemCheckBox => Uia.MenuItemControlTypeId,
        Role.MenuItemRadio => Uia.MenuItemControlTypeId,
        Role.Separator => Uia.SeparatorControlTypeId,
        Role.Splitter => Uia.PaneControlTypeId,
        Role.Canvas => Uia.ImageControlTypeId,
        Role.Terminal => Uia.DocumentControlTypeId,
    };

    /// <summary>A localized control type where UI Automation's default for the control type would mislead.</summary>
    public static string? LocalizedControlType(Role role) => role switch
    {
        Role.Switch => "switch",
        Role.Heading => "heading",
        Role.Dialog or Role.AlertDialog => "dialog",
        Role.Alert => "alert",
        Role.Terminal => "terminal",
        _ => null,
    };

    public static UiaPatterns Patterns(A11yNode node)
    {
        UiaPatterns patterns = UiaPatterns.None;
        bool selectionItem = A11yMirror.IsItemLike(node.Role) && node.Selected is not null;
        if (node.SupportsAction(AccessibleAction.Click) && node.Toggled is null && !selectionItem)
        {
            patterns |= UiaPatterns.Invoke;
        }
        if (node.Toggled is not null)
        {
            patterns |= UiaPatterns.Toggle;
        }
        if (A11yMirror.IsTextInput(node.Role) || (node.Value is not null && node.NumericValue is null && !A11yMirror.IsTextRole(node.Role)))
        {
            patterns |= UiaPatterns.Value;
        }
        if (node.NumericValue is not null && !A11yMirror.IsTextInput(node.Role))
        {
            patterns |= UiaPatterns.RangeValue;
        }
        if (node.Expanded is not null)
        {
            patterns |= UiaPatterns.ExpandCollapse;
        }
        if (selectionItem)
        {
            patterns |= UiaPatterns.SelectionItem;
        }
        if (A11yMirror.IsSelectionContainer(node.Role))
        {
            patterns |= UiaPatterns.Selection;
        }
        return patterns;
    }

    public static UiaPatterns PatternFromId(int patternId) => patternId switch
    {
        Uia.InvokePatternId => UiaPatterns.Invoke,
        Uia.TogglePatternId => UiaPatterns.Toggle,
        Uia.ValuePatternId => UiaPatterns.Value,
        Uia.RangeValuePatternId => UiaPatterns.RangeValue,
        Uia.ExpandCollapsePatternId => UiaPatterns.ExpandCollapse,
        Uia.SelectionItemPatternId => UiaPatterns.SelectionItem,
        Uia.SelectionPatternId => UiaPatterns.Selection,
        _ => UiaPatterns.None,
    };

    public static int ToggleState(Toggled? toggled) => toggled switch
    {
        Toggled.True => Uia.ToggleStateOn,
        Toggled.Mixed => Uia.ToggleStateIndeterminate,
        Toggled.False or null => Uia.ToggleStateOff,
    };

    public static int ExpandCollapseState(bool? expanded) => expanded switch
    {
        true => Uia.ExpandCollapseStateExpanded,
        false => Uia.ExpandCollapseStateCollapsed,
        null => Uia.ExpandCollapseStateLeafNode,
    };

    public static int OrientationType(Orientation? orientation) => orientation switch
    {
        Orientation.Horizontal => Uia.OrientationHorizontal,
        Orientation.Vertical => Uia.OrientationVertical,
        null => Uia.OrientationNone,
    };

    /// <summary>The Value pattern's text.</summary>
    public static string ValueText(A11yNode node) => node.Value ?? "";

    /// <summary>A text field without a SetValue action can't be typed into through UI Automation.</summary>
    public static bool IsValueReadOnly(A11yNode node) => !node.SupportsAction(AccessibleAction.SetValue) || node.Disabled;

    /// <summary>Whether the node is a control element (in UIA's control view): everything but plain containers.</summary>
    public static bool IsControlElement(A11yNode node) => node.Role is not (Role.GenericContainer or Role.Unknown);

    /// <summary>
    /// The value of a UIA property for <paramref name="node"/>, or <see cref="UiaValue.Empty"/> to let UI Automation
    /// use its default (or, for the root, the HWND host provider's value).
    /// </summary>
    public static UiaValue PropertyValue(A11yMirror mirror, A11yNode node, int propertyId, bool windowFocused) => propertyId switch
    {
        Uia.ControlTypePropertyId => UiaValue.Of(ControlType(node.Role)),
        Uia.LocalizedControlTypePropertyId => UiaValue.Of(LocalizedControlType(node.Role)),
        Uia.NamePropertyId => A11yMirror.Name(node) is { Length: > 0 } name ? UiaValue.Of(name) : UiaValue.Empty,
        Uia.AcceleratorKeyPropertyId => UiaValue.Of(node.KeyboardShortcut),
        Uia.HasKeyboardFocusPropertyId => UiaValue.Of(windowFocused && mirror.Focus == node.Id),
        Uia.IsKeyboardFocusablePropertyId => UiaValue.Of(node.SupportsAction(AccessibleAction.Focus)),
        Uia.IsEnabledPropertyId => UiaValue.Of(!node.Disabled),
        Uia.AutomationIdPropertyId => UiaValue.Of(node.AuthorId),
        // AccessKit falls back to the placeholder: UIA has no placeholder property.
        Uia.HelpTextPropertyId => UiaValue.Of(node.Description ?? node.Placeholder),
        Uia.IsControlElementPropertyId or Uia.IsContentElementPropertyId => UiaValue.Of(IsControlElement(node)),
        Uia.IsPasswordPropertyId => UiaValue.Of(node.Role == Role.PasswordInput),
        Uia.IsOffscreenPropertyId => UiaValue.Of(node.Bounds.Width <= 0 || node.Bounds.Height <= 0),
        Uia.OrientationPropertyId => node.Orientation is null ? UiaValue.Empty : UiaValue.Of(OrientationType(node.Orientation)),
        Uia.FrameworkIdPropertyId => UiaValue.Of("GPUI"),
        Uia.PositionInSetPropertyId => node.PositionInSet is { } position ? UiaValue.Of(position + 1) : UiaValue.Empty,
        Uia.SizeOfSetPropertyId => node.SizeOfSet is { } size ? UiaValue.Of(size) : UiaValue.Empty,
        Uia.LevelPropertyId => node.Level is { } level && node.Role != Role.Heading ? UiaValue.Of(level) : UiaValue.Empty,
        Uia.HeadingLevelPropertyId => node.Role == Role.Heading
            ? UiaValue.Of(Uia.HeadingLevelNone + Math.Clamp(node.Level ?? 0, 0, 9))
            : UiaValue.Empty,
        Uia.IsDialogPropertyId => UiaValue.Of(node.Role is Role.Dialog or Role.AlertDialog),
        _ => UiaValue.Empty,
    };

    /// <summary>The fragment's runtime id: <c>[UiaAppendRuntimeId, low 32 bits, high 32 bits]</c> of the node id.</summary>
    public static void RuntimeId(A11yNodeId id, Span<int> destination)
    {
        destination[0] = Uia.AppendRuntimeId;
        destination[1] = unchecked((int)(uint)id.Value);
        destination[2] = unchecked((int)(uint)(id.Value >> 32));
    }

    public const int RuntimeIdLength = 3;

    /// <summary>
    /// <c>IRawElementProviderFragment.Navigate</c>: the root has no parent (the HWND host provides it); siblings and
    /// children are the mirror's.
    /// </summary>
    public static A11yNode? Navigate(A11yMirror mirror, A11yNodeId id, int direction)
    {
        if (!mirror.TryGetNode(id, out A11yNode? node))
        {
            return null;
        }
        return direction switch
        {
            Uia.NavigateParent => id == A11yNodeId.Root ? null : mirror.Parent(id),
            Uia.NavigateNextSibling => id == A11yNodeId.Root ? null : mirror.Sibling(id, 1),
            Uia.NavigatePreviousSibling => id == A11yNodeId.Root ? null : mirror.Sibling(id, -1),
            Uia.NavigateFirstChild => mirror.Child(node, last: false),
            Uia.NavigateLastChild => mirror.Child(node, last: true),
            _ => null,
        };
    }

    /// <summary>Screen bounds in physical pixels: the node's content-area rectangle moved by the client area's screen origin.</summary>
    public static (double Left, double Top, double Width, double Height) ScreenRect(A11yRect rect, int clientOriginX, int clientOriginY) =>
        (rect.X0 + clientOriginX, rect.Y0 + clientOriginY, rect.Width, rect.Height);

    /// <summary>What a <c>WM_GETOBJECT</c>'s object id (its <c>lParam</c>, a DWORD that may arrive sign- or zero-extended) asks for.</summary>
    public static GetObjectTarget ClassifyGetObject(nint lParam, bool drawsOwnTitlebar)
    {
        int objectId = unchecked((int)(long)lParam);
        return objectId switch
        {
            Uia.RootObjectId => GetObjectTarget.UiaRoot,
            Uia.ObjIdTitlebar when drawsOwnTitlebar => GetObjectTarget.HiddenTitlebar,
            _ => GetObjectTarget.Other,
        };
    }

    /// <summary>
    /// The UI Automation events a tree update's changes raise (what <c>accesskit_windows</c>' <c>QueuedEvents</c> holds):
    /// property changes for what clients cache, structure changes for children, selection, and focus last. Focus is only
    /// reported while the window has keyboard focus.
    /// </summary>
    public static void PlanEvents(A11yMirror mirror, IReadOnlyList<A11yChange> changes, bool windowFocused, List<UiaEvent> events)
    {
        // Structure changes per parent: one added or one removed child is reported as such; anything more as invalidated.
        for (int i = 0; i < changes.Count; i++)
        {
            A11yChange change = changes[i];
            if (change.Kind is not (A11yChangeKind.ChildAdded or A11yChangeKind.ChildRemoved) || !FirstStructureChangeOf(changes, i))
            {
                continue;
            }
            int count = 0;
            A11yChange only = change;
            bool reordered = false;
            foreach (A11yChange other in changes)
            {
                if (other.Node != change.Node)
                {
                    continue;
                }
                if (other.Kind is A11yChangeKind.ChildAdded or A11yChangeKind.ChildRemoved)
                {
                    count++;
                }
                reordered |= other.Kind == A11yChangeKind.ChildrenReordered;
            }
            if (count == 1 && !reordered && only.Kind == A11yChangeKind.ChildAdded && mirror.TryGetNode(only.Other, out _))
            {
                events.Add(new UiaEvent(UiaEventKind.Structure, only.Other, Uia.ChildAdded, RuntimeIdOf: only.Other));
            }
            else if (count == 1 && !reordered && only.Kind == A11yChangeKind.ChildRemoved)
            {
                events.Add(new UiaEvent(UiaEventKind.Structure, change.Node, Uia.ChildRemoved, RuntimeIdOf: only.Other));
            }
            else
            {
                events.Add(new UiaEvent(UiaEventKind.Structure, change.Node, Uia.ChildrenInvalidated, RuntimeIdOf: change.Node));
            }
        }
        A11yChange? focus = null;
        foreach (A11yChange change in changes)
        {
            if (!mirror.TryGetNode(change.Node, out A11yNode? node))
            {
                continue;
            }
            UiaPatterns patterns = Patterns(node);
            switch (change.Kind)
            {
                case A11yChangeKind.Focus:
                    focus = change;
                    break;
                case A11yChangeKind.Name:
                    events.Add(Property(node, Uia.NamePropertyId, UiaValue.Of(A11yMirror.Name(node))));
                    break;
                case A11yChangeKind.Description:
                    events.Add(Property(node, Uia.HelpTextPropertyId, UiaValue.Of(node.Description ?? node.Placeholder ?? "")));
                    break;
                case A11yChangeKind.Value when (patterns & UiaPatterns.Value) != 0:
                    events.Add(Property(node, Uia.ValueValuePropertyId, UiaValue.Of(ValueText(node))));
                    break;
                case A11yChangeKind.Value when A11yMirror.IsTextRole(node.Role) && node.Label is null:
                    // A label's text is its name.
                    events.Add(Property(node, Uia.NamePropertyId, UiaValue.Of(A11yMirror.Name(node))));
                    break;
                case A11yChangeKind.NumericValue when node.NumericValue is { } value && (patterns & UiaPatterns.RangeValue) != 0:
                    events.Add(Property(node, Uia.RangeValueValuePropertyId, UiaValue.Of(value)));
                    break;
                case A11yChangeKind.Toggled when (patterns & UiaPatterns.Toggle) != 0:
                    events.Add(Property(node, Uia.ToggleToggleStatePropertyId, UiaValue.Of(ToggleState(node.Toggled))));
                    break;
                case A11yChangeKind.Expanded when (patterns & UiaPatterns.ExpandCollapse) != 0:
                    events.Add(Property(node, Uia.ExpandCollapseExpandCollapseStatePropertyId, UiaValue.Of(ExpandCollapseState(node.Expanded))));
                    break;
                case A11yChangeKind.Selected when (patterns & UiaPatterns.SelectionItem) != 0:
                    events.Add(Property(node, Uia.SelectionItemIsSelectedPropertyId, UiaValue.Of(node.Selected == true)));
                    if (node.Selected == true)
                    {
                        events.Add(new UiaEvent(UiaEventKind.Automation, node.Id, Uia.SelectionItemElementSelectedEventId));
                    }
                    break;
                case A11yChangeKind.Enabled:
                    events.Add(Property(node, Uia.IsEnabledPropertyId, UiaValue.Of(!node.Disabled)));
                    break;
                case A11yChangeKind.Shape:
                    events.Add(Property(node, Uia.ControlTypePropertyId, UiaValue.Of(ControlType(node.Role))));
                    break;
                case A11yChangeKind.ChildrenReordered when !HasMembershipChange(changes, node.Id):
                    events.Add(new UiaEvent(UiaEventKind.Structure, node.Id, Uia.ChildrenReordered, RuntimeIdOf: node.Id));
                    break;
                default:
                    break;
            }
        }
        if (focus is { } moved && windowFocused && mirror.TryGetNode(moved.Node, out _))
        {
            events.Add(new UiaEvent(UiaEventKind.Automation, moved.Node, Uia.AutomationFocusChangedEventId));
        }
    }

    private static bool HasMembershipChange(IReadOnlyList<A11yChange> changes, A11yNodeId parent)
    {
        foreach (A11yChange change in changes)
        {
            if (change.Node == parent && change.Kind is A11yChangeKind.ChildAdded or A11yChangeKind.ChildRemoved)
            {
                return true;
            }
        }
        return false;
    }

    private static bool FirstStructureChangeOf(IReadOnlyList<A11yChange> changes, int index)
    {
        A11yNodeId parent = changes[index].Node;
        for (int i = 0; i < index; i++)
        {
            if (changes[i].Node == parent && changes[i].Kind is A11yChangeKind.ChildAdded or A11yChangeKind.ChildRemoved)
            {
                return false;
            }
        }
        return true;
    }

    private static UiaEvent Property(A11yNode node, int propertyId, UiaValue value) => new(UiaEventKind.Property, node.Id, propertyId, value);
}
