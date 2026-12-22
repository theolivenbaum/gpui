using Gpui.Platform;

namespace Gpui.Samples;

/// <summary>
/// The macOS-style window frame every sample draws: a titlebar strip with traffic lights (AppKit's own on macOS,
/// app-drawn elsewhere and in headless screenshots) that drags the window, and the rounded, bordered window body.
/// </summary>
public static class WindowChrome
{
    /// <summary>Width the traffic lights take at the start of the titlebar, including their margin.</summary>
    public const float TrafficLightsWidth = 78;

    /// <summary>Whether the app draws the traffic lights itself (AppKit draws them on a native macOS window).</summary>
    public static bool DrawsTrafficLights(App cx) => !OperatingSystem.IsMacOS() || cx.Platform is HeadlessPlatform;

    /// <summary>
    /// The window's whole frame: <paramref name="titlebar"/> (or an empty strip) above <paramref name="body"/>, on the
    /// theme's window background. The titlebar strip drags the window; double-clicking it zooms, as on macOS.
    /// </summary>
    public static Div Frame(Window window, App cx, Theme theme, IIntoElement body, IIntoElement? titlebar = null) =>
        Div()
            .WithId("window-frame")
            .Flex()
            .FlexCol()
            .SizeFull()
            .Bg(theme.WindowBackground)
            .TextColor(theme.Text)
            .FontFamily(Theme.FontFamily)
            .TextSize(Px(Theme.TextBody))
            .Child(titlebar ?? Titlebar(window, cx, theme))
            .Child(Div().Flex().FlexCol().Flex1().MinH0().Child(body));

    /// <summary>
    /// A titlebar strip <see cref="Theme.TitlebarHeight"/> tall: traffic lights, then <paramref name="center"/>
    /// (centered title or toolbar) and <paramref name="trailing"/> controls. Empty areas drag the window.
    /// </summary>
    public static Div Titlebar(Window window, App cx, Theme theme, IIntoElement? center = null, IIntoElement? trailing = null, bool separator = true) =>
        Div()
            .WithId("titlebar")
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(Theme.TitlebarHeight))
            .FlexShrink0()
            .WFull()
            .Px(Px(12))
            .Gap(Px(8))
            .When(separator, d => d.BorderB1().BorderColor(theme.Separator))
            .WindowControlArea(WindowControlArea.Drag)
            .OnMouseDown(MouseButton.Left, (e, w, _) =>
            {
                if (e.ClickCount == 2)
                {
                    w.Zoom();
                }
            })
            .Child(DrawsTrafficLights(cx) ? TrafficLights(window, theme) : Div().W(Px(TrafficLightsWidth - 12)).FlexShrink0())
            .Child(Div().Flex().FlexRow().ItemsCenter().JustifyCenter().Flex1().MinW0().Gap(Px(8)).When(center is not null, d => d.Child(center!)))
            .When(trailing is not null, d => d.Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).Child(trailing!)));

    /// <summary>The close / minimize / zoom buttons (12 px circles, 8 px apart), with their glyphs on hover.</summary>
    public static Div TrafficLights(Window window, Theme theme)
    {
        bool active = window.IsActive;
        Hsla inactive = theme.IsDark ? Theme.FromHex(0x4a4a4c) : Theme.FromHex(0xd1d1d3);
        return Div()
            .WithId("traffic-lights")
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(8))
            .W(Px(TrafficLightsWidth - 12))
            .FlexShrink0()
            .Child(Light("close", active ? Theme.FromHex(0xff5f57) : inactive, WindowControlArea.Close, (w, _) => w.Close()))
            .Child(Light("minimize", active ? Theme.FromHex(0xfebc2e) : inactive, WindowControlArea.Min, (w, _) => w.Minimize()))
            .Child(Light("zoom", active ? Theme.FromHex(0x28c840) : inactive, WindowControlArea.Max, (w, _) => w.Zoom()));
    }

    private static Div Light(string id, Hsla color, WindowControlArea area, Action<Window, App> action) =>
        Div()
            .WithId(id)
            .Size(Px(12))
            .RoundedFull()
            .Bg(color)
            .Border1()
            .BorderColor(Theme.FromHex(0x000000, 0.12f))
            .WindowControlArea(area)
            .OnClick((_, w, cx) => action(w, cx));
}
