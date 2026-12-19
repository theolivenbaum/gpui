namespace Gpui.Examples.WindowMovable;

/// <summary>
/// Four windows in a 2×2 grid: native and custom (transparent) titlebars, each movable and not movable
/// (<see cref="WindowOptions.IsMovable"/>). As in Rust, <c>IsMovable</c> only has an effect on macOS and Windows.
/// </summary>
public sealed class WindowMovableExample(string label, FocusHandle focusHandle) : IRender<WindowMovableExample>
{
    public string Label { get; } = label;

    public IIntoElement Render(Window window, Context<WindowMovableExample> cx) =>
        Div()
            .TrackFocus(focusHandle)
            .Flex()
            .FlexCol()
            .Gap3()
            .Bg(Rgb(0x2e2e2e))
            .SizeFull()
            .JustifyCenter()
            .ItemsCenter()
            .P8()
            .TextLg()
            .TextColor(Rgb(0xffffff))
            .Child(Label)
            .Child(
                Div()
                    .TextSm()
                    .TextColor(Rgb(0xb0b0b0))
                    .Child("Try to drag the titlebar, and check the Window menu."));

    /// <summary>(label, is_movable, appears_transparent, app_owns_titlebar_drag, col, row), as in Rust.</summary>
    public static readonly (string Label, bool IsMovable, bool AppearsTransparent, bool AppOwnsTitlebarDrag, float Col, float Row)[] Windows =
    [
        ("Native titlebar, movable", true, false, false, 0, 0),
        ("Native titlebar, NOT movable", false, false, false, 1, 0),
        ("Custom titlebar, movable", true, true, false, 0, 1),
        ("Custom titlebar, NOT movable", false, true, false, 1, 1),
    ];

    public static void OpenTestWindow(App cx, Bounds<Pixels> bounds, string label, bool isMovable, bool appearsTransparent, bool appOwnsTitlebarDrag)
    {
        string text = $"{label}\nis_movable: {(isMovable ? "true" : "false")}\n"
            + $"appears_transparent: {(appearsTransparent ? "true" : "false")}\n"
            + $"app_owns_titlebar_drag: {(appOwnsTitlebarDrag ? "true" : "false")}";
        _ = cx.OpenWindow(
            new WindowOptions
            {
                WindowBounds = WindowBounds.Windowed(bounds),
                IsMovable = isMovable,
                AppOwnsTitlebarDrag = appOwnsTitlebarDrag,
                Titlebar = new TitlebarOptions(text, appearsTransparent),
            },
            (window, app) => app.New(() =>
            {
                FocusHandle focusHandle = app.FocusHandle();
                window.Focus(focusHandle);
                return new WindowMovableExample(text, focusHandle);
            }));
    }

    public static void Launch(App cx)
    {
        var windowSize = new Size<Pixels>(Px(420), Px(280));
        Bounds<Pixels> baseBounds = ExampleApp.Centered(cx, windowSize);
        foreach ((string label, bool isMovable, bool appearsTransparent, bool appOwnsTitlebarDrag, float col, float row) in Windows)
        {
            Bounds<Pixels> bounds = baseBounds with
            {
                Origin = new Point<Pixels>(baseBounds.Origin.X + (windowSize.Width * col), baseBounds.Origin.Y + (windowSize.Height * row)),
            };
            OpenTestWindow(cx, bounds, label, isMovable, appearsTransparent, appOwnsTitlebarDrag);
        }
    }
}
