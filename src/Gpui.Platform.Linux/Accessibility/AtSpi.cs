namespace Gpui.Platform.Linux.Accessibility;

/// <summary>AT-SPI2 constants (at-spi2-core's <c>atspi-constants.h</c>) and how GPUI's roles and actions map to them.</summary>
internal static class AtSpi
{
    public const string BusName = "org.a11y.Bus";
    public const string BusPath = "/org/a11y/bus";
    public const string StatusInterface = "org.a11y.Status";
    public const string RegistryName = "org.a11y.atspi.Registry";
    public const string RootPath = "/org/a11y/atspi/accessible/root";
    public const string NullPath = "/org/a11y/atspi/null";
    public const string CachePath = "/org/a11y/atspi/cache";
    public const string ObjectPrefix = "/org/a11y/atspi/accessible/";

    public const string Accessible = "org.a11y.atspi.Accessible";
    public const string Application = "org.a11y.atspi.Application";
    public const string Component = "org.a11y.atspi.Component";
    public const string Action = "org.a11y.atspi.Action";
    public const string Text = "org.a11y.atspi.Text";
    public const string Value = "org.a11y.atspi.Value";
    public const string Selection = "org.a11y.atspi.Selection";
    public const string Socket = "org.a11y.atspi.Socket";
    public const string Cache = "org.a11y.atspi.Cache";
    public const string ObjectEvents = "org.a11y.atspi.Event.Object";
    public const string WindowEvents = "org.a11y.atspi.Event.Window";
    public const string Properties = "org.freedesktop.DBus.Properties";
    public const string Introspectable = "org.freedesktop.DBus.Introspectable";

    /// <summary>The signature of every AT-SPI event signal: detail, detail1, detail2, any_data, properties.</summary>
    public const string EventSignature = "siiva{sv}";

    // AtspiCoordType
    public const uint CoordScreen = 0;
    public const uint CoordWindow = 1;
    public const uint CoordParent = 2;

    // AtspiComponentLayer
    public const uint LayerWidget = 3;
    public const uint LayerWindow = 7;

    // AtspiTextBoundaryType
    public const uint BoundaryChar = 0;

    /// <summary>AtspiRole values.</summary>
    public enum Role : uint
    {
        Invalid = 0,
        Alert = 2,
        Canvas = 6,
        CheckBox = 7,
        CheckMenuItem = 8,
        ColumnHeader = 10,
        ComboBox = 11,
        Dialog = 16,
        Filler = 20,
        Frame = 23,
        Image = 27,
        Label = 29,
        List = 31,
        ListItem = 32,
        Menu = 33,
        MenuBar = 34,
        MenuItem = 35,
        PageTab = 37,
        PageTabList = 38,
        Panel = 39,
        PasswordText = 40,
        ProgressBar = 42,
        PushButton = 43,
        RadioButton = 44,
        RadioMenuItem = 45,
        RowHeader = 47,
        ScrollBar = 48,
        ScrollPane = 49,
        Separator = 50,
        Slider = 51,
        SpinButton = 52,
        SplitPane = 53,
        StatusBar = 54,
        Table = 55,
        TableCell = 56,
        Terminal = 60,
        Text = 61,
        ToggleButton = 62,
        ToolBar = 63,
        ToolTip = 64,
        Tree = 65,
        Unknown = 67,
        Window = 69,
        Paragraph = 73,
        Application = 75,
        Entry = 79,
        DocumentFrame = 82,
        Heading = 83,
        Section = 85,
        Link = 88,
        TableRow = 90,
        TreeItem = 91,
        ListBox = 98,
        Grouping = 99,
        Notification = 101,
        Static = 116,
        Switch = 130,
    }

    /// <summary>AtspiStateType values: bit positions in the 64-bit state set.</summary>
    public enum State
    {
        Active = 1,
        Checked = 4,
        Collapsed = 5,
        Defunct = 6,
        Editable = 7,
        Enabled = 8,
        Expandable = 9,
        Expanded = 10,
        Focusable = 11,
        Focused = 12,
        Horizontal = 14,
        MultiLine = 17,
        Selectable = 22,
        Selected = 23,
        Sensitive = 24,
        Showing = 25,
        SingleLine = 26,
        Vertical = 29,
        Visible = 30,
        Indeterminate = 32,
        Checkable = 41,
        ReadOnly = 43,
    }

