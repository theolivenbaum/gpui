namespace Gpui.Platform.Android.Accessibility;

/// <summary>
/// The <c>AccessibilityNodeInfo</c> actions the provider offers and performs, with Android's own ids: the standard
/// actions' bit values (<c>ACTION_CLICK</c> …) and, for the ones added later, the <c>android.R.id.accessibilityAction…</c>
/// ids of their <c>AccessibilityAction</c>s. The host passes the ids through unchanged.
/// </summary>
public enum AndroidA11yAction
{
    Focus = 0x1,
    ClearFocus = 0x2,
    Select = 0x4,
    Click = 0x10,
    LongClick = 0x20,
    AccessibilityFocus = 0x40,
    ClearAccessibilityFocus = 0x80,
    ScrollForward = 0x1000,
    ScrollBackward = 0x2000,
    Expand = 0x40000,
    Collapse = 0x80000,
    SetText = 0x200000,
    /// <summary><c>accessibilityActionShowOnScreen</c> (API 23).</summary>
    ShowOnScreen = 0x01020036,
    /// <summary><c>accessibilityActionScrollUp</c> (API 23).</summary>
    ScrollUp = 0x01020038,
    ScrollLeft = 0x01020039,
    ScrollDown = 0x0102003a,
    ScrollRight = 0x0102003b,
    /// <summary><c>accessibilityActionContextClick</c> (API 23).</summary>
    ContextClick = 0x0102003c,
    /// <summary><c>accessibilityActionSetProgress</c> (API 24).</summary>
    SetProgress = 0x0102003d,
    /// <summary><c>accessibilityActionShowTooltip</c> (API 28).</summary>
    ShowTooltip = 0x01020044,
    HideTooltip = 0x01020045,
}

/// <summary><c>AccessibilityEvent</c> types the adapter sends (<c>TYPE_…</c>).</summary>
public enum AndroidA11yEventType
{
    ViewClicked = 0x1,
    ViewSelected = 0x4,
    ViewFocused = 0x8,
    ViewTextChanged = 0x10,
    ViewHoverEnter = 0x80,
    ViewHoverExit = 0x100,
    WindowContentChanged = 0x800,
    ViewAccessibilityFocused = 0x8000,
    ViewAccessibilityFocusCleared = 0x10000,
}

/// <summary><c>AccessibilityEvent.CONTENT_CHANGE_TYPE_…</c> flags for <see cref="AndroidA11yEventType.WindowContentChanged"/>.</summary>
[Flags]
public enum AndroidContentChange
{
    Undefined = 0,
    Subtree = 0x1,
    Text = 0x2,
    ContentDescription = 0x4,
    /// <summary>API 30; older versions read it as <see cref="Undefined"/>.</summary>
    StateDescription = 0x40,
}

/// <summary>An event for the host to send (<c>ViewParent.requestSendAccessibilityEvent</c>), sourced at a virtual view.</summary>
/// <param name="VirtualId">The virtual view, or <see cref="AndroidA11yAdapter.HostViewId"/> for the GPUI view itself.</param>
public readonly record struct AndroidA11yEvent(AndroidA11yEventType Type, int VirtualId, AndroidContentChange ContentChanges = AndroidContentChange.Undefined,
    string? ClassName = null, string? Text = null, string? ContentDescription = null);

/// <summary><c>AccessibilityNodeInfo.CollectionInfo</c>.</summary>
public readonly record struct AndroidCollectionInfo(int RowCount, int ColumnCount, bool Hierarchical);

/// <summary><c>AccessibilityNodeInfo.CollectionItemInfo</c>.</summary>
public readonly record struct AndroidCollectionItemInfo(int RowIndex, int ColumnIndex, bool Heading);

/// <summary><c>AccessibilityNodeInfo.RangeInfo</c> (always <c>RANGE_TYPE_FLOAT</c>).</summary>
public readonly record struct AndroidRangeInfo(float Min, float Max, float Current);

