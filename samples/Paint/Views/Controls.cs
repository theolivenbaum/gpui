namespace Gpui.Samples.Paint;

/// <summary>Drag state of one <see cref="Controls.Slider"/>, kept by the view that shows it.</summary>
public sealed class SliderDrag
{
    public bool Active { get; set; }
}

/// <summary>The macOS-style controls the paint window is built from.</summary>
public static class Controls
{
    /// <summary>A small tooltip: the label and, dimmer, its shortcut.</summary>
    public static Div Tooltip(Theme theme, string label, string? shortcut = null) =>
        Div()
            .Flex()
            .ItemsCenter()
            .Gap(Px(6))
            .Px(Px(8))
            .Py(Px(4))
            .Rounded(Px(Theme.RadiusSmall + 1))
            .Bg(theme.Surface)
            .Border1()
            .BorderColor(theme.Separator)
            .Shadow(theme.PopoverShadow)
            .FontFamily(Theme.FontFamily)
            .TextSize(Px(Theme.TextSmall + 1))
            .TextColor(theme.Text)
            .Child(label)
            .When(shortcut is not null, d => d.Child(Div().TextColor(theme.SecondaryText).Child(shortcut!)));

    /// <summary>The platform's name for a shortcut: ⌘ on macOS, Ctrl elsewhere.</summary>
    public static string Shortcut(string keys) =>
        OperatingSystem.IsMacOS()
            ? keys.Replace("Ctrl+Shift+", "⇧⌘", StringComparison.Ordinal).Replace("Ctrl+", "⌘", StringComparison.Ordinal)
            : keys;

    /// <summary>A borderless toolbar button with an icon, highlighted on hover (unified-toolbar style).</summary>
    public static Div ToolbarButton(string id, byte[] icon, Theme theme, bool enabled, Action<Window, App> onClick, string tooltip, string? shortcut = null) =>
        Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .Size(Px(28))
            .FlexShrink0()
            .Rounded(Px(Theme.RadiusSmall + 1))
            .Child(Icons.Icon(icon, 17, enabled ? theme.SecondaryText : theme.TertiaryText.Opacity(0.6f)))
            .When(enabled, d => d
                .Hover(s => s.Bg(theme.RowHover.Opacity(theme.IsDark ? 1.6f : 1.5f)))
                .Active(s => s.Bg(theme.ControlPressed))
                .OnClick((_, w, a) => onClick(w, a)))
            .Tooltip((_, _) => Tooltip(theme, tooltip, shortcut is null ? null : Shortcut(shortcut)));

    /// <summary>A tool in the tool rail; the selected tool is tinted with the accent.</summary>
    public static Div RailButton(string id, byte[] icon, Theme theme, bool selected, Action<Window, App> onClick, string tooltip, string shortcut) =>
        Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .W(Px(34))
            .H(Px(30))
            .FlexShrink0()
            .Rounded(Px(Theme.RadiusMedium))
            .When(selected, d => d.Bg(theme.Accent.Opacity(theme.IsDark ? 0.28f : 0.14f)))
            .When(!selected, d => d.Hover(s => s.Bg(theme.RowHover.Opacity(1.6f))))
            .Child(Icons.Icon(icon, 18, selected ? theme.Accent : theme.Text.Opacity(0.78f)))
            .OnClick((_, w, a) => onClick(w, a))
            .Tooltip((_, _) => Tooltip(theme, tooltip, shortcut.ToUpperInvariant()));

    /// <summary>A segmented control: a recessed track with the selected segment raised.</summary>
    public static Div Segmented(string id, Theme theme, IReadOnlyList<string> labels, int selected, Action<int, Window, App> onSelect)
    {
        Div track = Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .H(Px(24))
            .P(Px(2))
            .Gap(Px(2))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(theme.Separator);
        for (int i = 0; i < labels.Count; i++)
        {
            int index = i;
            bool on = i == selected;
            track = track.Child(
                Div()
                    .WithId(i)
                    .Flex()
                    .ItemsCenter()
                    .JustifyCenter()
                    .H(Px(20))
                    .Px(Px(10))
                    .Rounded(Px(Theme.RadiusSmall))
                    .TextSize(Px(Theme.TextSmall + 1))
                    .When(on, d => d.Bg(theme.Control).Shadow(theme.ControlShadow).TextColor(theme.Text).FontWeight(FontWeight.Medium))
                    .When(!on, d => d.TextColor(theme.SecondaryText).Hover(s => s.TextColor(theme.Text)))
                    .Child(labels[i])
                    .OnClick((_, w, a) => onSelect(index, w, a)));
        }
        return track;
    }

