namespace Gpui.Examples.SetMenus;

public sealed record Quit : IAction;

public sealed record ToggleCheck : IAction;

public enum ViewMode
{
    List,
    Grid,
}

public sealed class AppState : IGlobal
{
    public ViewMode ViewMode { get; set; } = ViewMode.List;
}

/// <summary>
/// Installs an application menu with a checkable mode toggle (GPUI's <c>set_menus</c>). Linux has no
/// global menu bar, so there the menus are only stored (<c>App.GetMenus</c>); macOS shows them once
/// the AppKit backend installs NSMenus. Named SetMenus in Rust.
/// </summary>
public sealed class SetMenusExample : IRender<SetMenusExample>
{
    public IIntoElement Render(Window window, Context<SetMenusExample> cx) =>
        Div().Flex().Bg(White()).SizeFull().JustifyCenter().ItemsCenter().TextXl().TextColor(Black())
            .Child("Set Menus Example");

    public static void SetAppMenus(App cx)
    {
        AppState state = cx.Global<AppState>();
        cx.SetMenus(new Menu("set_menus").WithItems(
            MenuItem.OsSubmenu("Services", SystemMenuType.Services),
            MenuItem.Divider(),
            MenuItem.ForAction("Disabled Item", new ToggleCheck()) with { Disabled = true },
            MenuItem.Sub(new Menu("Disabled Submenu").WithDisabled(true)),
            MenuItem.Divider(),
            MenuItem.ForAction("List Mode", new ToggleCheck()) with { Checked = state.ViewMode == ViewMode.List },
            MenuItem.Sub(new Menu("Mode").WithItems(
                MenuItem.ForAction(nameof(ViewMode.List), new ToggleCheck()) with { Checked = state.ViewMode == ViewMode.List },
                MenuItem.ForAction(nameof(ViewMode.Grid), new ToggleCheck()) with { Checked = state.ViewMode == ViewMode.Grid })),
            MenuItem.Divider(),
            MenuItem.ForAction("Quit", new Quit())));
    }

    public static void Init(App cx)
    {
        cx.SetGlobal(new AppState());
        cx.OnAction<Quit>((_, app) =>
        {
            Console.WriteLine("Gracefully quitting the application...");
            app.Quit();
        });
        cx.OnAction<ToggleCheck>((_, app) =>
        {
            AppState state = app.Global<AppState>();
            state.ViewMode = state.ViewMode == ViewMode.List ? ViewMode.Grid : ViewMode.List;
            SetAppMenus(app);
        });
        SetAppMenus(cx);
    }

    public static Entity<SetMenusExample> Build(Window window, App cx) => cx.New(() => new SetMenusExample());

    public static void Launch(App cx)
    {
        Init(cx);
        // Bring the menu bar to the foreground (so you can see it).
        cx.Activate(true);
        _ = cx.OpenWindow(new WindowOptions(), Build);
    }
}