    public static Role MapRole(Gpui.Role role) => role switch
    {
        Gpui.Role.Unknown => Role.Unknown,
        Gpui.Role.GenericContainer => Role.Panel,
        Gpui.Role.Window => Role.Frame,
        Gpui.Role.Application => Role.Application,
        Gpui.Role.Document => Role.DocumentFrame,
        Gpui.Role.Group => Role.Panel,
        Gpui.Role.Pane => Role.Panel,
        Gpui.Role.Dialog => Role.Dialog,
        Gpui.Role.AlertDialog => Role.Dialog,
        Gpui.Role.Alert => Role.Notification,
        Gpui.Role.Status => Role.StatusBar,
        Gpui.Role.Tooltip => Role.ToolTip,
        Gpui.Role.Toolbar => Role.ToolBar,
        Gpui.Role.Label => Role.Label,
        Gpui.Role.Paragraph => Role.Paragraph,
        Gpui.Role.Heading => Role.Heading,
        Gpui.Role.Link => Role.Link,
        Gpui.Role.Image => Role.Image,
        Gpui.Role.Button => Role.PushButton,
        Gpui.Role.CheckBox => Role.CheckBox,
        // ATSPI_ROLE_SWITCH (130) is newer than many clients (pyatspi 2.46 calls it "last defined"); a
        // checkable toggle button is what AccessKit and GTK 3 expose instead.
        Gpui.Role.Switch => Role.ToggleButton,
        Gpui.Role.RadioButton => Role.RadioButton,
        Gpui.Role.RadioGroup => Role.Grouping,
        Gpui.Role.SpinButton => Role.SpinButton,
        Gpui.Role.Slider => Role.Slider,
        Gpui.Role.ProgressIndicator => Role.ProgressBar,
        Gpui.Role.ScrollBar => Role.ScrollBar,
        Gpui.Role.ScrollView => Role.ScrollPane,
        Gpui.Role.TextInput => Role.Entry,
        Gpui.Role.MultilineTextInput => Role.Entry,
        Gpui.Role.SearchInput => Role.Entry,
        Gpui.Role.PasswordInput => Role.PasswordText,
        Gpui.Role.ComboBox => Role.ComboBox,
        Gpui.Role.List => Role.List,
        Gpui.Role.ListItem => Role.ListItem,
        Gpui.Role.ListBox => Role.ListBox,
        Gpui.Role.ListBoxOption => Role.ListItem,
        Gpui.Role.Tree => Role.Tree,
        Gpui.Role.TreeItem => Role.TreeItem,
        Gpui.Role.Table => Role.Table,
        Gpui.Role.Grid => Role.Table,
        Gpui.Role.Row => Role.TableRow,
        Gpui.Role.Cell => Role.TableCell,
        Gpui.Role.ColumnHeader => Role.ColumnHeader,
        Gpui.Role.RowHeader => Role.RowHeader,
        Gpui.Role.TabList => Role.PageTabList,
        Gpui.Role.Tab => Role.PageTab,
        Gpui.Role.TabPanel => Role.Panel,
        Gpui.Role.Menu => Role.Menu,
        Gpui.Role.MenuBar => Role.MenuBar,
        Gpui.Role.MenuItem => Role.MenuItem,
        Gpui.Role.MenuItemCheckBox => Role.CheckMenuItem,
        Gpui.Role.MenuItemRadio => Role.RadioMenuItem,
        Gpui.Role.Separator => Role.Separator,
        Gpui.Role.Splitter => Role.SplitPane,
        Gpui.Role.Canvas => Role.Canvas,
        Gpui.Role.Terminal => Role.Terminal,
    };