    /// <summary>
    /// A horizontal slider over <paramref name="min"/>..<paramref name="max"/>: a thin track filled with the accent up
    /// to a round thumb. Click or drag anywhere on it.
    /// </summary>
    public static Div Slider(string id, Theme theme, float width, float value, float min, float max, SliderDrag drag, Action<float, Window, App> onChange)
    {
        float fraction = Math.Clamp((value - min) / (max - min), 0, 1);
        const float thumb = 14;
        return Div()
            .WithId(id)
            .W(Px(width))
            .H(Px(20))
            .FlexShrink0()
            .Child(Canvas(
                (bounds, window, _) => window.InsertHitbox(bounds, HitboxBehavior.Normal),
                (bounds, hitbox, window, _) =>
                {
                    float left = bounds.Left.Value + (thumb / 2), right = bounds.Right.Value - (thumb / 2);
                    float midY = bounds.Top.Value + (bounds.Size.Height.Value / 2);
                    float thumbX = left + ((right - left) * fraction);
                    window.PaintQuad(PaintQuad.Fill(B(left, midY - 2, right - left, 4), theme.Separator.Opacity(theme.IsDark ? 2.2f : 1.6f)).WithCornerRadii(Corners<Pixels>.All(Px(2))));
                    window.PaintQuad(PaintQuad.Fill(B(left, midY - 2, thumbX - left, 4), theme.Accent).WithCornerRadii(Corners<Pixels>.All(Px(2))));
                    Bounds<Pixels> knob = B(thumbX - (thumb / 2), midY - (thumb / 2), thumb, thumb);
                    window.PaintDropShadows(knob, Corners<Pixels>.All(Px(thumb / 2)),
                        [new BoxShadow(Theme.FromHex(0x000000, theme.IsDark ? 0.5f : 0.22f), new Point<Pixels>(Px(0), Px(0.5f)), Px(2), Px(0), false)]);
                    window.PaintQuad(new PaintQuad(knob, Corners<Pixels>.All(Px(thumb / 2)), theme.IsDark ? Theme.FromHex(0xe5e5ea) : Theme.FromHex(0xffffff),
                        Edges<Pixels>.All(Px(0.5f)), theme.Border, BorderStyle.Solid));
                    window.SetCursorStyle(CursorStyle.PointingHand, hitbox);
                    float ValueAt(Point<Pixels> p) => min + ((max - min) * Math.Clamp((p.X.Value - left) / (right - left), 0, 1));
                    window.OnMouseEvent<MouseDownEvent>((e, phase, w, a) =>
                    {
                        if (phase == DispatchPhase.Bubble && e.Button == MouseButton.Left && hitbox.IsHovered(w))
                        {
                            drag.Active = true;
                            onChange(ValueAt(e.Position), w, a);
                        }
                    });
                    window.OnMouseEvent<MouseMoveEvent>((e, phase, w, a) =>
                    {
                        if (phase == DispatchPhase.Bubble && drag.Active)
                        {
                            if (e.PressedButton != MouseButton.Left)
                            {
                                drag.Active = false;
                                return;
                            }
                            onChange(ValueAt(e.Position), w, a);
                        }
                    });
                    window.OnMouseEvent<MouseUpEvent>((e, phase, _, _) =>
                    {
                        if (phase == DispatchPhase.Bubble && e.Button == MouseButton.Left)
                        {
                            drag.Active = false;
                        }
                    });
                }).SizeFull());
    }

    /// <summary>A color swatch with a hairline edge; translucent colors show over a small checkerboard.</summary>
    public static Div Swatch(string id, PaintColor color, float size, Theme theme, Action<ColorSlot, Window, App> onPick, string? tooltip = null)
    {
        Div swatch = Div()
            .WithId(id)
            .Size(Px(size))
            .FlexShrink0()
            .Rounded(Px(3))
            .Bg(color.ToHsla())
            .Border1()
            .BorderColor(theme.Border)
            .Hover(s => s.BorderColor(theme.Text.Opacity(0.55f)))
            .OnMouseDown(MouseButton.Left, (_, w, a) => onPick(ColorSlot.Primary, w, a))
            .OnMouseDown(MouseButton.Right, (_, w, a) => onPick(ColorSlot.Secondary, w, a));
        return tooltip is null ? swatch : swatch.Tooltip((_, _) => Tooltip(theme, tooltip, "Right-click: secondary"));
    }

