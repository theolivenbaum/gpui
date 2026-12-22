namespace Gpui.Samples.Ui;

/// <summary>
/// How a control is drawn. <see cref="Normal"/> is the live control (hover and press styles follow the mouse); the
/// others force a look, for disabled controls and for the gallery and screenshots of a state.
/// </summary>
public enum ControlState : byte
{
    Normal,
    Hovered,
    Pressed,
    /// <summary>Drawn with the keyboard focus ring (and still interactive).</summary>
    Focused,
    Disabled,
}

public enum ControlSize : byte
{
    Small,
    Regular,
    Large,
}

public enum ButtonKind : byte
{
    /// <summary>A bordered push button (macOS push button, Fluent standard button).</summary>
    Bordered,
    /// <summary>The default action: accent fill (Fluent accent button).</summary>
    Primary,
    /// <summary>Borderless: a fill only on hover (Fluent subtle button).</summary>
    Plain,
    /// <summary>A bordered button with a red label (macOS destructive action).</summary>
    Destructive,
    /// <summary>A red-filled button for a confirmed destructive action.</summary>
    DestructivePrimary,
    /// <summary>A toolbar button: bordered on macOS, a subtle AppBarButton in a Windows command bar.</summary>
    Toolbar,
}

/// <summary>
/// The shared sample controls, drawn from <see cref="Theme"/> tokens in the macOS or Windows 11 style. Every builder is
/// stateless: it returns a <see cref="Div"/> for the current frame, and state lives in the view (selected values,
/// <see cref="SliderDrag"/>, <see cref="TextField"/> entities, focus handles). Callbacks take <c>(Window, App)</c>;
/// wrap a view method with <c>cx.Listener</c> or <c>cx.Entity.Update(app, ...)</c>.
/// </summary>
public static partial class Controls
{
    /// <summary>Binds the shared controls' keys: the text field's editing keys and the sheet's Return/Escape.</summary>
    public static void BindKeys(App cx)
    {
        TextField.BindKeys(cx);
        cx.BindKeys(
            KeyBinding.Create("enter", new SheetConfirm(), SheetContext),
            KeyBinding.Create("escape", new SheetCancel(), SheetContext));
    }

    /// <summary>A monochrome icon <paramref name="size"/> px square, tinted <paramref name="color"/>.</summary>
    public static SvgElement Icon(IconSource icon, Hsla color, float size = 16) => icon.Element(color, size);

    /// <summary>
    /// Applies <paramref name="hover"/> and <paramref name="pressed"/> as live hover/press styles in
    /// <see cref="ControlState.Normal"/> and <see cref="ControlState.Focused"/>, or as the static look for the forced
    /// states. Disabled controls get neither.
    /// </summary>
    public static Div Interactive(this Div div, ControlState state, Action<StyleRefinement> hover, Action<StyleRefinement> pressed)
    {
        switch (state)
        {
            case ControlState.Normal or ControlState.Focused:
                return div.Hover(hover).Active(pressed);
            case ControlState.Hovered:
                hover(div.Style);
                return div;
            case ControlState.Pressed:
                hover(div.Style);
                pressed(div.Style);
                return div;
            case ControlState.Disabled:
                return div;
        }
        return div;
    }

    /// <summary>Applies <paramref name="f"/> to a style refinement only if <paramref name="condition"/> holds (like <see cref="Div.When"/>).</summary>
    public static StyleRefinement When(this StyleRefinement style, bool condition, Func<StyleRefinement, StyleRefinement> f) =>
        condition ? f(style) : style;

    /// <summary>The keyboard focus ring: a 3 px accent halo on macOS, Fluent's 2 px outer stroke on Windows.</summary>
    public static BoxShadow[] FocusShadow(Theme theme, BoxShadow[]? under = null) =>
        theme.IsWindows
            ? [new(theme.FocusRing, new Point<Pixels>(Px(0), Px(0)), Px(0), Px(2), false), .. under ?? []]
            : [new(theme.FocusRing, new Point<Pixels>(Px(0), Px(0)), Px(0), Px(3), false), .. under ?? []];

