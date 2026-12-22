namespace Gpui.Samples.FileExplorer;

/// <summary>Small macOS-style building blocks used by the browser's views.</summary>
internal static class Controls
{
    /// <summary>A monochrome icon tinted with <paramref name="color"/>.</summary>
    public static SvgElement Icon(string path, float size, Hsla color) =>
        Elements.Svg().Path(path).Size(Px(size)).FlexShrink0().TextColor(color);

    /// <summary>A borderless toolbar button (28 × 28, hover fill) holding an icon.</summary>
    public static Div ToolbarButton(string id, string icon, Theme theme, bool enabled, Action<ClickEvent, Window, App> onClick, string? tooltip = null) =>
        Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(28))
            .FlexShrink0()
            .Rounded(Px(Theme.RadiusMedium))
            .When(enabled, d => d
                .Hover(s => s.Bg(theme.ControlHover))
                .Active(s => s.Bg(theme.ControlPressed))
                .OnClick(onClick))
            .When(tooltip is not null, d => d.Tooltip((_, _) => TooltipView(tooltip!, theme)))
            .Child(Icon(icon, 16, enabled ? theme.SecondaryText : theme.TertiaryText.Opacity(0.6f)));

    /// <summary>A small tooltip bubble.</summary>
    public static Div TooltipView(string text, Theme theme) =>
        Div()
            .Px(Px(8))
            .Py(Px(4))
            .Bg(theme.Surface)
            .TextColor(theme.Text)
            .TextSize(Px(Theme.TextSmall))
            .FontFamily(Theme.FontFamily)
            .Rounded(Px(Theme.RadiusSmall))
            .Border1()
            .BorderColor(theme.Separator)
            .Shadow(theme.PopoverShadow)
            .Child(text);

    /// <summary>A push button (26 px, 7 px radius): plain on <see cref="Theme.Control"/>, or filled for the default action.</summary>
    public static Div PushButton(string id, string label, Theme theme, ButtonStyle style, Action<ClickEvent, Window, App> onClick)
    {
        (Hsla bg, Hsla hover, Hsla text) = style switch
        {
            ButtonStyle.Plain => (theme.Control, theme.ControlHover, theme.Text),
            ButtonStyle.Default => (theme.Accent, theme.AccentHover, theme.OnAccent),
            ButtonStyle.Destructive => (theme.Red, theme.Red.Opacity(0.85f), theme.OnAccent),
        };
        return Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .H(Px(26))
            .MinW(Px(76))
            .Px(Px(14))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(bg)
            .When(style == ButtonStyle.Plain, d => d.Border1().BorderColor(theme.Border))
            .Shadow(theme.ControlShadow)
            .TextColor(text)
            .TextSize(Px(Theme.TextBody))
            .FontWeight(style == ButtonStyle.Plain ? FontWeight.Normal : FontWeight.Medium)
            .Hover(s => s.Bg(hover))
            .OnClick(onClick)
            .Child(label);
    }
}

internal enum ButtonStyle
{
    Plain,
    Default,
    Destructive,
}