/// <summary>A rectangle in physical pixels (<c>android.graphics.Rect</c>).</summary>
public readonly record struct AndroidRect(int Left, int Top, int Right, int Bottom)
{
    public bool IsEmpty => Right <= Left || Bottom <= Top;
}

/// <summary>
/// What <c>AccessibilityNodeProvider.createAccessibilityNodeInfo</c> answers for one virtual view, before the host copies it
/// into an <c>AccessibilityNodeInfo</c>. The adapter reuses one instance per query.
/// </summary>
public sealed class AndroidA11yNodeInfo
{
    public int VirtualId { get; internal set; }

    /// <summary>The parent virtual view (<see cref="AndroidA11yAdapter.HostViewId"/>: the GPUI view); unused for the host view.</summary>
    public int ParentId { get; internal set; }

    /// <summary>The children's virtual ids, in order.</summary>
    public List<int> Children { get; } = [];

    /// <summary>The Android widget class the node presents as (TalkBack names the role from it); null for the host view.</summary>
    public string? ClassName { get; internal set; }

    public string? Text { get; internal set; }

    public string? ContentDescription { get; internal set; }

    /// <summary><c>setHintText</c> (API 26).</summary>
    public string? HintText { get; internal set; }

    /// <summary><c>setTooltipText</c> (API 28): the node's description.</summary>
    public string? TooltipText { get; internal set; }

    /// <summary><c>setStateDescription</c> (API 30).</summary>
    public string? StateDescription { get; internal set; }

    /// <summary><c>setViewIdResourceName</c>: the author id, which UI tests find nodes by.</summary>
    public string? ViewIdResourceName { get; internal set; }

    public AndroidRect BoundsInScreen { get; internal set; }

    public AndroidRect BoundsInParent { get; internal set; }

    public bool Enabled { get; internal set; }

    public bool Focusable { get; internal set; }

    public bool Focused { get; internal set; }

    public bool AccessibilityFocused { get; internal set; }

    public bool Checkable { get; internal set; }

    public bool Checked { get; internal set; }

    public bool Selected { get; internal set; }

    public bool Clickable { get; internal set; }

    public bool LongClickable { get; internal set; }

    public bool Editable { get; internal set; }

    public bool Password { get; internal set; }

    public bool MultiLine { get; internal set; }

    public bool Scrollable { get; internal set; }

    /// <summary><c>setHeading</c> (API 28).</summary>
    public bool Heading { get; internal set; }

    public bool VisibleToUser { get; internal set; }

    public AndroidCollectionInfo? CollectionInfo { get; internal set; }

    public AndroidCollectionItemInfo? CollectionItemInfo { get; internal set; }

    public AndroidRangeInfo? RangeInfo { get; internal set; }

    /// <summary>The actions offered, as Android ids.</summary>
    public List<AndroidA11yAction> Actions { get; } = [];

    internal void Reset(int virtualId)
    {
        VirtualId = virtualId;
        ParentId = AndroidA11yAdapter.HostViewId;
        Children.Clear();
        Actions.Clear();
        ClassName = Text = ContentDescription = HintText = TooltipText = StateDescription = ViewIdResourceName = null;
        BoundsInScreen = BoundsInParent = default;
        Enabled = true;
        Focusable = Focused = AccessibilityFocused = Checkable = Checked = Selected = Clickable = LongClickable = false;
        Editable = Password = MultiLine = Scrollable = Heading = VisibleToUser = false;
        CollectionInfo = null;
        CollectionItemInfo = null;
        RangeInfo = null;
    }
}