    /// <summary>
    /// The keyboard focus ring as an overlay around its parent (make the parent <c>.Relative()</c>): a 3 px accent halo
    /// on macOS, Fluent's 2 px outer stroke 1 px off the control on Windows. Unlike a shadow, it leaves translucent
    /// controls' fills alone. <paramref name="radius"/> is the parent's corner radius.
    /// </summary>
    public static Div FocusRing(Theme theme, float radius)
    {
        float offset = 3, width = theme.IsWindows ? 2 : 3;
        return Div().Absolute().Top(Px(-offset)).Left(Px(-offset)).Right(Px(-offset)).Bottom(Px(-offset))
            .Rounded(Px(radius + offset)).BorderW(Px(width)).BorderColor(theme.FocusRing);
    }

    /// <summary>Adds <see cref="FocusRing"/> to <paramref name="div"/> (made relative) when <paramref name="state"/> is Focused.</summary>
    public static Div WithFocusRing(this Div div, Theme theme, ControlState state, float radius) =>
        state == ControlState.Focused ? div.Relative().Child(FocusRing(theme, radius)) : div;

    /// <summary>Shows a themed <see cref="Tooltip"/> with <paramref name="text"/> (and a dimmer shortcut) on hover. Needs an id.</summary>
    public static Div WithTooltip(this Div div, Theme theme, string text, string? shortcut = null) =>
        div.Tooltip((_, _) => Tooltip(theme, text, shortcut));

    /// <summary>The platform's name for a shortcut written <c>Ctrl+…</c>: ⌘ on macOS, Ctrl elsewhere.</summary>
    public static string Shortcut(string keys) =>
        OperatingSystem.IsMacOS()
            ? keys.Replace("Ctrl+Shift+", "⇧⌘", StringComparison.Ordinal).Replace("Ctrl+", "⌘", StringComparison.Ordinal)
            : keys;

    private static float Height(Theme theme, ControlSize size) => size switch
    {
        ControlSize.Small => theme.Metrics.SmallControlHeight,
        ControlSize.Regular => theme.Metrics.ControlHeight,
        ControlSize.Large => theme.Metrics.LargeControlHeight,
    };

    private static float LabelSize(Theme theme, ControlSize size) => size switch
    {
        ControlSize.Small => theme.IsWindows ? 12 : 12,
        ControlSize.Regular or ControlSize.Large => theme.Metrics.BodyText,
    };

    // ---- Buttons ----------------------------------------------------------------------------------------------