    /// <summary>An empty recent-colors slot.</summary>
    public static Div EmptySwatch(float size, Theme theme) =>
        Div().Size(Px(size)).FlexShrink0().Rounded(Px(3)).Border1().BorderColor(theme.Separator).BorderDashed();

    /// <summary>A macOS checkbox with a label.</summary>
    public static Div Checkbox(string id, Theme theme, string label, bool on, Action<Window, App> onToggle) =>
        Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .Gap(Px(6))
            .Child(
                Div()
                    .Flex()
                    .ItemsCenter()
                    .JustifyCenter()
                    .Size(Px(14))
                    .Rounded(Px(4))
                    .When(on, d => d.Bg(theme.Accent))
                    .When(!on, d => d.Bg(theme.Control).Border1().BorderColor(theme.Border).Shadow(theme.ControlShadow))
                    .When(on, d => d.Child(Icons.Icon(Icons.Check, 10, theme.OnAccent))))
            .Child(label)
            .OnClick((_, w, a) => onToggle(w, a));

    /// <summary>A push button (macOS bezel style); <paramref name="primary"/> fills it with the accent.</summary>
    public static Div Button(string id, Theme theme, string label, bool primary, Action<Window, App> onClick) =>
        Div()
            .WithId(id)
            .Flex()
            .ItemsCenter()
            .JustifyCenter()
            .H(Px(24))
            .Px(Px(12))
            .Rounded(Px(Theme.RadiusSmall + 1))
            .TextSize(Px(Theme.TextBody))
            .When(primary, d => d.Bg(theme.Accent).TextColor(theme.OnAccent).Hover(s => s.Bg(theme.AccentHover)))
            .When(!primary, d => d.Bg(theme.Control).Border1().BorderColor(theme.Border).Shadow(theme.ControlShadow).Hover(s => s.Bg(theme.ControlHover)))
            .Active(s => s.Opacity(0.85f))
            .Child(label)
            .OnClick((_, w, a) => onClick(w, a));

    /// <summary>A thin vertical separator between toolbar groups.</summary>
    public static Div VerticalSeparator(Theme theme, float height = 18) => Div().W(Px(1)).H(Px(height)).FlexShrink0().Bg(theme.Separator);

    private static Bounds<Pixels> B(float x, float y, float w, float h) => new(new Point<Pixels>(Px(x), Px(y)), new Size<Pixels>(Px(Math.Max(0, w)), Px(h)));
}

public static class DragAreas
{
    /// <summary>
    /// A <paramref name="width"/>×<paramref name="height"/> area that reports where it's pressed and dragged, as
    /// fractions (0–1) across and down it; <paramref name="paint"/> draws it.
    /// </summary>
    public static Div DragArea(string id, float width, float height, SliderDrag drag, Action<Bounds<Pixels>, Window> paint, Action<float, float, Window, App> onChange) =>
        Div()
            .WithId(id)
            .W(Px(width))
            .H(Px(height))
            .FlexShrink0()
            .Child(Canvas(
                (bounds, window, _) => window.InsertHitbox(bounds, HitboxBehavior.Normal),
                (bounds, hitbox, window, _) =>
                {
                    paint(bounds, window);
                    window.SetCursorStyle(CursorStyle.Crosshair, hitbox);
                    (float, float) At(Point<Pixels> p) => (
                        Math.Clamp((p.X.Value - bounds.Left.Value) / bounds.Size.Width.Value, 0, 1),
                        Math.Clamp((p.Y.Value - bounds.Top.Value) / bounds.Size.Height.Value, 0, 1));
                    window.OnMouseEvent<MouseDownEvent>((e, phase, w, a) =>
                    {
                        if (phase == DispatchPhase.Bubble && e.Button == MouseButton.Left && hitbox.IsHovered(w))
                        {
                            drag.Active = true;
                            (float x, float y) = At(e.Position);
                            onChange(x, y, w, a);
                        }
                    });
                    window.OnMouseEvent<MouseMoveEvent>((e, phase, w, a) =>
                    {
                        if (phase == DispatchPhase.Bubble && drag.Active)
                        {
                            if (e.PressedButton != MouseButton.Left)
                            {
                                drag.Active = false;
                                return;
                            }
                            (float x, float y) = At(e.Position);
                            onChange(x, y, w, a);
                        }
                    });
                    window.OnMouseEvent<MouseUpEvent>((e, phase, _, _) =>
                    {
                        if (phase == DispatchPhase.Bubble && e.Button == MouseButton.Left)
                        {
                            drag.Active = false;
                        }
                    });
                }).SizeFull());
}
