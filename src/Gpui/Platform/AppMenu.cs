namespace Gpui;

/// <summary>A menu in the application menu bar or a dock/context menu. Port of GPUI's <c>Menu</c>.</summary>
public sealed record Menu(string Name)
{
    public IReadOnlyList<MenuItem> Items { get; init; } = [];

    public bool Disabled { get; init; }

    public Menu WithItems(params IEnumerable<MenuItem> items) => this with { Items = [.. items] };

    public Menu WithDisabled(bool disabled) => this with { Disabled = disabled };
}

/// <summary>Menus the OS provides and fills in (macOS's Services menu).</summary>
public enum SystemMenuType : byte
{
    Services,
}

/// <summary>Editing actions the OS routes itself (e.g. to native text fields); see <see cref="MenuItem.OsAction"/>.</summary>
public enum OsAction : byte
{
    Cut,
    Copy,
    Paste,
    SelectAll,
    Undo,
    Redo,
}

/// <summary>An entry in a <see cref="Menu"/>.</summary>
public abstract record MenuItem
{
    private MenuItem()
    {
    }

    public sealed record Separator : MenuItem;

    public sealed record Submenu(Menu Menu) : MenuItem;

    public sealed record SystemMenu(string Name, SystemMenuType Type) : MenuItem;

    public sealed record ActionItem(string Name, IAction Action, OsAction? OsAction = null, bool Checked = false, bool Disabled = false) : MenuItem;

    public static MenuItem Divider() => new Separator();

    public static MenuItem Sub(Menu menu) => new Submenu(menu);

    public static MenuItem OsSubmenu(string name, SystemMenuType type) => new SystemMenu(name, type);

    public static ActionItem ForAction(string name, IAction action) => new(name, action);

    public static ActionItem WithOsAction(string name, IAction action, OsAction osAction) => new(name, action, osAction);

    public bool IsChecked => this is ActionItem { Checked: true };

    public bool IsDisabled => this switch
    {
        ActionItem item => item.Disabled,
        Submenu submenu => submenu.Menu.Disabled,
        Separator or SystemMenu => false,
        _ => false,
    };
}

/// <summary>Whether a menu command can run now, and the shortcut to show next to it.</summary>
public readonly record struct MenuCommandState(bool Enabled, KeyBinding? Binding);

/// <summary>Application menu hooks the platform calls (GPUI's <c>init_app_menus</c>).</summary>
public sealed class AppMenuCallbacks
{
    /// <summary>A menu item was chosen.</summary>
    public required Action<IAction> OnAction { get; init; }

    /// <summary>The menu bar is about to open.</summary>
    public required Action OnWillOpen { get; init; }

    /// <summary>Asks whether an item's action is available and which shortcut to show.</summary>
    public required Func<IAction, MenuCommandState?> Validate { get; init; }
}

public static class AppMenuExtensions
{
    /// <summary>Installs the application menu bar (native on macOS; recorded but not shown elsewhere).</summary>
    public static void SetMenus(this App cx, params IEnumerable<Menu> menus) => cx.SetMenusCore([.. menus]);

    /// <summary>The menus last given to <see cref="SetMenus"/>, or null if none were set.</summary>
    public static IReadOnlyList<Menu>? GetMenus(this App cx) => cx.MenusCore;

    /// <summary>Sets the dock (macOS) or taskbar jump-list (Windows) menu.</summary>
    public static void SetDockMenu(this App cx, params IEnumerable<MenuItem> items) => cx.PlatformCore.SetDockMenu([.. items], cx.Keymap);
}