/// <summary>
/// How GPUI's accessibility nodes map to Android's <c>AccessibilityNodeInfo</c> (after Chromium's
/// <c>BrowserAccessibilityAndroid</c>, the reference for a non-View tree on Android): widget class names, text and content
/// descriptions, states, actions, collection and range info, and the events tree changes send. Pure functions, tested
/// on every OS.
/// </summary>
public static class AndroidA11yMapping
{
    /// <summary>The Android widget class a role presents as; TalkBack and UI tests read the role from it.</summary>
    public static string ClassName(Role role) => role switch
    {
        Role.Unknown => "android.view.View",
        Role.GenericContainer => "android.view.ViewGroup",
        Role.Window => "android.view.ViewGroup",
        Role.Application => "android.view.ViewGroup",
        Role.Document => "android.view.ViewGroup",
        Role.Group => "android.view.ViewGroup",
        Role.Pane => "android.view.ViewGroup",
        Role.Dialog => "android.app.Dialog",
        Role.AlertDialog => "android.app.AlertDialog",
        Role.Alert => "android.view.View",
        Role.Status => "android.view.View",
        Role.Tooltip => "android.view.View",
        Role.Toolbar => "android.view.ViewGroup",
        Role.Label => "android.widget.TextView",
        Role.Paragraph => "android.widget.TextView",
        Role.Heading => "android.widget.TextView",
        Role.Link => "android.widget.TextView",
        Role.Image => "android.widget.ImageView",
        Role.Button => "android.widget.Button",
        Role.CheckBox => "android.widget.CheckBox",
        Role.Switch => "android.widget.Switch",
        Role.RadioButton => "android.widget.RadioButton",
        Role.RadioGroup => "android.widget.RadioGroup",
        Role.SpinButton => "android.widget.NumberPicker",
        Role.Slider => "android.widget.SeekBar",
        Role.ProgressIndicator => "android.widget.ProgressBar",
        Role.ScrollBar => "android.view.View",
        Role.ScrollView => "android.widget.ScrollView",
        Role.TextInput => "android.widget.EditText",
        Role.MultilineTextInput => "android.widget.EditText",
        Role.SearchInput => "android.widget.EditText",
        Role.PasswordInput => "android.widget.EditText",
        Role.ComboBox => "android.widget.Spinner",
        Role.List => "android.widget.ListView",
        Role.ListItem => "android.view.View",
        Role.ListBox => "android.widget.ListView",
        Role.ListBoxOption => "android.view.View",
        Role.Tree => "android.widget.ListView",
        Role.TreeItem => "android.view.View",
        Role.Table => "android.widget.GridView",
        Role.Grid => "android.widget.GridView",
        Role.Row => "android.view.ViewGroup",
        Role.Cell => "android.view.View",
        Role.ColumnHeader => "android.view.View",
        Role.RowHeader => "android.view.View",
        Role.TabList => "android.widget.TabWidget",
        Role.Tab => "android.view.View",
        Role.TabPanel => "android.view.ViewGroup",
        Role.Menu => "android.widget.ListView",
        Role.MenuBar => "android.view.ViewGroup",
        Role.MenuItem => "android.view.MenuItem",
        Role.MenuItemCheckBox => "android.widget.CheckBox",
        Role.MenuItemRadio => "android.widget.RadioButton",
        Role.Separator => "android.view.View",
        Role.Splitter => "android.view.View",
        Role.Canvas => "android.widget.ImageView",
        Role.Terminal => "android.widget.EditText",
    };

    /// <summary>Whether the node is a virtual view: plain containers are skipped and their children lifted, as on macOS.</summary>
    public static bool IsExposed(A11yNode node) => node.Role != Role.GenericContainer;

    /// <summary>Roles that list items (<c>CollectionInfo</c>).</summary>
    public static bool IsCollection(Role role) =>
        role is Role.List or Role.ListBox or Role.Tree or Role.Table or Role.Grid or Role.TabList or Role.RadioGroup or Role.Menu or Role.MenuBar;