    /// <summary>
    /// A push button: an optional icon, the label (or none for an icon-only bordered button) and an optional dim
    /// shortcut hint. <paramref name="onClick"/> is ignored when <paramref name="state"/> is Disabled.
    /// </summary>
    public static Div Button(ElementId id, Theme theme, string? label, Action<ClickEvent, Window, App>? onClick,
        IconSource? icon = null, ButtonKind kind = ButtonKind.Bordered, ControlSize size = ControlSize.Regular,
        ControlState state = ControlState.Normal, string? shortcut = null, string? tooltip = null)
    {
        bool win = theme.IsWindows;
        bool disabled = state == ControlState.Disabled;
        float height = Height(theme, size);
        if (kind == ButtonKind.Toolbar && !win)
        {
            height = Math.Min(height, 26);
        }
        bool filled = kind is ButtonKind.Primary or ButtonKind.DestructivePrimary;
        bool subtle = kind == ButtonKind.Plain || (kind == ButtonKind.Toolbar && win);
        Hsla fill = kind == ButtonKind.DestructivePrimary ? (win ? theme.Red : theme.Red) : theme.Accent;
        Hsla text = kind switch
        {
            ButtonKind.Primary => theme.OnAccent,
            ButtonKind.DestructivePrimary => win && theme.IsDark ? Hsla.Black : Hsla.White,
            ButtonKind.Destructive => theme.Red,
            ButtonKind.Bordered or ButtonKind.Plain or ButtonKind.Toolbar => theme.Text,
        };
        if (disabled)
        {
            text = filled && win ? (theme.IsDark ? Theme.FromHex(0xffffff, 0.53f) : Hsla.White) : theme.DisabledText;
        }
        float padding = label is null ? 0 : size switch
        {
            ControlSize.Small => win ? 8 : 8,
            ControlSize.Regular => win ? 12 : 10,
            ControlSize.Large => win ? 16 : 14,
        };
        Div button = Div()
            .WithId(id)
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .JustifyCenter()
            .Gap(Px(win ? 8 : 6))
            .H(Px(height))
            .MinW(Px(label is null ? height : win && size != ControlSize.Small && kind != ButtonKind.Toolbar ? 80 : 0))
            .Px(Px(padding))
            .Rounded(Px(size == ControlSize.Small ? theme.Metrics.SmallRadius : theme.Metrics.ControlRadius))
            .TextSize(Px(LabelSize(theme, size)))
            .TextColor(text)
            .FlexShrink0()
            .WhitespaceNowrap()
            .When(filled && !win, d => d.FontWeight(FontWeight.Medium));

        if (filled)
        {
            Hsla rest = disabled ? (win ? (theme.IsDark ? Theme.FromHex(0xffffff, 0.16f) : Theme.FromHex(0x000000, 0.22f)) : fill.Opacity(0.5f)) : fill;
            Hsla hover = kind == ButtonKind.DestructivePrimary ? fill.Opacity(0.9f) : theme.AccentHover;
            Hsla pressed = kind == ButtonKind.DestructivePrimary ? fill.Opacity(0.8f) : theme.AccentPressed;
            button = button.Bg(rest).When(!disabled, d => d.Shadow(theme.AccentControlShadow))
                .Interactive(state, s => s.Bg(hover), s => s.Bg(pressed).When(win, p => p.TextColor(text.Opacity(0.8f))));
        }
        else if (subtle)
        {
            button = button.Interactive(state, s => s.Bg(theme.RowHover),
                s => s.Bg(win ? theme.RowHover.Opacity(0.65f) : theme.ControlPressed).When(win, p => p.TextColor(theme.SecondaryText)));
        }
        else
        {
            button = button
                .Bg(disabled && win ? theme.ControlPressed : theme.Control)
                .Border1()
                .BorderColor(theme.Border)
                .When(!disabled, d => d.Shadow(theme.ControlShadow))
                .Interactive(state, s => s.Bg(theme.ControlHover),
                    s => s.Bg(theme.ControlPressed).When(win, p => p.TextColor(kind == ButtonKind.Destructive ? theme.Red.Opacity(0.8f) : theme.SecondaryText)));
        }
        button = button.WithFocusRing(theme, state, size == ControlSize.Small ? theme.Metrics.SmallRadius : theme.Metrics.ControlRadius);
        if (disabled && !win)
        {
            button = button.Opacity(filled ? 1 : 0.85f);
        }
        if (icon is { } glyph)
        {
            button = button.Child(Icon(glyph, text, size == ControlSize.Small ? 14 : win ? 16 : 15));
        }
        if (label is not null)
        {
            button = button.Child(label);
        }
        if (shortcut is not null)
        {
            button = button.Child(Div().TextSize(Px(theme.Metrics.CaptionText)).TextColor(text.Opacity(0.65f)).Child(shortcut));
        }
        if (tooltip is not null)
        {
            button = button.WithTooltip(theme, tooltip);
        }
        if (!disabled && onClick is not null)
        {
            button = button.OnMouseDown(MouseButton.Left, (_, w, _) => w.PreventDefault()).OnClick(onClick);
        }
        return button;
    }

