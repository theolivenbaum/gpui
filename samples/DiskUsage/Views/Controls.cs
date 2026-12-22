namespace Gpui.Samples.DiskUsage;

/// <summary>The app's monochrome SF-Symbols-like icons (embedded SVGs under <c>icons/</c>).</summary>
public static class Icons
{
    public static SvgElement Icon(string name, Hsla color, float size = 16) =>
        Elements.Svg().Path($"icons/{name}.svg").Size(Px(size)).FlexShrink0().TextColor(color);
}

/// <summary>Small macOS-style controls built from the theme tokens.</summary>
public static class Controls
{
    /// <summary>A bordered toolbar button: an icon, optionally with a label.</summary>
    public static Div ToolbarButton(string id, Theme theme, string icon, string? label, bool enabled, Action<ClickEvent, Window, App> onClick, string? tooltip = null)
    {
        Hsla fg = enabled ? theme.Text : theme.TertiaryText;
        Div button = Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(5))
            .H(Px(26))
            .MinW(Px(28))
            .Px(Px(label is null ? 6 : 10))
            .RoundedMd()
            .Bg(theme.Control)
            .Border1()
            .BorderColor(theme.Border)
            .Shadow(theme.ControlShadow)
            .TextColor(fg)
            .TextSize(Px(Theme.TextBody))
            .WhitespaceNowrap()
            .FlexShrink0()
            .Child(Icons.Icon(icon, fg, 15))
            .When(label is not null, d => d.Child(label!));
        if (enabled)
        {
            button = button
                .Hover(s => s.Bg(theme.ControlHover))
                .Active(s => s.Bg(theme.ControlPressed))
                .OnMouseDown(MouseButton.Left, (_, w, _) => w.PreventDefault())
                .OnClick(onClick);
        }
        if (tooltip is not null)
        {
            button = button.Tooltip((_, _) => TooltipView(theme, tooltip));
        }
        return button;
    }

    /// <summary>A rounded label tooltip.</summary>
    public static Div TooltipView(Theme theme, string text) =>
        Div()
            .Px(Px(8))
            .Py(Px(4))
            .RoundedMd()
            .Bg(theme.Surface)
            .Border1()
            .BorderColor(theme.Border)
            .Shadow(theme.PopoverShadow)
            .TextColor(theme.Text)
            .TextSize(Px(Theme.TextSmall))
            .FontFamily(Theme.FontFamily)
            .Child(text);

    /// <summary>A segmented control: <paramref name="segments"/> (id, icon, label), the selected one raised.</summary>
    public static Div Segmented(string id, Theme theme, IReadOnlyList<(string Id, string Icon, string Label)> segments, int selected, Action<int, Window, App> onSelect)
    {
        Div control = Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(26))
            .P(Px(2))
            .Gap(Px(2))
            .RoundedMd()
            .Bg(theme.IsDark ? Theme.FromHex(0xffffff, 0.07f) : Theme.FromHex(0x000000, 0.06f))
            .FlexShrink0();
        for (int i = 0; i < segments.Count; i++)
        {
            int index = i;
            bool active = i == selected;
            (string segId, string icon, string label) = segments[i];
            Hsla fg = active ? theme.Text : theme.SecondaryText;
            control = control.Child(
                Div()
                    .WithId(segId)
                    .Flex()
                    .FlexRow()
                    .ItemsCenter()
                    .Gap(Px(5))
                    .H(Px(22))
                    .Px(Px(10))
                    .Rounded(Px(5))
                    .TextColor(fg)
                    .TextSize(Px(12))
                    .WhitespaceNowrap()
                    .When(active, d => d.Bg(theme.Control).Shadow(theme.ControlShadow).FontWeight(FontWeight.Medium))
                    .When(!active, d => d.Hover(s => s.Bg(theme.RowHover)))
                    .OnClick((_, w, cx) => onSelect(index, w, cx))
                    .Child(Icons.Icon(icon, fg, 14))
                    .Child(label));
        }
        return control;
    }
}