    /// <summary>
    /// The node's text, content description, hint and state description, as TalkBack reads them: text roles and text
    /// fields carry text (a password's masked), other nodes their name as a content description; a text field's label
    /// and placeholder are its hint.
    /// </summary>
    public static (string? Text, string? ContentDescription, string? Hint) Texts(A11yNode node)
    {
        string name = A11yMirror.Name(node);
        if (A11yMirror.IsTextRole(node.Role))
        {
            string text = node.Value ?? node.Label ?? "";
            return (text.Length > 0 ? text : null, node.Label is { Length: > 0 } label && node.Value is not null && label != node.Value ? label : null, null);
        }
        if (A11yMirror.IsTextInput(node.Role) || node.Role == Role.Terminal)
        {
            string value = node.Value ?? "";
            if (node.Role == Role.PasswordInput)
            {
                value = new string('•', value.Length);
            }
            string? hint = (node.Label is { Length: > 0 } l, node.Placeholder is { Length: > 0 } p) switch
            {
                (true, true) => $"{node.Label}, {node.Placeholder}",
                (true, false) => node.Label,
                (false, true) => node.Placeholder,
                (false, false) => null,
            };
            return (value.Length > 0 ? value : null, null, hint);
        }
        string? description = name.Length > 0 ? name : null;
        // A value the role doesn't carry as a range or a check state (a combo box's choice, a button's value) is text.
        string? valueText = node.Value is { Length: > 0 } v && node.NumericValue is null && v != name ? v : null;
        return (valueText, description, null);
    }

    /// <summary>A state TalkBack has no flag for (API 30's <c>stateDescription</c>): a mixed check box.</summary>
    public static string? StateDescription(A11yNode node) => node.Toggled == Toggled.Mixed ? "partially checked" : null;

    /// <summary>Range info for sliders, progress bars, spin buttons and scroll bars with a numeric value.</summary>
    public static AndroidRangeInfo? Range(A11yNode node)
    {
        if (node.NumericValue is not { } value || A11yMirror.IsTextInput(node.Role))
        {
            return null;
        }
        double min = node.MinNumericValue ?? Math.Min(0, value);
        double max = node.MaxNumericValue ?? Math.Max(node.Role == Role.ProgressIndicator ? 1 : 100, value);
        return new AndroidRangeInfo((float)min, (float)max, (float)value);
    }

    /// <summary>Collection info for lists, grids and tab lists: their row and column counts, else the items' count.</summary>
    public static AndroidCollectionInfo? Collection(A11yMirror mirror, A11yNode node, List<A11yNode> scratch)
    {
        if (!IsCollection(node.Role))
        {
            return null;
        }
        bool horizontal = node.Role is Role.TabList or Role.MenuBar || node.Orientation == Orientation.Horizontal;
        int rows = node.RowCount ?? -1;
        int columns = node.ColumnCount ?? -1;
        if (rows < 0 || columns < 0)
        {
            scratch.Clear();
            mirror.Items(node, scratch);
            int count = node.Role is Role.Table or Role.Grid ? node.Children.Count : scratch.Count;
            (rows, columns) = horizontal ? (rows < 0 ? 1 : rows, columns < 0 ? count : columns) : (rows < 0 ? count : rows, columns < 0 ? 1 : columns);
        }
        return new AndroidCollectionInfo(rows, columns, node.Role == Role.Tree);
    }

    /// <summary>An item's place in its collection: its row and column indices, else its position in the set.</summary>
    public static AndroidCollectionItemInfo? CollectionItem(A11yMirror mirror, A11yNode node)
    {
        bool header = node.Role is Role.ColumnHeader or Role.RowHeader;
        if (node.RowIndex is not null || node.ColumnIndex is not null)
        {
            return new AndroidCollectionItemInfo(node.RowIndex ?? 0, node.ColumnIndex ?? 0, header);
        }
        if (!A11yMirror.IsItemLike(node.Role) && node.Role != Role.Row)
        {
            return null;
        }
        int index = node.PositionInSet ?? -1;
        A11yNode? parent = mirror.Parent(node.Id);
        if (index < 0 && parent is not null)
        {
            index = mirror.IndexInParent(node.Id);
        }
        if (index < 0)
        {
            return null;
        }
        bool horizontal = parent is not null && (parent.Role is Role.TabList or Role.MenuBar || parent.Orientation == Orientation.Horizontal);
        return horizontal ? new AndroidCollectionItemInfo(0, index, header) : new AndroidCollectionItemInfo(index, 0, header);
    }

