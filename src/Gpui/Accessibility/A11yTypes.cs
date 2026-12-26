namespace Gpui;

// Port of the AccessKit types GPUI uses (accesskit::{Role, Action, Toggled, Orientation, NodeId,
// Rect, ActionRequest, ActionData, TreeUpdate}) and of gpui's A11yCallbacks (platform.rs).

/// <summary>
/// What an accessible node is, as assistive technology reports it. The subset of AccessKit's
/// <c>Role</c> that GPUI apps use; platform bridges map each one to their native role.
/// </summary>
public enum Role : byte
{
    Unknown,
    /// <summary>A plain container. Filtered out of the tree, like an HTML <c>div</c> without a role.</summary>
    GenericContainer,
    Window,
    Application,
    Document,
    Group,
    Pane,
    Dialog,
    AlertDialog,
    Alert,
    Status,
    Tooltip,
    Toolbar,
    Label,
    Paragraph,
    Heading,
    Link,
    Image,
    Button,
    CheckBox,
    Switch,
    RadioButton,
    RadioGroup,
    SpinButton,
    Slider,
    ProgressIndicator,
    ScrollBar,
    ScrollView,
    TextInput,
    MultilineTextInput,
    SearchInput,
    PasswordInput,
    ComboBox,
    List,
    ListItem,
    ListBox,
    ListBoxOption,
    Tree,
    TreeItem,
    Table,
    Grid,
    Row,
    Cell,
    ColumnHeader,
    RowHeader,
    TabList,
    Tab,
    TabPanel,
    Menu,
    MenuBar,
    MenuItem,
    MenuItemCheckBox,
    MenuItemRadio,
    Separator,
    Splitter,
    Canvas,
    Terminal,
}

/// <summary>
/// An action assistive technology can request on a node (AccessKit's <c>Action</c>; not GPUI's
/// <see cref="IAction"/>). Elements advertise the ones they support.
/// </summary>
public enum AccessibleAction : byte
{
    /// <summary>Activate the node, like a primary click. Built in: clicks the node's center.</summary>
    Click,
    /// <summary>Built in: focuses the node's focus handle.</summary>
    Focus,
    /// <summary>Built in: clears the window's focus.</summary>
    Blur,
    Collapse,
    Expand,
    Increment,
    Decrement,
    ShowContextMenu,
    HideTooltip,
    ShowTooltip,
    ScrollIntoView,
    ScrollUp,
    ScrollDown,
    ScrollLeft,
    ScrollRight,
    /// <summary>Set the value; the request carries <see cref="A11yActionData"/>.</summary>
    SetValue,
    ReplaceSelectedText,
    SetTextSelection,
}

/// <summary>The checked state of a check box, switch or toggle button.</summary>
public enum Toggled : byte
{
    False,
    True,
    Mixed,
}

/// <summary>How a list, slider or scroll bar is laid out.</summary>
public enum Orientation : byte
{
    Horizontal,
    Vertical,
}

/// <summary>
/// Identifies an accessible node across frames. Derived from the element's
/// <see cref="GlobalElementId"/>, so it's stable as long as the element id path is.
/// </summary>
public readonly record struct A11yNodeId(ulong Value)
{
    /// <summary>The window's root node.</summary>
    public static readonly A11yNodeId Root = new(0);

    public static A11yNodeId From(GlobalElementId id) => new(id.Value);

    public override string ToString() => Value.ToString("x", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A rectangle in device pixels, relative to the window's content area (AccessKit's <c>Rect</c>).</summary>
public readonly record struct A11yRect(double X0, double Y0, double X1, double Y1)
{
    public double Width => X1 - X0;

    public double Height => Y1 - Y0;

    public bool Contains(double x, double y) => x >= X0 && x < X1 && y >= Y0 && y < Y1;

    /// <summary>Logical bounds at <paramref name="scale"/>, each edge rounded to a device pixel (GPUI's <c>a11y_device_rect</c>).</summary>
    public static A11yRect FromBounds(Bounds<Pixels> bounds, float scale) => new(
        Edge(bounds.Left.Value, scale),
        Edge(bounds.Top.Value, scale),
        Edge(bounds.Left.Value + bounds.Size.Width.Value, scale),
        Edge(bounds.Top.Value + bounds.Size.Height.Value, scale));

    private static double Edge(float logical, float scale)
    {
        float value = logical * scale;
        return value >= 0 ? MathF.Ceiling(value - 0.5f) : MathF.Floor(value + 0.5f);
    }
}

/// <summary>Extra data for an action request (AccessKit's <c>ActionData</c>), e.g. the new value for <see cref="AccessibleAction.SetValue"/>.</summary>
public readonly record struct A11yActionData(string? Value = null, double? NumericValue = null);

/// <summary>An action that assistive technology asks a node to perform.</summary>
public readonly record struct A11yActionRequest(A11yNodeId Target, AccessibleAction Action, A11yActionData? Data = null);

/// <summary>Handles an accessible action on a node. Runs on the foreground thread inside an app update.</summary>
public delegate void A11yActionListener(A11yActionData? data, Window window, App cx);

/// <summary>
/// What a window gives its platform accessibility adapter (gpui's <c>A11yCallbacks</c>). Every
/// callback may be invoked from any thread; they only queue work for the foreground thread.
/// </summary>
public sealed class A11yCallbacks
{
    /// <summary>Assistive technology connected: returns an initial tree (just the root) and schedules a full update.</summary>
    public required Func<A11yTreeUpdate> Activation { get; init; }

    /// <summary>Assistive technology asked a node to do something.</summary>
    public required Action<A11yActionRequest> Action { get; init; }

    /// <summary>Assistive technology disconnected: the window stops building the tree.</summary>
    public required Action Deactivation { get; init; }
}

/// <summary>
/// The changes to a window's accessibility tree since the last update (AccessKit's <c>TreeUpdate</c>,
/// plus the ids it implicitly removes). Only valid during
/// <see cref="IPlatformWindow.A11yTreeUpdate"/>: the window reuses it and its nodes, so adapters copy
/// what they keep.
/// </summary>
public sealed class A11yTreeUpdate
{
    internal readonly List<A11yNode> NodesList = [];
    internal readonly List<A11yNodeId> RemovedList = [];

    /// <summary>Nodes that are new or changed since the last update, with their full contents.</summary>
    public IReadOnlyList<A11yNode> Nodes => NodesList;

    /// <summary>Nodes that are no longer in the tree.</summary>
    public IReadOnlyList<A11yNodeId> Removed => RemovedList;

    /// <summary>The node that has keyboard focus (the root when nothing exposed is focused).</summary>
    public A11yNodeId Focus { get; internal set; }

    /// <summary>Whether <see cref="Focus"/> differs from the previous update's.</summary>
    public bool FocusChanged { get; internal set; }

    /// <summary>
    /// The update holds the whole tree and replaces whatever the adapter had: the first one after
    /// activation, and the initial tree returned by <see cref="A11yCallbacks.Activation"/>.
    /// </summary>
    public bool IsFullTree { get; internal set; }

    /// <summary>The root node's id; always <see cref="A11yNodeId.Root"/>.</summary>
    public A11yNodeId RootId => A11yNodeId.Root;

    /// <summary>Whether the update changes nothing (so it isn't sent).</summary>
    public bool IsEmpty => NodesList.Count == 0 && RemovedList.Count == 0 && !FocusChanged && !IsFullTree;

    internal void Clear()
    {
        NodesList.Clear();
        RemovedList.Clear();
        Focus = A11yNodeId.Root;
        FocusChanged = false;
        IsFullTree = false;
    }
}
