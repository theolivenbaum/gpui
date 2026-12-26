namespace Gpui.Samples.Ui;

public enum CheckState : byte
{
    Unchecked,
    Checked,
    /// <summary>Some but not all of what it controls is on (a dash).</summary>
    Mixed,
}

/// <summary>One segment of <see cref="Controls.Segmented{T}"/>: its value, a label and/or an icon.</summary>
public readonly record struct Segment<T>(T Value, string? Label, IconSource? Icon = null, bool Enabled = true);

public enum SegmentedWidth : byte
{
    /// <summary>Segments as wide as their labels.</summary>
    Hug,
    /// <summary>Equal segments filling the control's width.</summary>
    Fill,
}

public static partial class Controls
{
    private const string ToggleGroup = "ui-toggle";
    private const string CheckGroup = "ui-check";

    // ---- Switch -------------------------------------------------------------------------------------------------

    /// <summary>
    /// An on/off switch with an optional label to its right: macOS's accent capsule with a white knob, or Fluent's
    /// ToggleSwitch (an outlined pill whose dot grows on hover and fills with the accent when on).
    /// </summary>
    public static Div Toggle(ElementId id, Theme theme, bool on, Action<bool, Window, App>? onChange, string? label = null,
        ControlState state = ControlState.Normal)
    {
        bool disabled = state == ControlState.Disabled;
        Div track;
        if (theme.IsWindows)
        {
            // 40 × 20 pill; the 12 px dot sits 4 px from the end, 14 px on hover, 17 × 14 while pressed.
            Hsla dot = disabled ? theme.DisabledText : on ? theme.OnAccent : theme.SecondaryText;
            Div knob = Div().Size(Px(12)).RoundedFull().Bg(dot).Mx(Px(4))
                .When(!disabled && state is ControlState.Normal or ControlState.Focused, d => d
                    .GroupHover(ToggleGroup, s => s.Size(Px(14)).Mx(Px(3)))
                    .GroupActive(ToggleGroup, s => s.W(Px(17)).H(Px(14)).Mx(Px(on ? 0 : 3)).Ml(Px(on ? 0 : 3))));
            if (state is ControlState.Hovered or ControlState.Pressed)
            {
                knob = knob.Size(Px(14)).Mx(Px(3));
                if (state == ControlState.Pressed)
                {
                    knob = knob.W(Px(17));
                }
            }
            track = Div()
                .Flex()
                .ItemsCenter()
                .When(on, d => d.JustifyEnd())
                .W(Px(40))
                .H(Px(20))
                .FlexShrink0()
                .RoundedFull()
                .When(on, d => d.Bg(disabled ? theme.DisabledText : theme.Accent))
                .When(!on, d => d.Bg(theme.Recess).Border1().BorderColor(disabled ? theme.DisabledText : theme.StrongBorder))
                .When(!disabled && state is ControlState.Normal or ControlState.Focused, d => d
                    .GroupHover(ToggleGroup, s => s.Bg(on ? theme.AccentHover : theme.IsDark ? Theme.FromHex(0xffffff, 0.06f) : Theme.FromHex(0x000000, 0.057f))))
                .When(state is ControlState.Hovered or ControlState.Pressed, d => d.Bg(on ? theme.AccentHover : theme.RowHover))
                .WithFocusRing(theme, state, 10)
                .Child(knob);
        }
        else
        {
            // macOS: 32 × 18 capsule, a 16 px knob inset 1 px.
            Hsla offFill = theme.IsDark ? Theme.FromHex(0xffffff, 0.16f) : Theme.FromHex(0x000000, 0.09f);
            track = Div()
                .Flex()
                .ItemsCenter()
                .When(on, d => d.JustifyEnd())
                .W(Px(32))
                .H(Px(18))
                .P(Px(1))
                .FlexShrink0()
                .RoundedFull()
                .Bg(on ? theme.Accent : offFill)
                .When(!on, d => d.Shadow([new(Theme.FromHex(0x000000, theme.IsDark ? 0.2f : 0.06f), new Point<Pixels>(Px(0), Px(0)), Px(0), Px(0.5f), false)]))
                .When(disabled, d => d.Opacity(0.45f))
                .When(state == ControlState.Pressed, d => d.Bg(on ? theme.AccentPressed : offFill.Opacity(1.4f)))
                .WithFocusRing(theme, state, 9)
                .Child(Div().Size(Px(16)).RoundedFull().Bg(theme.IsDark ? Theme.FromHex(0xe8e8ed) : Hsla.White).Shadow(theme.KnobShadow)
                    .When(state == ControlState.Pressed, d => d.W(Px(19))));
        }
        Div control = Div()
            .WithId(id)
            .Group(ToggleGroup)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(theme.IsWindows ? 12 : 8))
            .FlexShrink0()
            .Child(track)
            .When(label is not null, d => d.Child(Div().TextColor(disabled ? theme.DisabledText : theme.Text).Child(label!)));
        if (!disabled && onChange is not null)
        {
            control = control.OnClick((_, w, cx) => onChange(!on, w, cx));
        }
        return control;
    }

    // ---- Checkbox and radio button -----------------------------------------------------------------------------

    /// <summary>A checkbox with an optional label: macOS's 14 px box, or Fluent's 20 px box with a 4 px radius.</summary>
    public static Div Checkbox(ElementId id, Theme theme, CheckState check, string? label, Action<Window, App>? onToggle,
        ControlState state = ControlState.Normal)
    {
        bool win = theme.IsWindows;
        bool disabled = state == ControlState.Disabled;
        bool on = check != CheckState.Unchecked;
        float size = win ? 20 : 14;
        Hsla fill = disabled ? (win ? theme.DisabledText : theme.Accent.Opacity(0.5f)) : theme.Accent;
        Div box = Div()
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(size))
            .FlexShrink0()
            .Rounded(Px(win ? 4 : 4))
            .When(on, d => d.Bg(fill).Shadow(win ? [] : theme.ControlShadow))
            .When(!on && win, d => d.Bg(theme.Recess).Border1().BorderColor(disabled ? theme.DisabledText : theme.StrongBorder))
            .When(!on && !win, d => d.Bg(theme.Control).Border1().BorderColor(theme.Border).Shadow(theme.ControlShadow))
            .When(disabled && !win, d => d.Opacity(0.5f))
            .When(!disabled && state is ControlState.Normal or ControlState.Focused, d => d
                .GroupHover(CheckGroup, s => s.Bg(on ? theme.AccentHover : win ? theme.RowHover : theme.ControlHover))
                .GroupActive(CheckGroup, s => s.Bg(on ? theme.AccentPressed : theme.ControlPressed)))
            .When(state == ControlState.Hovered, d => d.Bg(on ? theme.AccentHover : win ? theme.RowHover : theme.ControlHover))
            .When(state == ControlState.Pressed, d => d.Bg(on ? theme.AccentPressed : theme.ControlPressed))
            .WithFocusRing(theme, state, 4);
        if (check == CheckState.Checked)
        {
            box = box.Child(Icon(Symbol.Check, theme.OnAccent, win ? 14 : 12));
        }
        else if (check == CheckState.Mixed)
        {
            box = box.Child(Div().W(Px(win ? 10 : 8)).H(Px(win ? 1.5f : 2)).RoundedFull().Bg(theme.OnAccent));
        }
        Div control = Div()
            .WithId(id)
            .Group(CheckGroup)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(win ? 8 : 6))
            .FlexShrink0()
            .Child(box)
            .When(label is not null, d => d.Child(Div().TextColor(disabled ? theme.DisabledText : theme.Text).Child(label!)));
        if (!disabled && onToggle is not null)
        {
            control = control.OnClick((_, w, cx) => onToggle(w, cx));
        }
        return control;
    }

    /// <summary>A radio button with a label: one choice of several.</summary>
    public static Div RadioButton(ElementId id, Theme theme, bool selected, string label, Action<Window, App>? onSelect,
        ControlState state = ControlState.Normal)
    {
        bool win = theme.IsWindows;
        bool disabled = state == ControlState.Disabled;
        float size = win ? 20 : 14;
        Hsla fill = disabled ? (win ? theme.DisabledText : theme.Accent.Opacity(0.5f)) : theme.Accent;
        float dot = win ? (state is ControlState.Hovered ? 14 : state is ControlState.Pressed ? 10 : 12) : 6;
        Div ring = Div()
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(size))
            .FlexShrink0()
            .RoundedFull()
            .When(selected, d => d.Bg(fill))
            .When(!selected && win, d => d.Bg(theme.Recess).Border1().BorderColor(disabled ? theme.DisabledText : theme.StrongBorder))
            .When(!selected && !win, d => d.Bg(theme.Control).Border1().BorderColor(theme.Border).Shadow(theme.ControlShadow))
            .When(disabled && !win, d => d.Opacity(0.5f))
            .When(!disabled && !selected && state is ControlState.Normal or ControlState.Focused, d => d
                .GroupHover(CheckGroup, s => s.Bg(win ? theme.RowHover : theme.ControlHover)))
            .When(!selected && state is ControlState.Hovered or ControlState.Pressed, d => d.Bg(win ? theme.RowHover : theme.ControlHover))
            .WithFocusRing(theme, state, size / 2)
            .When(selected, d => d.Child(Div().Size(Px(dot)).RoundedFull().Bg(win ? theme.OnAccent : Hsla.White)
                .When(win && !disabled && state is ControlState.Normal or ControlState.Focused, k => k
                    .GroupHover(CheckGroup, s => s.Size(Px(14)))
                    .GroupActive(CheckGroup, s => s.Size(Px(10))))));
        Div control = Div()
            .WithId(id)
            .Group(CheckGroup)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(win ? 8 : 6))
            .FlexShrink0()
            .Child(ring)
            .Child(Div().TextColor(disabled ? theme.DisabledText : theme.Text).Child(label));
        if (!disabled && !selected && onSelect is not null)
        {
            control = control.OnClick((_, w, cx) => onSelect(w, cx));
        }
        return control;
    }

    // ---- Segmented control -------------------------------------------------------------------------------------

    /// <summary>
    /// A segmented control picking one of <paramref name="segments"/>: macOS's recessed track with the selected segment
    /// raised, or a Fluent segmented control (a bordered track; the selected segment raised with an accent pill below
    /// its label).
    /// </summary>
    public static Div Segmented<T>(ElementId id, Theme theme, IReadOnlyList<Segment<T>> segments, T selected, Action<T, Window, App>? onSelect,
        SegmentedWidth width = SegmentedWidth.Hug, ControlState state = ControlState.Normal, ControlSize size = ControlSize.Regular)
    {
        bool win = theme.IsWindows;
        bool disabled = state == ControlState.Disabled;
        float height = size == ControlSize.Small ? theme.Metrics.SmallControlHeight : theme.Metrics.ControlHeight;
        Div track = Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .H(Px(height))
            .P(Px(win ? 2 : 2))
            .Gap(Px(win ? 2 : 2))
            .Rounded(Px(theme.Metrics.ControlRadius))
            .Bg(win ? theme.Recess : theme.IsDark ? Theme.FromHex(0x000000, 0.25f) : Theme.FromHex(0x000000, 0.06f))
            .When(win, d => d.Border1().BorderColor(theme.Border))
            .When(width == SegmentedWidth.Fill, d => d.WFull())
            .When(width == SegmentedWidth.Hug, d => d.FlexShrink0())
            .When(disabled, d => d.Opacity(0.5f));
        EqualityComparer<T> comparer = EqualityComparer<T>.Default;
        for (int i = 0; i < segments.Count; i++)
        {
            Segment<T> segment = segments[i];
            bool on = comparer.Equals(segment.Value, selected);
            bool enabled = segment.Enabled && !disabled;
            Hsla fg = !enabled ? theme.DisabledText : on ? theme.Text : theme.SecondaryText;
            T value = segment.Value;
            Div item = Div()
                .WithId(i)
                .Relative()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .JustifyCenter()
                .Gap(Px(5))
                .HFull()
                .Px(Px(win ? 12 : 10))
                .Rounded(Px(win ? 3 : theme.Metrics.SmallRadius))
                .TextSize(Px(win ? (size == ControlSize.Small ? 12 : 14) : 12))
                .TextColor(fg)
                .WhitespaceNowrap()
                .When(width == SegmentedWidth.Fill, d => d.Flex1().MinW0())
                .When(on, d => d
                    .Bg(win ? theme.Control.WithAlpha(theme.IsDark ? 0.083f : 1) : theme.IsDark ? theme.ControlHover : theme.Control)
                    .Shadow(theme.ControlShadow)
                    .When(win, s => s.Border1().BorderColor(theme.Border))
                    .When(!win, s => s.FontWeight(FontWeight.Medium)))
                .When(!on && enabled, d => d.Interactive(state == ControlState.Disabled ? ControlState.Disabled : ControlState.Normal,
                    s => s.Bg(win ? theme.RowHover : Hsla.TransparentBlack).TextColor(theme.Text),
                    s => s.TextColor(theme.SecondaryText)));
            if (segment.Icon is { } icon)
            {
                item = item.Child(Icon(icon, fg, 14));
            }
            if (segment.Label is { } label)
            {
                item = item.Child(label);
            }
            if (on && win)
            {
                // Fluent's selection pill: 16 × 3 accent, centered under the label.
                item = item.Child(Div().Absolute().Bottom(Px(1)).Left(Px(0)).Right(Px(0)).Flex().JustifyCenter()
                    .Child(Div().W(Px(16)).H(Px(3)).RoundedFull().Bg(enabled ? theme.Accent : theme.DisabledText)));
            }
            if (enabled && !on && onSelect is not null)
            {
                item = item.OnClick((_, w, cx) => onSelect(value, w, cx));
            }
            track = track.Child(item);
        }
        return track;
    }

    /// <summary>
    /// Text tabs over a page: on Windows a Fluent Pivot / SelectorBar (plain text items, the selected one in the primary
    /// text color and semibold over a 16 × 3 accent pill, a subtle fill on hover); on macOS, where an inspector or
    /// settings pane switches pages with a segmented control, <see cref="Segmented{T}"/> with the same
    /// <paramref name="tabs"/> and <paramref name="width"/>. The caller places it (padding, a hairline below).
    /// </summary>
    public static Div Pivot<T>(ElementId id, Theme theme, IReadOnlyList<Segment<T>> tabs, T selected, Action<T, Window, App>? onSelect,
        SegmentedWidth width = SegmentedWidth.Hug, ControlState state = ControlState.Normal)
    {
        if (!theme.IsWindows)
        {
            return Segmented(id, theme, tabs, selected, onSelect, width, state);
        }
        bool disabled = state == ControlState.Disabled;
        Div row = Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(4))
            .H(Px(40))
            .When(width == SegmentedWidth.Fill, d => d.WFull())
            .When(width == SegmentedWidth.Hug, d => d.FlexShrink0());
        EqualityComparer<T> comparer = EqualityComparer<T>.Default;
        for (int i = 0; i < tabs.Count; i++)
        {
            Segment<T> tab = tabs[i];
            bool on = comparer.Equals(tab.Value, selected);
            bool enabled = tab.Enabled && !disabled;
            Hsla fg = !enabled ? theme.DisabledText : on ? theme.Text : theme.SecondaryText;
            T value = tab.Value;
            Div item = Div()
                .WithId(i)
                .Relative()
                .Flex()
                .FlexRow()
                .ItemsCenter()
                .JustifyCenter()
                .Gap(Px(8))
                .H(Px(36))
                .Px(Px(12))
                .Rounded(Px(theme.Metrics.SmallRadius))
                .TextSize(Px(theme.Metrics.BodyText))
                .TextColor(fg)
                .WhitespaceNowrap()
                .When(width == SegmentedWidth.Fill, d => d.Flex1().MinW0())
                .When(on, d => d.FontWeight(FontWeight.Semibold))
                .When(!on && enabled, d => d.Interactive(state, s => s.Bg(theme.RowHover).TextColor(theme.Text), s => s.Bg(theme.RowHover.Opacity(0.7f)).TextColor(theme.TertiaryText)));
            if (tab.Icon is { } icon)
            {
                item = item.Child(Icon(icon, fg, 16));
            }
            if (tab.Label is { } label)
            {
                item = item.Child(label);
            }
            if (on)
            {
                item = item.Child(Div().Absolute().Bottom(Px(0)).Left(Px(0)).Right(Px(0)).Flex().JustifyCenter()
                    .Child(Div().W(Px(16)).H(Px(3)).RoundedFull().Bg(enabled ? theme.Accent : theme.DisabledText)));
            }
            if (enabled && !on && onSelect is not null)
            {
                item = item.OnClick((_, w, cx) => onSelect(value, w, cx));
            }
            row = row.Child(item);
        }
        return row;
    }

    // ---- Progress -------------------------------------------------------------------------------------------------

    /// <summary>
    /// A progress bar: <paramref name="value"/> in 0–1, or null for an indeterminate bar whose moving segment is placed
    /// by <paramref name="phase"/> (0–1; advance it from a timer). macOS: a 6 px rounded track; Fluent: a 3 px accent bar
    /// on a 1 px track.
    /// </summary>
    public static Div ProgressBar(Theme theme, double? value, double phase = 0, ControlState state = ControlState.Normal)
    {
        bool win = theme.IsWindows;
        Hsla fill = state == ControlState.Disabled ? theme.DisabledText : theme.Accent;
        float barHeight = win ? 3 : 6;
        Div bar = Div().Absolute().Top(Px(0)).H(Px(barHeight)).RoundedFull().Bg(fill);
        if (value is { } v)
        {
            float f = (float)Math.Clamp(v, 0, 1);
            bar = bar.Left(Px(0)).W(Relative(f)).MinW(Px(f > 0 ? barHeight : 0));
        }
        else
        {
            float p = (float)(phase - Math.Floor(phase));
            bar = bar.Left(Relative(p * 0.7f)).W(Relative(0.3f));
        }
        return Div()
            .Relative()
            .WFull()
            .H(Px(barHeight))
            .FlexShrink0()
            .OverflowHidden()
            .RoundedFull()
            .Child(win
                ? Div().Absolute().Left(Px(0)).Right(Px(0)).Top(Px(1)).H(Px(1)).Bg(theme.StrongBorder.Opacity(theme.IsDark ? 0.7f : 0.8f))
                : Div().Absolute().Inset0().RoundedFull().Bg(theme.Track))
            .Child(bar);
    }
}