    /// <summary>Whether assistive technology can scroll the node (a scroll view, or a node with a scroll action).</summary>
    public static bool IsScrollable(A11yNode node) =>
        node.Role == Role.ScrollView || node.SupportsAction(AccessibleAction.ScrollUp) || node.SupportsAction(AccessibleAction.ScrollDown)
        || node.SupportsAction(AccessibleAction.ScrollLeft) || node.SupportsAction(AccessibleAction.ScrollRight);

    /// <summary>
    /// The actions a node offers: click, long press (context menu), input focus, text, progress, expansion, scrolling
    /// (forward/backward as the vertical or else horizontal direction, or a slider's increment/decrement), tooltips and
    /// showing it on screen; accessibility focus is the provider's own.
    /// </summary>
    public static void Actions(A11yNode node, bool focused, bool accessibilityFocused, List<AndroidA11yAction> actions)
    {
        actions.Add(accessibilityFocused ? AndroidA11yAction.ClearAccessibilityFocus : AndroidA11yAction.AccessibilityFocus);
        if (node.Disabled)
        {
            return;
        }
        if (node.SupportsAction(AccessibleAction.Click))
        {
            actions.Add(AndroidA11yAction.Click);
        }
        if (node.SupportsAction(AccessibleAction.ShowContextMenu))
        {
            actions.Add(AndroidA11yAction.LongClick);
            actions.Add(AndroidA11yAction.ContextClick);
        }
        if (node.SupportsAction(AccessibleAction.Focus))
        {
            actions.Add(focused ? AndroidA11yAction.ClearFocus : AndroidA11yAction.Focus);
        }
        if (node.SupportsAction(AccessibleAction.SetValue))
        {
            if (Range(node) is not null)
            {
                actions.Add(AndroidA11yAction.SetProgress);
            }
            else
            {
                actions.Add(AndroidA11yAction.SetText);
            }
        }
        if (node.Expanded is { } expanded && ExpandAction(node, !expanded) is not null)
        {
            actions.Add(expanded ? AndroidA11yAction.Collapse : AndroidA11yAction.Expand);
        }
        if (ScrollTarget(node, forward: true) is not null)
        {
            actions.Add(AndroidA11yAction.ScrollForward);
        }
        if (ScrollTarget(node, forward: false) is not null)
        {
            actions.Add(AndroidA11yAction.ScrollBackward);
        }
        Add(node, AccessibleAction.ScrollUp, AndroidA11yAction.ScrollUp, actions);
        Add(node, AccessibleAction.ScrollDown, AndroidA11yAction.ScrollDown, actions);
        Add(node, AccessibleAction.ScrollLeft, AndroidA11yAction.ScrollLeft, actions);
        Add(node, AccessibleAction.ScrollRight, AndroidA11yAction.ScrollRight, actions);
        Add(node, AccessibleAction.ScrollIntoView, AndroidA11yAction.ShowOnScreen, actions);
        Add(node, AccessibleAction.ShowTooltip, AndroidA11yAction.ShowTooltip, actions);
        Add(node, AccessibleAction.HideTooltip, AndroidA11yAction.HideTooltip, actions);
    }

    private static void Add(A11yNode node, AccessibleAction gpui, AndroidA11yAction android, List<AndroidA11yAction> actions)
    {
        if (node.SupportsAction(gpui))
        {
            actions.Add(android);
        }
    }

    /// <summary>The action expanding or collapsing sends: Expand/Collapse when the node handles it, else a click toggles it (as on macOS).</summary>
    public static AccessibleAction? ExpandAction(A11yNode node, bool expand)
    {
        if (node.Expanded == expand)
        {
            return null;
        }
        AccessibleAction direct = expand ? AccessibleAction.Expand : AccessibleAction.Collapse;
        return node.SupportsAction(direct) ? direct : node.SupportsAction(AccessibleAction.Click) ? AccessibleAction.Click : null;
    }

