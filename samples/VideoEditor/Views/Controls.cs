namespace Gpui.Samples.VideoEditor.Views;

public enum ButtonKind
{
    /// <summary>A bordered control (macOS push button).</summary>
    Bordered,
    /// <summary>The window's default action: accent fill.</summary>
    Primary,
    /// <summary>Borderless toolbar button: a fill only on hover.</summary>
    Plain,
    /// <summary>A bordered button with red text.</summary>
    Destructive,
}

/// <summary>Stateless macOS-like controls built from the shared theme tokens.</summary>
public static class Controls
{
    public const float ControlHeight = 26;

    public static Hsla Hex(uint rgb, float alpha = 1) => Theme.FromHex(rgb, alpha);

    public static Div Button(ElementId id, Theme theme, string? label, Action<ClickEvent, Window, App> onClick,
        Icon? icon = null, ButtonKind kind = ButtonKind.Bordered, bool disabled = false)
    {
        Hsla text = kind switch
        {
            ButtonKind.Primary => theme.OnAccent,
            ButtonKind.Destructive => theme.Red,
            ButtonKind.Bordered or ButtonKind.Plain => theme.Text,
        };
        Div button = Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(6))
            .H(Px(ControlHeight))
            .Px(Px(label is null ? 5 : 10))
            .Rounded(Px(Theme.RadiusMedium))
            .TextSize(Px(Theme.TextBody))
            .TextColor(text)
            .FlexShrink0()
            .WhitespaceNowrap();
        button = kind switch
        {
            ButtonKind.Primary => button.Bg(theme.Accent).Shadow(theme.ControlShadow).FontWeight(FontWeight.Medium)
                .When(!disabled, b => b.Hover(s => s.Bg(theme.AccentHover))),
            ButtonKind.Plain => button.When(!disabled, b => b.Hover(s => s.Bg(theme.RowHover)).Active(s => s.Bg(theme.ControlPressed))),
            ButtonKind.Bordered or ButtonKind.Destructive => button.Bg(theme.Control).Border1().BorderColor(theme.Border).Shadow(theme.ControlShadow)
                .When(!disabled, b => b.Hover(s => s.Bg(theme.ControlHover)).Active(s => s.Bg(theme.ControlPressed))),
        };
        if (icon is { } glyph)
        {
            button = button.Child(Icons.Of(glyph, text, 15));
        }
        if (label is not null)
        {
            button = button.Child(label);
        }
        return disabled ? button.Opacity(0.4f) : button.CursorPointer().OnClick(onClick);
    }

    /// <summary>A square borderless icon button (toolbar / transport).</summary>
    public static Div IconButton(ElementId id, Theme theme, Icon icon, Action<ClickEvent, Window, App> onClick,
        bool active = false, bool disabled = false, float size = 28, float iconSize = 16, Hsla? color = null)
    {
        Div button = Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(size))
            .FlexShrink0()
            .Rounded(Px(Theme.RadiusMedium))
            .When(active, b => b.Bg(theme.Accent.Opacity(theme.IsDark ? 0.25f : 0.12f)))
            .Child(Icons.Of(icon, active ? theme.Accent : color ?? theme.SecondaryText, iconSize));
        return disabled
            ? button.Opacity(0.35f)
            : button.CursorPointer().Hover(s => s.Bg(active ? theme.Accent.Opacity(theme.IsDark ? 0.32f : 0.18f) : theme.RowHover)).Active(s => s.Bg(theme.ControlPressed)).OnClick(onClick);
    }

    /// <summary>A macOS segmented control: equal segments in a recessed track, the selected one raised.</summary>
    public static Div Segmented<T>(string id, Theme theme, IReadOnlyList<(T Value, string Label)> items, T selected,
        Action<T, Window, App> onSelect, Func<T, bool>? enabled = null) where T : notnull
    {
        Div track = Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .H(Px(ControlHeight))
            .P(Px(2))
            .Gap(Px(2))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(theme.IsDark ? Hex(0x000000, 0.25f) : Hex(0x000000, 0.06f));
        for (int i = 0; i < items.Count; i++)
        {
            (T value, string label) = items[i];
            bool isSelected = EqualityComparer<T>.Default.Equals(value, selected);
            bool isEnabled = enabled?.Invoke(value) ?? true;
            Div segment = Div()
                .WithId(ElementId.Named(id + "-segment", (ulong)i))
                .Flex()
                .Flex1()
                .ItemsCenter()
                .JustifyCenter()
                .Px(Px(10))
                .Rounded(Px(Theme.RadiusSmall))
                .TextSize(Px(12))
                .WhitespaceNowrap()
                .TextColor(isSelected ? theme.Text : theme.SecondaryText)
                .When(isSelected, s => s.Bg(theme.IsDark ? theme.ControlHover : theme.Control).Shadow(theme.ControlShadow).FontWeight(FontWeight.Medium))
                .Child(label);
            if (!isEnabled)
            {
                segment = segment.Opacity(0.4f);
            }
            else if (!isSelected)
            {
                segment = segment.CursorPointer().Hover(s => s.TextColor(theme.Text)).OnClick((_, w, cx) => onSelect(value, w, cx));
            }
            track = track.Child(segment);
        }
        return track;
    }

    /// <summary>The look of a slider: a thin track filled up to <paramref name="fraction"/> and a round white thumb.</summary>
    public static Div SliderTrack(Theme theme, double fraction, bool dragging)
    {
        float f = (float)Math.Clamp(fraction, 0, 1);
        return Div()
            .Relative()
            .WFull()
            .H(Px(18))
            .Child(Div().Absolute().Left(Px(0)).Right(Px(0)).Top(Px(7)).H(Px(4)).RoundedFull()
                .Bg(theme.IsDark ? Hex(0xffffff, 0.14f) : Hex(0x000000, 0.10f)))
            .Child(Div().Absolute().Left(Px(0)).Top(Px(7)).H(Px(4)).RoundedFull().Bg(theme.Accent).W(Relative(f)))
            .Child(Div().Absolute().Top(Px(0)).Left(Relative(f)).Ml(Px(-9)).Size(Px(18)).RoundedFull()
                .Bg(dragging ? Hex(0xf2f2f2) : Hex(0xffffff))
                .Border1().BorderColor(theme.IsDark ? Hex(0x000000, 0.3f) : Hex(0x000000, 0.12f))
                .Shadow([new(Hex(0x000000, 0.22f), new Point<Pixels>(Px(0), Px(1)), Px(3), Px(0), false)]));
    }

    /// <summary>A round color swatch; <paramref name="second"/> makes it a gradient swatch.</summary>
    public static Div Swatch(ElementId id, Theme theme, uint color, uint? second, bool selected, Action<ClickEvent, Window, App> onClick)
    {
        Background fill = second is { } b
            ? LinearGradient(135, LinearColorStop(Hex(color), 0), LinearColorStop(Hex(b), 1))
            : SolidBackground(Hex(color));
        return Div()
            .WithId(id)
            .Size(Px(24))
            .FlexShrink0()
            .RoundedFull()
            .P(Px(2))
            .Border2()
            .BorderColor(selected ? theme.Accent : Hex(0x000000, 0))
            .CursorPointer()
            .OnClick(onClick)
            .Child(Div().SizeFull().RoundedFull().Bg(fill).Border1().BorderColor(theme.IsDark ? Hex(0xffffff, 0.22f) : Hex(0x000000, 0.12f)));
    }

    /// <summary>An 11 px all-caps section header in the tertiary color.</summary>
    public static Div SectionHeader(Theme theme, string text) =>
        Div().TextSize(Px(Theme.TextSmall)).FontWeight(FontWeight.Semibold).TextColor(theme.TertiaryText).Child(text.ToUpperInvariant());

    /// <summary>A hairline.</summary>
    public static Div Separator(Theme theme, bool vertical = false) =>
        vertical ? Div().W(Px(1)).H(Px(18)).Bg(theme.Separator).FlexShrink0() : Div().H(Px(1)).WFull().Bg(theme.Separator).FlexShrink0();
}
