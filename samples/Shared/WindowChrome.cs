using System.Runtime.CompilerServices;
using Gpui.Platform;
using Gpui.Samples.Ui;

namespace Gpui.Samples;

/// <summary>
/// The window frame every sample draws, in the theme's <see cref="UiStyle"/>:
/// <list type="bullet">
/// <item>macOS: a titlebar strip with traffic lights (AppKit's own on macOS, app-drawn elsewhere and in headless
/// screenshots) that drags the window; the toolbar shares the strip (a unified titlebar).</item>
/// <item>Windows 11: a 32 px caption row with the app icon and title on the left and the minimize, maximize/restore
/// and close buttons (46 × 32) on the right, then a command bar row for the toolbar. The caption buttons carry
/// <see cref="WindowControlArea"/>s, so a native Win32 window with client decorations treats them as its real caption
/// buttons (snap layouts included).</item>
/// </list>
/// </summary>
public static class WindowChrome
{
    /// <summary>Width the traffic lights take at the start of the titlebar, including their margin.</summary>
    public const float TrafficLightsWidth = 78;

    /// <summary>Width of one Windows caption button.</summary>
    public const float CaptionButtonWidth = 46;

    /// <summary>Whether the app draws the traffic lights itself (AppKit draws them on a native macOS window).</summary>
    public static bool DrawsTrafficLights(App cx) => !OperatingSystem.IsMacOS() || cx.Platform is HeadlessPlatform;

    /// <summary>
    /// The window's whole frame: <paramref name="titlebar"/> (or an empty strip) above <paramref name="body"/>, on the
    /// theme's window background, in the theme's font. The frame is <c>.Relative()</c>, so sheets cover the window.
    /// </summary>
    public static Div Frame(Window window, App cx, Theme theme, IIntoElement body, IIntoElement? titlebar = null)
    {
        SyncNativeTitlebar(window, theme);
        return Div()
            .WithId("window-frame")
            .Relative()
            .Flex()
            .FlexCol()
            .SizeFull()
            .Bg(theme.WindowBackground)
            .TextColor(theme.Text)
            .FontFamily(theme.Font)
            .TextSize(Px(theme.Metrics.BodyText))
            .Child(titlebar ?? Titlebar(window, cx, theme))
            .Child(Div().Flex().FlexCol().Flex1().MinH0().Child(body));
    }

    private static readonly ConditionalWeakTable<Window, StrongBox<bool>> s_nativeTitlebar = new();

    /// <summary>
    /// Hides the native titlebar (AppKit's traffic lights) while the window draws the Windows 11 caption row, and shows
    /// it again for the macOS style; only calls the platform when the value changes. A no-op off macOS.
    /// </summary>
    private static void SyncNativeTitlebar(Window window, Theme theme)
    {
        bool visible = !theme.IsWindows;
        if (s_nativeTitlebar.TryGetValue(window, out StrongBox<bool>? last))
        {
            if (last.Value == visible)
            {
                return;
            }
            last.Value = visible;
        }
        else
        {
            if (visible)
            {
                // Native titlebars start visible.
                s_nativeTitlebar.Add(window, new StrongBox<bool>(true));
                return;
            }
            s_nativeTitlebar.Add(window, new StrongBox<bool>(false));
        }
        window.SetNativeTitlebarVisibility(visible);
    }