    /// <summary>What <c>ACTION_SCROLL_FORWARD</c>/<c>BACKWARD</c> do: increment/decrement a range, else scroll down/up, else right/left.</summary>
    public static AccessibleAction? ScrollTarget(A11yNode node, bool forward)
    {
        ReadOnlySpan<AccessibleAction> order = forward
            ? [AccessibleAction.Increment, AccessibleAction.ScrollDown, AccessibleAction.ScrollRight]
            : [AccessibleAction.Decrement, AccessibleAction.ScrollUp, AccessibleAction.ScrollLeft];
        foreach (AccessibleAction action in order)
        {
            if (node.SupportsAction(action))
            {
                return action;
            }
        }
        return null;
    }

    /// <summary>
    /// The GPUI request an Android action asks for on <paramref name="node"/>, or null if the node doesn't offer it.
    /// <paramref name="text"/> is <c>ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE</c>, <paramref name="progress"/>
    /// <c>ACTION_ARGUMENT_PROGRESS_VALUE</c>. Accessibility focus is not a GPUI action (the adapter keeps it).
    /// </summary>
    public static A11yActionRequest? Request(A11yNode node, AndroidA11yAction action, string? text, float? progress)
    {
        if (node.Disabled)
        {
            return null;
        }
        AccessibleAction? gpui = action switch
        {
            AndroidA11yAction.Click => AccessibleAction.Click,
            AndroidA11yAction.LongClick or AndroidA11yAction.ContextClick => AccessibleAction.ShowContextMenu,
            AndroidA11yAction.Focus => AccessibleAction.Focus,
            AndroidA11yAction.ClearFocus => AccessibleAction.Blur,
            AndroidA11yAction.SetText or AndroidA11yAction.SetProgress => AccessibleAction.SetValue,
            AndroidA11yAction.Expand => ExpandAction(node, expand: true),
            AndroidA11yAction.Collapse => ExpandAction(node, expand: false),
            AndroidA11yAction.ScrollForward => ScrollTarget(node, forward: true),
            AndroidA11yAction.ScrollBackward => ScrollTarget(node, forward: false),
            AndroidA11yAction.ScrollUp => AccessibleAction.ScrollUp,
            AndroidA11yAction.ScrollDown => AccessibleAction.ScrollDown,
            AndroidA11yAction.ScrollLeft => AccessibleAction.ScrollLeft,
            AndroidA11yAction.ScrollRight => AccessibleAction.ScrollRight,
            AndroidA11yAction.ShowOnScreen => AccessibleAction.ScrollIntoView,
            AndroidA11yAction.ShowTooltip => AccessibleAction.ShowTooltip,
            AndroidA11yAction.HideTooltip => AccessibleAction.HideTooltip,
            AndroidA11yAction.Select or AndroidA11yAction.AccessibilityFocus or AndroidA11yAction.ClearAccessibilityFocus => null,
            _ => null,
        };
        if (gpui is not { } requested)
        {
            return null;
        }
        // Blur is built in (it clears the window's focus); everything else must be offered.
        if (requested != AccessibleAction.Blur && !node.SupportsAction(requested))
        {
            return null;
        }
        A11yActionData? data = action switch
        {
            AndroidA11yAction.SetText => new A11yActionData(Value: text ?? ""),
            AndroidA11yAction.SetProgress when progress is { } p => new A11yActionData(NumericValue: p),
            AndroidA11yAction.SetProgress => null,
            _ => null,
        };
        if (action == AndroidA11yAction.SetProgress && data is null)
        {
            return null;
        }
        return new A11yActionRequest(node.Id, requested, data);
    }

