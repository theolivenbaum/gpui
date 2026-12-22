namespace Gpui.Samples.DatabaseExplorer;

/// <summary>Whether a button is the window's primary action (accent fill) or a plain bordered control.</summary>
public enum ButtonStyle : byte
{
    Plain,
    Primary,
}

/// <summary>macOS-style controls drawn with the shared theme tokens.</summary>
public static class Controls
{
    public const float ControlHeight = 26;

    /// <summary>A push button: optional icon, label, optional trailing shortcut hint.</summary>
    public static Div Button(ElementId id, Theme theme, string label, byte[]? icon, ButtonStyle style, Action<ClickEvent, Window, App> onClick,
        bool enabled = true, string? shortcut = null)
    {
        bool primary = style == ButtonStyle.Primary;
        Hsla foreground = primary ? theme.OnAccent : theme.Text;
        return Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .H(Px(ControlHeight))
            .Px(Px(10))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(primary ? theme.Accent : theme.Control)
            .When(!primary, d => d.Border1().BorderColor(theme.Border))
            .Shadow(theme.ControlShadow)
            .TextColor(foreground)
            .TextSize(Px(Theme.TextBody))
            .FontWeight(FontWeight.Medium)
            .When(!enabled, d => d.Opacity(0.5f))
            .When(enabled, d => d
                .CursorPointer()
                .Hover(s => s.Bg(primary ? theme.AccentHover : theme.ControlHover))
                .Active(s => s.Bg(primary ? theme.Accent : theme.ControlPressed))
                .OnClick(onClick))
            .When(icon is not null, d => d.Child(Icons.Icon(icon!, foreground, 13)))
            .Child(label)
            .When(shortcut is not null, d => d.Child(Div().TextSize(Px(Theme.TextSmall)).TextColor(foreground with { A = 0.7f }).FontWeight(FontWeight.Normal).Child(shortcut!)));
    }

    /// <summary>A borderless square icon button (sidebar header actions).</summary>
    public static Div IconButton(ElementId id, Theme theme, byte[] icon, Action<ClickEvent, Window, App> onClick) =>
        Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(22))
            .Rounded(Px(Theme.RadiusSmall))
            .CursorPointer()
            .Hover(s => s.Bg(theme.RowHover))
            .Active(s => s.Bg(theme.ControlPressed))
            .OnClick(onClick)
            .Child(Icons.Icon(icon, theme.SecondaryText, 14));

    /// <summary>A segmented control; <paramref name="onSelect"/> gets the clicked segment's index.</summary>
    public static Div Segmented(ElementId id, Theme theme, IReadOnlyList<string> labels, int selected, Action<int, Window, App> onSelect)
    {
        Div group = Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(24))
            .P(Px(2))
            .Gap(Px(2))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(theme.IsDark ? theme.Control with { A = 0.6f } : theme.ControlPressed with { A = 0.7f });
        for (int i = 0; i < labels.Count; i++)
        {
            int index = i;
            bool on = i == selected;
            group = group.Child(Div()
                .WithId(ElementId.Named("segment", (ulong)i))
                .Flex()
                .ItemsCenter()
                .H(Px(20))
                .Px(Px(10))
                .Rounded(Px(Theme.RadiusSmall))
                .TextSize(Px(12))
                .FontWeight(on ? FontWeight.Medium : FontWeight.Normal)
                .TextColor(on ? theme.Text : theme.SecondaryText)
                .When(on, d => d.Bg(theme.IsDark ? theme.ControlHover : theme.Control).Shadow(theme.ControlShadow))
                .When(!on, d => d.CursorPointer().Hover(s => s.TextColor(theme.Text)))
                .OnClick((_, w, app) => onSelect(index, w, app))
                .Child(labels[i]));
        }
        return group;
    }

    /// <summary>A text field frame around a single-line editor, with a focus ring when focused.</summary>
    public static Div Field(Theme theme, bool focused, IIntoElement content) =>
        Div()
            .Flex()
            .ItemsCenter()
            .H(Px(28))
            .Px(Px(8))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(theme.IsDark ? theme.Control with { A = 0.7f } : theme.Surface)
            .Border1()
            .BorderColor(focused ? theme.Accent : theme.Border)
            .Shadow(focused ? [new BoxShadow(theme.FocusRing, new Point<Pixels>(Px(0), Px(0)), Px(0), Px(3), false)] : theme.ControlShadow)
            .Child(content);
}
