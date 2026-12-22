using System.Runtime.InteropServices;

namespace Gpui.Samples.Paint;

public sealed partial class PaintWindow
{
    private const float PickerWidth = 196;
    private static RenderImage? s_hueStrip;
    private readonly SliderDrag _svDrag = new();
    private readonly SliderDrag _hueDrag = new();
    private (float Hue, float Saturation, float Value) _hsv;

    /// <summary>The color the picker popover edits, or null when it's closed.</summary>
    public ColorSlot? PickerSlot { get; private set; }

    public void OpenColorPicker(ColorSlot slot, Window window, Context<PaintWindow> cx)
    {
        if (PickerSlot == slot)
        {
            ClosePicker(window, cx);
            return;
        }
        PickerSlot = slot;
        PaintColor color = State.ColorFor(slot);
        _hsv = color.ToHsv();
        string hex = color.Hex;
        HexField.Update(cx.App, (f, c) => f.SetContent(hex, c));
        cx.Notify();
    }

    private void ClosePicker(Window window, Context<PaintWindow> cx)
    {
        PickerSlot = null;
        if (HexField.Read(cx.App).FocusHandle.IsFocused(window))
        {
            window.Focus(FocusHandle);
        }
        cx.Notify();
    }

    private void SetPickerColor((float Hue, float Saturation, float Value) hsv, Window window, Context<PaintWindow> cx, bool fromHex = false)
    {
        if (PickerSlot is not { } slot)
        {
            return;
        }
        _hsv = hsv;
        PaintColor color = PaintColor.FromHsv(hsv.Hue, hsv.Saturation, hsv.Value);
        if (!fromHex)
        {
            string hex = color.Hex;
            HexField.Update(cx.App, (f, c) => f.SetContent(hex, c));
        }
        PickColor(slot, color, window, cx);
    }

    private void OnHexField(Entity<TextField> field, TextFieldEvent e, Window window, Context<PaintWindow> cx)
    {
        switch (e)
        {
            case TextFieldEvent.Changed or TextFieldEvent.Submitted:
                if (PaintColor.TryParseHex(field.Read(cx.App).Content, out PaintColor color) && PickerSlot is { } slot)
                {
                    _hsv = color.ToHsv();
                    PickColor(slot, color with { A = 255 }, window, cx);
                }
                if (e == TextFieldEvent.Submitted)
                {
                    ClosePicker(window, cx);
                }
                break;
            case TextFieldEvent.Cancelled:
                ClosePicker(window, cx);
                break;
        }
    }

    /// <summary>A one-row strip of every hue, stretched to the hue bar.</summary>
    private static RenderImage HueStrip()
    {
        if (s_hueStrip is { } strip)
        {
            return strip;
        }
        const int width = 360;
        uint[] pixels = new uint[width];
        for (int i = 0; i < width; i++)
        {
            pixels[i] = PaintColor.FromHsv(i, 1, 1).Premultiplied;
        }
        s_hueStrip = RenderImage.FromBgra(width, 1, MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray());
        return s_hueStrip;
    }

    private Div ColorPickerPopover(Theme theme, ColorSlot slot, Context<PaintWindow> cx)
    {
        (float hue, float saturation, float value) = _hsv;
        PaintColor current = State.ColorFor(slot);
        Hsla pure = PaintColor.FromHsv(hue, 1, 1).ToHsla();
        const float svHeight = 132;

        Div sv = DragAreas.DragArea("sv", PickerWidth, svHeight, _svDrag,
            (bounds, window) =>
            {
                Corners<Pixels> radius = Corners<Pixels>.All(Px(6));
                window.PaintQuad(PaintQuad.Fill(bounds, pure).WithCornerRadii(radius));
                window.PaintQuad(PaintQuad.Fill(bounds, LinearGradient(90, LinearColorStop(Theme.FromHex(0xffffff), 0), LinearColorStop(Theme.FromHex(0xffffff, 0), 1))).WithCornerRadii(radius));
                window.PaintQuad(PaintQuad.Fill(bounds, LinearGradient(180, LinearColorStop(Theme.FromHex(0x000000, 0), 0), LinearColorStop(Theme.FromHex(0x000000), 1))).WithCornerRadii(radius));
                window.PaintQuad(new PaintQuad(bounds, radius, Hsla.TransparentBlack, Edges<Pixels>.All(Px(1)), theme.Separator, BorderStyle.Solid));
                float x = bounds.Left.Value + (saturation * bounds.Size.Width.Value);
                float y = bounds.Top.Value + ((1 - value) * bounds.Size.Height.Value);
                Knob(window, x, y, current.ToHsla());
            },
            (fx, fy, w, a) => Update(a, (v, c) => v.SetPickerColor((v._hsv.Hue, fx, 1 - fy), w, c)));

        Div hueBar = DragAreas.DragArea("hue", PickerWidth, 14, _hueDrag,
            (bounds, window) =>
            {
                Corners<Pixels> radius = Corners<Pixels>.All(Px(7));
                window.PaintImage(bounds, bounds, radius, HueStrip(), 0, false);
                window.PaintQuad(new PaintQuad(bounds, radius, Hsla.TransparentBlack, Edges<Pixels>.All(Px(1)), theme.Separator, BorderStyle.Solid));
                float x = bounds.Left.Value + 7 + (hue / 360 * (bounds.Size.Width.Value - 14));
                Knob(window, x, bounds.Top.Value + 7, pure);
            },
            (fx, _, w, a) => Update(a, (v, c) => v.SetPickerColor((Math.Clamp(fx, 0, 0.9999f) * 360, v._hsv.Saturation, v._hsv.Value), w, c)));

        return Div()
            .WithId("color-popover")
            .Occlude()
            .Flex()
            .FlexCol()
            .Gap(Px(10))
            .P(Px(12))
            .Rounded(Px(Theme.RadiusLarge))
            .Bg(theme.Surface)
            .Border1()
            .BorderColor(theme.Separator)
            .Shadow(theme.PopoverShadow)
            .FontFamily(Theme.FontFamily)
            .TextSize(Px(Theme.TextBody))
            .TextColor(theme.Text)
            .OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, w, c) => v.ClosePicker(w, c)))
            .Child(Div().FontWeight(FontWeight.Semibold).Child(slot == ColorSlot.Primary ? "Primary Color" : "Secondary Color"))
            .Child(sv)
            .Child(hueBar)
            .Child(
                Div()
                    .Flex()
                    .ItemsCenter()
                    .Gap(Px(8))
                    .Child(Div().Size(Px(26)).FlexShrink0().Rounded(Px(Theme.RadiusSmall + 1)).Bg(current.ToHsla()).Border1().BorderColor(theme.Border))
                    .Child(Div().TextColor(theme.SecondaryText).Child("Hex"))
                    .Child(Div().Flex1().Child(HexField.AsView())));
    }

    private static void Knob(Window window, float x, float y, Hsla fill)
    {
        const float size = 14;
        Bounds<Pixels> knob = Rect(x - (size / 2), y - (size / 2), size, size);
        Corners<Pixels> round = Corners<Pixels>.All(Px(size / 2));
        window.PaintDropShadows(knob, round, [new BoxShadow(Theme.FromHex(0x000000, 0.35f), new Point<Pixels>(Px(0), Px(0.5f)), Px(2), Px(0), false)]);
        window.PaintQuad(new PaintQuad(knob, round, fill, Edges<Pixels>.All(Px(2.5f)), Theme.FromHex(0xffffff), BorderStyle.Solid));
    }
}