    /// <summary>
    /// The events a tree update's changes send (as Chromium's <c>WebContentsAccessibilityImpl</c> does): input focus as
    /// <c>TYPE_VIEW_FOCUSED</c> (only while the activity has the focus), a newly selected item as
    /// <c>TYPE_VIEW_SELECTED</c>, text as <c>TYPE_VIEW_TEXT_CHANGED</c> on text fields, and everything else as
    /// <c>TYPE_WINDOW_CONTENT_CHANGED</c> with what changed, one per node. Structure changes report the subtree of the
    /// exposed node they happened under; with many of them, one subtree change on the GPUI view replaces them.
    /// </summary>
    /// <param name="virtualId">A node's virtual id (or the host view's for the root), or null for nodes that have none.</param>
    public static void PlanEvents(A11yMirror mirror, IReadOnlyList<A11yChange> changes, bool windowFocused, Func<A11yNodeId, int?> virtualId,
        List<AndroidA11yEvent> events, int maxStructureEvents = 16)
    {
        int first = events.Count;
        A11yChange? focus = null;
        int structure = 0;
        bool collapseStructure = false;
        foreach (A11yChange change in changes)
        {
            if (change.Kind == A11yChangeKind.Removed)
            {
                continue;
            }
            if (change.Kind == A11yChangeKind.Focus)
            {
                focus = change;
                continue;
            }
            if (!mirror.TryGetNode(change.Node, out A11yNode? node))
            {
                continue;
            }
            switch (change.Kind)
            {
                case A11yChangeKind.Value when A11yMirror.IsTextInput(node.Role) || node.Role == Role.Terminal:
                    if (Exposed(mirror, node) is { } input && virtualId(input.Id) is { } inputId)
                    {
                        AddOnce(events, first, new AndroidA11yEvent(AndroidA11yEventType.ViewTextChanged, inputId, ClassName: ClassName(input.Role),
                            Text: Texts(input).Text));
                    }
                    break;
                case A11yChangeKind.Name or A11yChangeKind.Value or A11yChangeKind.Description:
                    Content(mirror, node, A11yMirror.IsTextRole(node.Role) || change.Kind == A11yChangeKind.Value
                        ? AndroidContentChange.Text : AndroidContentChange.ContentDescription, virtualId, events, first);
                    break;
                case A11yChangeKind.NumericValue or A11yChangeKind.Toggled or A11yChangeKind.Expanded or A11yChangeKind.Enabled:
                    Content(mirror, node, AndroidContentChange.StateDescription, virtualId, events, first);
                    break;
                case A11yChangeKind.Selected:
                    if (node.Selected == true && A11yMirror.IsItemLike(node.Role) && virtualId(node.Id) is { } selectedId)
                    {
                        events.Add(new AndroidA11yEvent(AndroidA11yEventType.ViewSelected, selectedId, ClassName: ClassName(node.Role),
                            ContentDescription: Texts(node).ContentDescription, Text: Texts(node).Text));
                    }
                    Content(mirror, node, AndroidContentChange.StateDescription, virtualId, events, first);
                    break;
                case A11yChangeKind.SelectionChanged:
                    Content(mirror, node, AndroidContentChange.Subtree, virtualId, events, first);
                    break;
                case A11yChangeKind.ChildAdded or A11yChangeKind.ChildRemoved or A11yChangeKind.ChildrenReordered or A11yChangeKind.Bounds
                    or A11yChangeKind.Shape:
                    if (++structure > maxStructureEvents)
                    {
                        collapseStructure = true;
                    }
                    else
                    {
                        Content(mirror, node, AndroidContentChange.Subtree, virtualId, events, first);
                    }
                    break;
                default:
                    break;
            }
        }
        if (collapseStructure)
        {
            // Too many places changed: one subtree change on the GPUI view makes services read everything again.
            events.RemoveAll(e => e.Type == AndroidA11yEventType.WindowContentChanged && e.ContentChanges == AndroidContentChange.Subtree);
            events.Add(new AndroidA11yEvent(AndroidA11yEventType.WindowContentChanged, AndroidA11yAdapter.HostViewId, AndroidContentChange.Subtree));
        }
        if (focus is { } moved && windowFocused && moved.Node != A11yNodeId.Root && mirror.TryGetNode(moved.Node, out A11yNode? focused)
            && Exposed(mirror, focused) is { } target && virtualId(target.Id) is { } focusedId)
        {
            (string? text, string? description, _) = Texts(target);
            events.Add(new AndroidA11yEvent(AndroidA11yEventType.ViewFocused, focusedId, ClassName: ClassName(target.Role), Text: text,
                ContentDescription: description));
        }
    }

