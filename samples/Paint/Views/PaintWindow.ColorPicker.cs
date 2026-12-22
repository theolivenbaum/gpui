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
        OpenMenu = null;
        SizePopoverOpen = false;
        PaintColor color = State.ColorFor(slot);
        _hsv = color.ToHsv();
        string hex = color.Hex;
        HexField.Update(cx.App, (f, c) => f.SetText(hex, null, c));
        cx.Notify();
    }

    internal void ClosePicker(Window window, Context<PaintWindow> cx)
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
            HexField.Update(cx.App, (f, c) => f.SetText(hex, c));
        }
        PickColor(slot, color, window, cx);
    }

    private void OnHexChanged(Entity<TextField> field, Window window, Context<PaintWindow> cx)
    {
        string text = field.Read(cx.App).Content;
        KeepOnly(field, text, c => char.IsAsciiHexDigit(c) || c == '#', 9, cx.App);
        if (PaintColor.TryParseHex(field.Read(cx.App).Content, out PaintColor color) && PickerSlot is { } slot)
        {
            _hsv = color.ToHsv();
            PickColor(slot, color with { A = 255 }, window, cx);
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

        float svRadius = theme.Metrics.SmallRadius + 1;
        Div sv = Controls.DragArea("sv", PickerWidth, svHeight, _svDrag,
            (bounds, window) =>
            {
                Corners<Pixels> radius = Corners<Pixels>.All(Px(svRadius));
                window.PaintQuad(PaintQuad.Fill(bounds, pure).WithCornerRadii(radius));
                window.PaintQuad(PaintQuad.Fill(bounds, LinearGradient(90, LinearColorStop(Theme.FromHex(0xffffff), 0), LinearColorStop(Theme.FromHex(0xffffff, 0), 1))).WithCornerRadii(radius));
                window.PaintQuad(PaintQuad.Fill(bounds, LinearGradient(180, LinearColorStop(Theme.FromHex(0x000000, 0), 0), LinearColorStop(Theme.FromHex(0x000000), 1))).WithCornerRadii(radius));
                window.PaintQuad(new PaintQuad(bounds, radius, Hsla.TransparentBlack, Edges<Pixels>.All(Px(1)), theme.Separator, BorderStyle.Solid));
                float x = bounds.Left.Value + (saturation * bounds.Size.Width.Value);
                float y = bounds.Top.Value + ((1 - value) * bounds.Size.Height.Value);
                Knob(window, x, y, current.ToHsla());
            },
            (fx, fy, w, a) => Update(a, (v, c) => v.SetPickerColor((v._hsv.Hue, fx, 1 - fy), w, c)));

        Div hueBar = Controls.DragArea("hue", PickerWidth, 14, _hueDrag,
            (bounds, window) =>
            {
                Corners<Pixels> radius = Corners<Pixels>.All(Px(7));
                window.PaintImage(bounds, bounds, radius, HueStrip(), 0, false);
                window.PaintQuad(new PaintQuad(bounds, radius, Hsla.TransparentBlack, Edges<Pixels>.All(Px(1)), theme.Separator, BorderStyle.Solid));
                float x = bounds.Left.Value + 7 + (hue / 360 * (bounds.Size.Width.Value - 14));
                Knob(window, x, bounds.Top.Value + 7, pure);
            },
            (fx, _, w, a) => Update(a, (v, c) => v.SetPickerColor((Math.Clamp(fx, 0, 0.9999f) * 360, v._hsv.Saturation, v._hsv.Value), w, c)));

        bool win = theme.IsWindows;
        return Controls.Popover(theme)
            .WithId("color-popover")
            .Occlude()
            .Gap(Px(win ? 12 : 10))
            .P(Px(win ? 16 : 12))
            .OnMouseDownOut(cx.Listener<MouseDownEvent>((v, _, w, c) => v.ClosePicker(w, c)))
            .Child(Div().FontWeight(FontWeight.Semibold)
                .Child(win ? (slot == ColorSlot.Primary ? "Color 1" : "Color 2") : slot == ColorSlot.Primary ? "Primary Color" : "Secondary Color"))
            .Child(sv)
            .Child(hueBar)
            .Child(
                Div()
                    .Flex()
                    .ItemsCenter()
                    .Gap(Px(8))
                    .Child(Div().Size(Px(win ? 32 : 26)).FlexShrink0().Rounded(Px(win ? 16 : theme.Metrics.SmallRadius + 1)).Bg(current.ToHsla()).Border1().BorderColor(theme.Border))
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