    /// <summary>
    /// A titlebar strip: on macOS, <see cref="Theme.TitlebarHeight"/> tall with the traffic lights, then
    /// <paramref name="center"/> (centered) and <paramref name="trailing"/>; on Windows, the caption row with
    /// <paramref name="center"/> and <paramref name="trailing"/> before the caption buttons. Empty areas drag the window.
    /// Prefer <see cref="Toolbar"/>, which lays a titled toolbar out the way each style does.
    /// </summary>
    public static Div Titlebar(Window window, App cx, Theme theme, IIntoElement? center = null, IIntoElement? trailing = null, bool separator = true)
    {
        if (theme.IsWindows)
        {
            return CaptionRow(window, theme, title: null, icon: null, center, trailing)
                .When(separator && center is not null, d => d.BorderB1().BorderColor(theme.Separator));
        }
        return DragStrip(Div().WithId("titlebar"), window)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(Theme.TitlebarHeight))
            .FlexShrink0()
            .WFull()
            .Px(Px(12))
            .Gap(Px(8))
            .When(separator, d => d.BorderB1().BorderColor(theme.Separator))
            .Child(DrawsTrafficLights(cx) ? TrafficLights(window, theme) : Div().W(Px(TrafficLightsWidth - 12)).FlexShrink0())
            .Child(Div().Flex().FlexRow().ItemsCenter().JustifyCenter().Flex1().MinW0().Gap(Px(8)).When(center is not null, d => d.Child(CaptionContent(center!))))
            .When(trailing is not null, d => d.Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).Child(CaptionContent(trailing!))));
    }

    /// <summary>
    /// A titled toolbar, laid out per style. macOS: one unified strip (<see cref="ThemeMetrics.ToolbarHeight"/>) with
    /// the traffic lights, <paramref name="leading"/>, then <paramref name="center"/> (centered, or the title when there
    /// is no center content) and <paramref name="trailing"/>. Windows: the caption row (icon and
    /// <paramref name="title"/> left, caption buttons right), then a command bar row with <paramref name="leading"/>,
    /// <paramref name="center"/> (left-aligned, flexible) and <paramref name="trailing"/> (right).
    /// </summary>
    public static Div Toolbar(Window window, App cx, Theme theme, string title, IIntoElement? leading = null, IIntoElement? center = null,
        IIntoElement? trailing = null, IconSource? appIcon = null)
    {
        if (theme.IsWindows)
        {
            Div commandBar = Div()
                .WithId("command-bar")
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .Gap(Px(4))
                .H(Px(theme.Metrics.ToolbarHeight))
                .FlexShrink0()
                .WFull()
                .Px(Px(12))
                .When(leading is not null, d => d.Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(4)).FlexShrink0().Child(leading!)))
                .Child(Div().Flex().FlexRow().ItemsCenter().Flex1().MinW0().Gap(Px(8)).When(center is not null, d => d.Child(center!)))
                .When(trailing is not null, d => d.Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(4)).FlexShrink0().Child(trailing!)));
            return Div()
                .Flex()
                .FlexCol()
                .WFull()
                .FlexShrink0()
                .Child(CaptionRow(window, theme, title, appIcon ?? Symbol.Grid, null, null))
                .Child(commandBar);
        }
        IIntoElement middle = center is not null
            ? CaptionContent(center)
            : Div().FontWeight(FontWeight.Semibold).TextColor(window.IsActive ? theme.Text : theme.TertiaryText).Child(title);
        return DragStrip(Div().WithId("titlebar"), window)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(theme.Metrics.ToolbarHeight))
            .FlexShrink0()
            .WFull()
            .Px(Px(12))
            .Gap(Px(8))
            .BorderB1()
            .BorderColor(theme.Separator)
            .Child(DrawsTrafficLights(cx) ? TrafficLights(window, theme) : Div().W(Px(TrafficLightsWidth - 12)).FlexShrink0())
            .When(leading is not null, d => d.Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).FlexShrink0().Child(CaptionContent(leading!))))
            .Child(Div().Flex().FlexRow().ItemsCenter().JustifyCenter().Flex1().MinW0().Gap(Px(8)).Child(middle))
            .When(trailing is not null, d => d.Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).FlexShrink0().Child(CaptionContent(trailing!))));
    }

    /// <summary>
    /// The content area under a Windows command bar: Fluent's layer (the surface, a hairline at the top and, beside a
    /// NavigationView pane, a rounded top-left corner). On macOS the content is returned as is.
    /// </summary>
    public static Div ContentLayer(Theme theme, IIntoElement content, ContentCorner corner = ContentCorner.Square) =>
        theme.IsWindows
            ? Div()
                .Flex()
                .FlexCol()
                .Flex1()
                .MinW0()
                .MinH0()
                .Bg(theme.Surface)
                .BorderT1()
                .When(corner == ContentCorner.RoundedTopLeft, d => d.BorderL1().RoundedTl(Px(theme.Metrics.CardRadius)))
                .BorderColor(theme.IsDark ? Theme.FromHex(0x000000, 0.2f) : Theme.FromHex(0x000000, 0.06f))
                .OverflowHidden()
                .Child(content)
            : Div().Flex().FlexCol().Flex1().MinW0().MinH0().Child(content);

    private static Div DragStrip(Div strip, Window window) =>
        strip
            .WindowControlArea(WindowControlArea.Drag)
            .OnMouseDown(MouseButton.Left, (e, w, _) =>
            {
                if (e.ClickCount == 2)
                {
                    // macOS does what the user's "Double-click a window's title bar" setting says (Rust's
                    // titlebar_double_click); elsewhere a caption double click maximizes.
                    if (OperatingSystem.IsMacOS())
                    {
                        w.TitlebarDoubleClick();
                    }
                    else
                    {
                        w.Zoom();
                    }
                }
            });

    /// <summary>The Windows caption row: icon and title (when given), extra content, and the caption buttons.</summary>
    private static Div CaptionRow(Window window, Theme theme, string? title, IconSource? icon, IIntoElement? center, IIntoElement? trailing)
    {
        bool active = window.IsActive;
        Div row = DragStrip(Div().WithId("titlebar"), window)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(theme.Metrics.TitlebarHeight))
            .FlexShrink0()
            .WFull()
            .Pl(Px(16))
            .TextSize(Px(12))
            .TextColor(active ? theme.Text : theme.TertiaryText);
        if (icon is { } glyph)
        {
            row = row.Child(Div().Flex().ItemsCenter().JustifyCenter().Size(Px(16)).Mr(Px(16)).FlexShrink0().Child(Controls.Icon(glyph, active ? theme.Accent : theme.TertiaryText, 16)));
        }
        if (title is not null)
        {
            row = row.Child(Div().FlexShrink().MinW0().Truncate().Child(title));
        }
        row = row
            .Child(Div().Flex().FlexRow().ItemsCenter().Flex1().MinW0().Gap(Px(8)).When(center is not null, d => d.Child(CaptionContent(center!))))
            .When(trailing is not null, d => d.Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).Pr(Px(8)).Child(CaptionContent(trailing!))))
            .Child(CaptionButtons(window, theme).SelfStart());
        return row;
    }

    /// <summary>
    /// Makes interactive content placed on a drag strip (a titlebar, a caption row) not report as the
    /// <see cref="WindowControlArea.Drag"/> area: <see cref="Window.WindowControlAreaAt"/> returns the area of the
    /// frontmost hitbox that has one, and ordinary buttons don't stop that search, so without this a press on a
    /// caption-row button would drag the window on Windows (the OS takes the press as a caption drag). A
    /// <see cref="Div"/> is made to <c>.Occlude()</c> in place (its layout is unchanged); other elements are wrapped in
    /// an occluding row. Content wrapped with <see cref="Draggable"/> is returned as is. <see cref="Titlebar"/>,
    /// <see cref="Toolbar"/> and <see cref="CaptionBar"/> pass their slots through it; use it for buttons on a strip
    /// you build yourself.
    /// </summary>
    public static IIntoElement CaptionContent(IIntoElement content) => content switch
    {
        DraggableContent draggable => draggable.Content,
        Div div => div.Occlude(),
        _ => Div().Flex().FlexRow().ItemsCenter().MinW0().Occlude().Child(content),
    };

    /// <summary>
    /// Marks non-interactive slot content (a title, a subtitle) so the strip under it still drags the window: the
    /// toolbar slots otherwise occlude the drag area (see <see cref="CaptionContent"/>).
    /// </summary>
    public static IIntoElement Draggable(IIntoElement content) => new DraggableContent(content);

    private sealed class DraggableContent(IIntoElement content) : IIntoElement
    {
        public IIntoElement Content { get; } = content;

        public Element IntoElement() => Content.IntoElement();
    }

    /// <summary>
    /// A Windows 11 caption row with app content (Paint's menus and quick-access buttons): the app icon, then
    /// <paramref name="leading"/>, the <paramref name="title"/>, flexible space, <paramref name="trailing"/> and the
    /// caption buttons. <paramref name="height"/> defaults to the theme's titlebar height (Paint uses 48 with a 20 px
    /// icon). The slots don't drag the window (<see cref="CaptionContent"/>); the rest of the row does, and
    /// double-clicking it maximizes.
    /// </summary>
    public static Div CaptionBar(Window window, Theme theme, string? title, IconSource? icon, IIntoElement? leading = null,
        IIntoElement? trailing = null, float? height = null)
    {
        bool active = window.IsActive;
        float rowHeight = height ?? theme.Metrics.TitlebarHeight;
        float iconSize = rowHeight > 40 ? 20 : 16;
        Div row = DragStrip(Div().WithId("titlebar"), window)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(rowHeight))
            .FlexShrink0()
            .WFull()
            .Pl(Px(rowHeight > 40 ? 14 : 16))
            .TextSize(Px(12))
            .TextColor(active ? theme.Text : theme.TertiaryText);
        if (icon is { } glyph)
        {
            row = row.Child(Div().Flex().ItemsCenter().JustifyCenter().Size(Px(iconSize)).Mr(Px(rowHeight > 40 ? 10 : 16)).FlexShrink0()
                .Child(Controls.Icon(glyph, active ? theme.Accent : theme.TertiaryText, iconSize)));
        }
        if (leading is not null)
        {
            row = row.Child(Div().Flex().FlexRow().ItemsCenter().FlexShrink0().Child(CaptionContent(leading)));
        }
        if (title is not null)
        {
            row = row.Child(Div().FlexShrink().MinW0().Truncate().When(leading is not null, d => d.Ml(Px(16))).Child(title));
        }
        return row
            .Child(Div().Flex1())
            .When(trailing is not null, d => d.Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).Pr(Px(8)).Child(CaptionContent(trailing!))))
            .Child(CaptionButtons(window, theme).SelfStart());
    }

    /// <summary>The Windows minimize, maximize/restore and close buttons (46 × 32 each; close turns #C42B1C on hover).</summary>
    public static Div CaptionButtons(Window window, Theme theme, CaptionHighlight highlight = CaptionHighlight.None)
    {
        bool active = window.IsActive;
        Hsla glyph = active ? theme.Text : theme.TertiaryText;
        Hsla hover = theme.IsDark ? Theme.FromHex(0xffffff, 0.061f) : Theme.FromHex(0x000000, 0.037f);
        Hsla pressed = theme.IsDark ? Theme.FromHex(0xffffff, 0.042f) : Theme.FromHex(0x000000, 0.024f);
        Hsla closeRed = Theme.FromHex(0xc42b1c);

        Div Caption(string id, Symbol symbol, WindowControlArea area, Action<Window> action, bool close, bool forced)
        {
            string group = "caption-" + id;
            SvgElement icon = Controls.Icon(symbol, forced && close ? Hsla.White : glyph, 16);
            return Div()
                .WithId(id)
                .Group(group)
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .W(Px(CaptionButtonWidth))
                .H(Px(theme.Metrics.TitlebarHeight))
                .FlexShrink0()
                .WindowControlArea(area)
                .When(forced, d => d.Bg(close ? closeRed : hover))
                .When(!forced, d => d
                    .Hover(s => s.Bg(close ? closeRed : hover))
                    .Active(s => s.Bg(close ? closeRed.Opacity(0.9f) : pressed)))
                .OnClick((_, w, _) => action(w))
                .Child(close && !forced ? icon.GroupHover(group, s => s.TextColor(Hsla.White)) : icon);
        }

        return Div()
            .WithId("caption-buttons")
            .Flex()
            .FlexRow()
            .FlexShrink0()
            .Child(Caption("minimize", Symbol.CaptionMinimize, WindowControlArea.Min, w => w.Minimize(), false, highlight == CaptionHighlight.Minimize))
            .Child(Caption("maximize", window.IsMaximized ? Symbol.CaptionRestore : Symbol.CaptionMaximize, WindowControlArea.Max, w => w.Zoom(), false, highlight == CaptionHighlight.Maximize))
            .Child(Caption("close", Symbol.CaptionClose, WindowControlArea.Close, w => w.RequestClose(), true, highlight == CaptionHighlight.Close));
    }

    /// <summary>The close / minimize / zoom buttons (12 px circles, 8 px apart).</summary>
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
            .Child(Light("close", active ? Theme.FromHex(0xff5f57) : inactive, WindowControlArea.Close, (w, _) => w.RequestClose()))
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

public enum ContentCorner : byte
{
    Square,
    /// <summary>Rounded top-left, as next to a NavigationView pane.</summary>
    RoundedTopLeft,
}

/// <summary>Forces a caption button's hover look (for the gallery and screenshots).</summary>
public enum CaptionHighlight : byte
{
    None,
    Minimize,
    Maximize,
    Close,
}