    /// <summary>The node itself if exposed, else its nearest exposed ancestor (the root counts).</summary>
    public static A11yNode? Exposed(A11yMirror mirror, A11yNode node)
    {
        A11yNode? current = node;
        while (current is not null && current.Id != A11yNodeId.Root && !IsExposed(current))
        {
            current = mirror.Parent(current.Id);
        }
        return current;
    }

    private static void Content(A11yMirror mirror, A11yNode node, AndroidContentChange kind, Func<A11yNodeId, int?> virtualId, List<AndroidA11yEvent> events, int first)
    {
        if (Exposed(mirror, node) is not { } target || virtualId(target.Id) is not { } id)
        {
            return;
        }
        // Changes to a node a plain container lifted out are changes to the subtree of the node that shows it.
        if (!ReferenceEquals(target, node))
        {
            kind = AndroidContentChange.Subtree;
        }
        for (int i = first; i < events.Count; i++)
        {
            if (events[i].Type == AndroidA11yEventType.WindowContentChanged && events[i].VirtualId == id)
            {
                events[i] = events[i] with { ContentChanges = events[i].ContentChanges | kind };
                return;
            }
        }
        events.Add(new AndroidA11yEvent(AndroidA11yEventType.WindowContentChanged, id, kind, ClassName: id == AndroidA11yAdapter.HostViewId ? null : ClassName(target.Role)));
    }

    private static void AddOnce(List<AndroidA11yEvent> events, int first, AndroidA11yEvent e)
    {
        for (int i = first; i < events.Count; i++)
        {
            if (events[i].Type == e.Type && events[i].VirtualId == e.VirtualId)
            {
                events[i] = e;
                return;
            }
        }
        events.Add(e);
    }

    /// <summary>A device-pixel rectangle relative to the GPUI view, offset to the screen and rounded outward.</summary>
    public static AndroidRect ToScreen(A11yRect rect, int viewX, int viewY) => new(
        viewX + (int)Math.Floor(rect.X0), viewY + (int)Math.Floor(rect.Y0), viewX + (int)Math.Ceiling(rect.X1), viewY + (int)Math.Ceiling(rect.Y1));

    /// <summary>
    /// The part of a node that its scrolling ancestors (scroll views, lists, grids, trees, anything with a scroll action)
    /// leave visible; empty when they hide all of it. Other containers don't clip: GPUI content may overflow them.
    /// </summary>
    public static A11yRect Clip(A11yMirror mirror, A11yNode node)
    {
        A11yRect rect = node.Bounds;
        for (A11yNode? ancestor = mirror.Parent(node.Id); ancestor is not null && ancestor.Id != A11yNodeId.Root; ancestor = mirror.Parent(ancestor.Id))
        {
            if (!Clips(ancestor))
            {
                continue;
            }
            A11yRect clip = ancestor.Bounds;
            rect = new A11yRect(Math.Max(rect.X0, clip.X0), Math.Max(rect.Y0, clip.Y0), Math.Min(rect.X1, clip.X1), Math.Min(rect.Y1, clip.Y1));
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return new A11yRect(rect.X0, rect.Y0, rect.X0, rect.Y0);
            }
        }
        return rect;
    }

    private static bool Clips(A11yNode node) =>
        IsScrollable(node) || node.Role is Role.List or Role.ListBox or Role.Tree or Role.Grid or Role.Table;

    /// <summary>Whether any of the rectangle is inside the view (<c>isVisibleToUser</c>).</summary>
    public static bool IsVisible(A11yRect rect, int viewWidth, int viewHeight) =>
        rect.Width > 0 && rect.Height > 0 && rect.X1 > 0 && rect.Y1 > 0 && rect.X0 < viewWidth && rect.Y0 < viewHeight;
}
