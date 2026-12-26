namespace Gpui.Samples.Ui;

/// <summary>Drag state of one <see cref="Controls.Slider"/> (or drag area), kept by the view that shows it.</summary>
public sealed class SliderDrag
{
    /// <summary>Whether the left button went down on the slider and hasn't been released yet.</summary>
    public bool Active { get; set; }
}

public static partial class Controls
{
    /// <summary>
    /// A horizontal slider over <paramref name="min"/>..<paramref name="max"/>: press anywhere on it and drag; the drag
    /// keeps tracking when the pointer leaves the slider (it listens at the window level, since an element's mouse-move
    /// listeners only fire over the element) until the button is released. <paramref name="onChange"/> gets every
    /// value; <paramref name="onCommit"/> (optional) the final one on release, e.g. to record one undo step.
    /// <paramref name="width"/> null fills the parent. <paramref name="step"/> &gt; 0 snaps values.
    /// macOS: a 4 px track and a white knob; Fluent: an accent-filled rail and a thumb with an inner accent dot that
    /// grows on hover and shrinks while dragging.
    /// </summary>
    public static Div Slider(ElementId id, Theme theme, SliderDrag drag, double value, double min, double max,
        Action<double, Window, App> onChange, Action<double, Window, App>? onCommit = null, float? width = null,
        ControlState state = ControlState.Normal, double step = 0)
    {
        bool win = theme.IsWindows;
        bool disabled = state == ControlState.Disabled;
        double range = max - min;
        float fraction = range <= 0 ? 0 : (float)Math.Clamp((value - min) / range, 0, 1);
        float thumb = win ? 20 : 16;
        float height = win ? 32 : 20;
        Hsla rail = win ? theme.Track : theme.Track;
        Hsla fill = disabled ? theme.DisabledText : theme.Accent;

        double ValueAt(Point<Pixels> p, float left, float right)
        {
            double f = right <= left ? 0 : Math.Clamp((p.X.Value - left) / (right - left), 0, 1);
            double v = min + (range * f);
            if (step > 0)
            {
                v = min + (Math.Round((v - min) / step) * step);
            }
            return Math.Clamp(v, Math.Min(min, max), Math.Max(min, max));
        }

        Div slider = Div()
            .WithId(id)
            .H(Px(height))
            .FlexShrink0()
            .Child(Canvas(
                (bounds, window, _) => window.InsertHitbox(bounds, HitboxBehavior.Normal),
                (bounds, hitbox, window, _) =>
                {
                    float left = bounds.Left.Value + (thumb / 2), right = bounds.Right.Value - (thumb / 2);
                    float midY = bounds.Top.Value + (bounds.Size.Height.Value / 2);
                    float thumbX = left + ((right - left) * fraction);
                    bool hovered = !disabled && (state == ControlState.Hovered || hitbox.IsHovered(window));
                    bool pressed = !disabled && (state == ControlState.Pressed || drag.Active);
                    Corners<Pixels> railCorners = Corners<Pixels>.All(Px(2));
                    window.PaintQuad(PaintQuad.Fill(Box(left - 2, midY - 2, right - left + 4, 4), disabled ? rail.Opacity(0.5f) : rail).WithCornerRadii(railCorners));
                    window.PaintQuad(PaintQuad.Fill(Box(left - 2, midY - 2, thumbX - left + 2, 4), fill).WithCornerRadii(railCorners));
                    Bounds<Pixels> knob = Box(thumbX - (thumb / 2), midY - (thumb / 2), thumb, thumb);
                    Corners<Pixels> round = Corners<Pixels>.All(Px(thumb / 2));
                    window.PaintDropShadows(knob, round, theme.KnobShadow);
                    if (win)
                    {
                        // Fluent thumb: a solid circle with a hairline, and an accent dot (12 px; 14 hovered; 10 pressed).
                        window.PaintQuad(new PaintQuad(knob, round, theme.Knob, Edges<Pixels>.All(Px(1)), theme.Border, BorderStyle.Solid));
                        float dot = pressed ? 10 : hovered ? 14 : 12;
                        window.PaintQuad(PaintQuad.Fill(Box(thumbX - (dot / 2), midY - (dot / 2), dot, dot), disabled ? theme.DisabledText : pressed ? theme.AccentPressed : hovered ? theme.AccentHover : theme.Accent)
                            .WithCornerRadii(Corners<Pixels>.All(Px(dot / 2))));
                    }
                    else
                    {
                        window.PaintQuad(new PaintQuad(knob, round, pressed ? theme.Knob with { L = theme.Knob.L * 0.95f } : theme.Knob,
                            Edges<Pixels>.All(Px(0.5f)), theme.IsDark ? Theme.FromHex(0x000000, 0.3f) : Theme.FromHex(0x000000, 0.12f), BorderStyle.Solid));
                    }
                    if (state == ControlState.Focused)
                    {
                        window.PaintDropShadows(knob, round, FocusShadow(theme));
                    }
                    if (disabled)
                    {
                        return;
                    }
                    window.OnMouseEvent<MouseDownEvent>((e, phase, w, a) =>
                    {
                        if (phase == DispatchPhase.Bubble && e.Button == MouseButton.Left && hitbox.IsHovered(w))
                        {
                            drag.Active = true;
                            onChange(ValueAt(e.Position, left, right), w, a);
                            w.Refresh();
                        }
                    });
                    window.OnMouseEvent<MouseMoveEvent>((e, phase, w, a) =>
                    {
                        if (phase == DispatchPhase.Bubble && drag.Active)
                        {
                            if (e.PressedButton != MouseButton.Left)
                            {
                                // The release happened outside the window.
                                drag.Active = false;
                                onCommit?.Invoke(ValueAt(e.Position, left, right), w, a);
                                w.Refresh();
                                return;
                            }
                            onChange(ValueAt(e.Position, left, right), w, a);
                        }
                        else if (phase == DispatchPhase.Bubble && win)
                        {
                            // The thumb's dot follows hover.
                            bool over = hitbox.IsHovered(w);
                            if (over != hovered)
                            {
                                w.Refresh();
                            }
                        }
                    });
                    window.OnMouseEvent<MouseUpEvent>((e, phase, w, a) =>
                    {
                        if (phase == DispatchPhase.Bubble && e.Button == MouseButton.Left && drag.Active)
                        {
                            drag.Active = false;
                            onCommit?.Invoke(ValueAt(e.Position, left, right), w, a);
                            w.Refresh();
                        }
                    });
                }).SizeFull());
        return width is { } w ? slider.W(Px(w)) : slider.WFull();
    }

    /// <summary>
    /// An area <paramref name="width"/> × <paramref name="height"/> that reports where it is pressed and dragged, as
    /// fractions (0–1) across and down it, tracking the drag outside it like <see cref="Slider"/>; <paramref name="paint"/>
    /// draws it (color pickers, scrubbers).
    /// </summary>
    public static Div DragArea(ElementId id, float width, float height, SliderDrag drag, Action<Bounds<Pixels>, Window> paint,
        Action<float, float, Window, App> onChange, CursorStyle cursor = CursorStyle.Crosshair) =>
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
                    window.SetCursorStyle(cursor, hitbox);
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

    private static Bounds<Pixels> Box(float x, float y, float w, float h) =>
        new(new Point<Pixels>(Px(x), Px(y)), new Size<Pixels>(Px(Math.Max(0, w)), Px(Math.Max(0, h))));
}