    /// <summary>The role names libatspi uses (<c>atspi_role_get_name</c>).</summary>
    public static string RoleName(Role role) => role switch
    {
        Role.Invalid => "invalid",
        Role.Alert => "alert",
        Role.Canvas => "canvas",
        Role.CheckBox => "check box",
        Role.CheckMenuItem => "check menu item",
        Role.ColumnHeader => "column header",
        Role.ComboBox => "combo box",
        Role.Dialog => "dialog",
        Role.Filler => "filler",
        Role.Frame => "frame",
        Role.Image => "image",
        Role.Label => "label",
        Role.List => "list",
        Role.ListItem => "list item",
        Role.Menu => "menu",
        Role.MenuBar => "menu bar",
        Role.MenuItem => "menu item",
        Role.PageTab => "page tab",
        Role.PageTabList => "page tab list",
        Role.Panel => "panel",
        Role.PasswordText => "password text",
        Role.ProgressBar => "progress bar",
        Role.PushButton => "push button",
        Role.RadioButton => "radio button",
        Role.RadioMenuItem => "radio menu item",
        Role.RowHeader => "row header",
        Role.ScrollBar => "scroll bar",
        Role.ScrollPane => "scroll pane",
        Role.Separator => "separator",
        Role.Slider => "slider",
        Role.SpinButton => "spin button",
        Role.SplitPane => "split pane",
        Role.StatusBar => "status bar",
        Role.Table => "table",
        Role.TableCell => "table cell",
        Role.Terminal => "terminal",
        Role.Text => "text",
        Role.ToggleButton => "toggle button",
        Role.ToolBar => "tool bar",
        Role.ToolTip => "tool tip",
        Role.Tree => "tree",
        Role.Unknown => "unknown",
        Role.Window => "window",
        Role.Paragraph => "paragraph",
        Role.Application => "application",
        Role.Entry => "entry",
        Role.DocumentFrame => "document frame",
        Role.Heading => "heading",
        Role.Section => "section",
        Role.Link => "link",
        Role.TableRow => "table row",
        Role.TreeItem => "tree item",
        Role.ListBox => "list box",
        Role.Grouping => "grouping",
        Role.Notification => "notification",
        Role.Static => "static",
        Role.Switch => "switch",
    };

    /// <summary>The AT-SPI action name for a GPUI action (as AccessKit's Linux adapter names them).</summary>
    public static string ActionName(AccessibleAction action) => action switch
    {
        AccessibleAction.Click => "click",
        AccessibleAction.Focus => "focus",
        AccessibleAction.Blur => "blur",
        AccessibleAction.Collapse => "collapse",
        AccessibleAction.Expand => "expand",
        AccessibleAction.Increment => "increment",
        AccessibleAction.Decrement => "decrement",
        AccessibleAction.ShowContextMenu => "menu",
        AccessibleAction.HideTooltip => "hide-tooltip",
        AccessibleAction.ShowTooltip => "show-tooltip",
        AccessibleAction.ScrollIntoView => "scroll-into-view",
        AccessibleAction.ScrollUp => "scroll-up",
        AccessibleAction.ScrollDown => "scroll-down",
        AccessibleAction.ScrollLeft => "scroll-left",
        AccessibleAction.ScrollRight => "scroll-right",
        AccessibleAction.SetValue => "set-value",
        AccessibleAction.ReplaceSelectedText => "replace-selected-text",
        AccessibleAction.SetTextSelection => "set-text-selection",
    };

    /// <summary>Actions exposed through the Action interface (focus is GrabFocus, value setting is the Value interface).</summary>
    public static bool IsExposedAction(AccessibleAction action) => action switch
    {
        AccessibleAction.Click or AccessibleAction.Collapse or AccessibleAction.Expand or AccessibleAction.Increment
            or AccessibleAction.Decrement or AccessibleAction.ShowContextMenu => true,
        AccessibleAction.Focus or AccessibleAction.Blur or AccessibleAction.HideTooltip or AccessibleAction.ShowTooltip
            or AccessibleAction.ScrollIntoView or AccessibleAction.ScrollUp or AccessibleAction.ScrollDown
            or AccessibleAction.ScrollLeft or AccessibleAction.ScrollRight or AccessibleAction.SetValue
            or AccessibleAction.ReplaceSelectedText or AccessibleAction.SetTextSelection => false,
    };
}