    /// <summary>
    /// A square borderless icon button (toolbars, transport controls, list headers). <paramref name="toggled"/> marks
    /// a pressed toggle (an accent tint on macOS, the accent fill of a Fluent toggle button).
    /// </summary>
    public static Div IconButton(ElementId id, Theme theme, IconSource icon, Action<ClickEvent, Window, App>? onClick,
        ControlSize size = ControlSize.Regular, ControlState state = ControlState.Normal, bool toggled = false,
        string? tooltip = null, Hsla? color = null)
    {
        bool win = theme.IsWindows;
        bool disabled = state == ControlState.Disabled;
        float box = size switch
        {
            ControlSize.Small => win ? 24 : 22,
            ControlSize.Regular => win ? 32 : 28,
            ControlSize.Large => win ? 40 : 34,
        };
        float glyph = size == ControlSize.Small ? 14 : win ? 16 : 16;
        Hsla fg = disabled ? theme.DisabledText
            : toggled ? (win ? theme.OnAccent : theme.Accent)
            : color ?? (win ? theme.Text : theme.SecondaryText);
        Hsla toggledFill = win ? theme.Accent : theme.Accent.Opacity(theme.IsDark ? 0.25f : 0.13f);
        Div button = Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(box))
            .FlexShrink0()
            .Rounded(Px(size == ControlSize.Small ? theme.Metrics.SmallRadius : theme.Metrics.ControlRadius))
            .When(toggled, d => d.Bg(toggledFill))
            .Interactive(state,
                s => s.Bg(toggled ? (win ? theme.AccentHover : theme.Accent.Opacity(theme.IsDark ? 0.32f : 0.18f)) : theme.RowHover),
                s => s.Bg(toggled ? (win ? theme.AccentPressed : theme.Accent.Opacity(0.22f)) : win ? theme.RowHover.Opacity(0.65f) : theme.ControlPressed))
            .WithFocusRing(theme, state, size == ControlSize.Small ? theme.Metrics.SmallRadius : theme.Metrics.ControlRadius)
            .Child(Icon(icon, fg, glyph));
        if (tooltip is not null)
        {
            button = button.WithTooltip(theme, tooltip);
        }
        if (!disabled && onClick is not null)
        {
            button = button.OnMouseDown(MouseButton.Left, (_, w, _) => w.PreventDefault()).OnClick(onClick);
        }
        return button;
    }

    // ---- Small pieces ------------------------------------------------------------------------------------------

    /// <summary>A hairline, horizontal across its parent or vertical (<paramref name="length"/> tall) between toolbar groups.</summary>
    public static Div Separator(Theme theme, Orientation orientation = Orientation.Horizontal, float length = 18) =>
        orientation switch
        {
            Orientation.Horizontal => Div().H(Px(1)).WFull().Bg(theme.Separator).FlexShrink0(),
            Orientation.Vertical => Div().W(Px(1)).H(Px(length)).Bg(theme.Separator).FlexShrink0(),
        };

    /// <summary>
    /// A group heading: macOS's 11 px semibold secondary label (uppercase when <paramref name="uppercase"/>), or
    /// Fluent's 14 px semibold "Body Strong".
    /// </summary>
    public static Div SectionHeader(Theme theme, string text, LetterCase letterCase = LetterCase.AsWritten) =>
        theme.IsWindows
            ? Div().TextSize(Px(14)).FontWeight(FontWeight.Semibold).TextColor(theme.Text).Child(text)
            : Div().TextSize(Px(theme.Metrics.CaptionText)).FontWeight(FontWeight.Semibold).TextColor(theme.TertiaryText)
                .Child(letterCase == LetterCase.Upper ? text.ToUpperInvariant() : text);

    /// <summary>A card: a grouped panel on the window background or a surface (8 px Fluent card, 10 px macOS box).</summary>
    public static Div Card(Theme theme) =>
        Div()
            .Flex()
            .FlexCol()
            .Rounded(Px(theme.Metrics.CardRadius))
            .Bg(theme.Card)
            .Border1()
            .BorderColor(theme.IsWindows ? (theme.IsDark ? Theme.FromHex(0x000000, 0.2f) : Theme.FromHex(0x000000, 0.06f)) : theme.Separator)
            .Shadow(theme.CardShadow);

    /// <summary>A small capsule label: a count in a sidebar, a status tag (Fluent InfoBadge).</summary>
    public static Div Badge(Theme theme, string text, BadgeTone tone = BadgeTone.Neutral)
    {
        (Hsla bg, Hsla fg) = tone switch
        {
            BadgeTone.Neutral => (theme.IsWindows ? theme.Recess.WithAlpha(theme.IsDark ? 0.3f : 0.07f) : theme.Track, theme.SecondaryText),
            BadgeTone.Accent => (theme.Accent, theme.OnAccent),
            BadgeTone.Success => (theme.Green, theme.IsWindows && theme.IsDark ? Hsla.Black : Hsla.White),
            BadgeTone.Warning => (theme.Orange, theme.IsWindows && theme.IsDark ? Hsla.Black : Hsla.White),
            BadgeTone.Critical => (theme.Red, theme.IsWindows && theme.IsDark ? Hsla.Black : Hsla.White),
        };
        return Div()
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .H(Px(16))
            .MinW(Px(16))
            .Px(Px(5))
            .RoundedFull()
            .Bg(bg)
            .TextColor(fg)
            .TextSize(Px(11))
            .LineHeight(Px(16))
            .FontWeight(theme.IsWindows ? FontWeight.Semibold : FontWeight.Medium)
            .WhitespaceNowrap()
            .FlexShrink0()
            .Child(text);
    }

    /// <summary>
    /// A color swatch, a circle or rounded square. <see cref="SwatchStyle.Ringed"/> (a picker's choices): the color in a
    /// hairline edge inside a 2 px ring, the accent when selected. <see cref="SwatchStyle.Flat"/> (palettes and color
    /// wells, any size): the color fills the swatch with a hairline edge that darkens on hover; selected, the edge is
    /// the accent with the focus glow. <paramref name="onSecondaryClick"/> answers a right-click (a palette's
    /// secondary color); <paramref name="tooltip"/> and <paramref name="tooltipDetail"/> show on hover.
    /// </summary>
    public static Div Swatch(ElementId id, Theme theme, Background fill, bool selected, Action<ClickEvent, Window, App>? onClick,
        SwatchShape shape = SwatchShape.Circle, float size = 24, SwatchStyle style = SwatchStyle.Ringed,
        Action<Window, App>? onSecondaryClick = null, string? tooltip = null, string? tooltipDetail = null)
    {
        Div swatch = style switch
        {
            SwatchStyle.Ringed => RingedSwatch(id, theme, fill, selected, shape, size),
            SwatchStyle.Flat => FlatSwatch(id, theme, fill, selected, shape, size, onClick is not null || onSecondaryClick is not null),
        };
        if (onClick is not null)
        {
            swatch = swatch.OnClick(onClick);
        }
        if (onSecondaryClick is not null)
        {
            swatch = swatch.OnMouseDown(MouseButton.Right, (_, w, cx) => onSecondaryClick(w, cx));
        }
        return tooltip is null ? swatch : swatch.WithTooltip(theme, tooltip, tooltipDetail);
    }

    private static Div RingedSwatch(ElementId id, Theme theme, Background fill, bool selected, SwatchShape shape, float size)
    {
        float radius = shape == SwatchShape.Circle ? size : theme.Metrics.SmallRadius;
        return Div()
            .WithId(id)
            .Size(Px(size))
            .FlexShrink0()
            .Rounded(Px(radius))
            .P(Px(2))
            .Border2()
            .BorderColor(selected ? theme.Accent : Hsla.TransparentBlack)
            .Interactive(selected ? ControlState.Disabled : ControlState.Normal, s => s.BorderColor(theme.Border), _ => { })
            .Child(Div().SizeFull().Rounded(Px(Math.Max(0, radius - 3))).Bg(fill).Border1()
                .BorderColor(theme.IsDark ? Theme.FromHex(0xffffff, 0.2f) : Theme.FromHex(0x000000, 0.12f)));
    }

    private static Div FlatSwatch(ElementId id, Theme theme, Background fill, bool selected, SwatchShape shape, float size, bool interactive)
    {
        float radius = shape == SwatchShape.Circle ? size / 2 : size < 20 ? 3 : theme.Metrics.SmallRadius;
        return Div()
            .WithId(id)
            .Size(Px(size))
            .FlexShrink0()
            .Rounded(Px(radius))
            .Bg(fill)
            .Border1()
            .BorderColor(selected ? theme.Accent : theme.IsDark ? Theme.FromHex(0xffffff, 0.2f) : Theme.FromHex(0x000000, 0.14f))
            .When(selected, d => d.Shadow(FocusShadow(theme)))
            .When(!selected && interactive, d => d.Hover(s => s.BorderColor(theme.Text.Opacity(0.6f))));
    }

    /// <inheritdoc cref="Swatch(ElementId, Theme, Background, bool, Action{ClickEvent, Window, App}?, SwatchShape, float, SwatchStyle, Action{Window, App}?, string?, string?)"/>
    public static Div Swatch(ElementId id, Theme theme, Hsla color, bool selected, Action<ClickEvent, Window, App>? onClick,
        SwatchShape shape = SwatchShape.Circle, float size = 24, SwatchStyle style = SwatchStyle.Ringed,
        Action<Window, App>? onSecondaryClick = null, string? tooltip = null, string? tooltipDetail = null) =>
        Swatch(id, theme, SolidBackground(color), selected, onClick, shape, size, style, onSecondaryClick, tooltip, tooltipDetail);
}

/// <summary>How <see cref="Controls.Swatch(ElementId, Theme, Background, bool, Action{ClickEvent, Window, App}?, SwatchShape, float, SwatchStyle, Action{Window, App}?, string?, string?)"/> draws.</summary>
public enum SwatchStyle : byte
{
    /// <summary>Inside a 2 px ring (the accent when selected): a picker's choices.</summary>
    Ringed,
    /// <summary>The color fills the swatch, with a hairline edge: palettes and color wells.</summary>
    Flat,
}

public enum LetterCase : byte
{
    AsWritten,
    Upper,
}

public enum BadgeTone : byte
{
    Neutral,
    Accent,
    Success,
    Warning,
    Critical,
}

public enum SwatchShape : byte
{
    Circle,
    Square,
}
