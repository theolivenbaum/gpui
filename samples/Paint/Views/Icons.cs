using System.Text;

namespace Gpui.Samples.Paint;

/// <summary>The tool and image icons the shared <see cref="Symbol"/> set doesn't have: monochrome lines (24-unit grid, drawn for this sample), tinted with the text color.</summary>
public static class Icons
{
    private static byte[] Svg(string body, float stroke = 1.7f) => Encoding.UTF8.GetBytes(
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"#000\" stroke-width=\"{stroke.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{body}</svg>");

    public static readonly byte[] Select = Svg("<rect x=\"4\" y=\"4\" width=\"16\" height=\"16\" rx=\"1.5\" stroke-dasharray=\"3 3\"/>");
    public static readonly byte[] Pencil = Svg("<path d=\"M15.5 4.5l4 4L9 19l-5 1 1-5z\"/><path d=\"M13.5 6.5l4 4\"/>");
    public static readonly byte[] Brush = Svg("<path d=\"M20 4l-7.5 9\"/><path d=\"M12.5 13l-1.5-1.5\"/><path d=\"M10.5 12.2c-2.4-.4-4.6 1.2-4.9 3.6-.2 1.6-.9 2.8-2.6 3.4 2 1.4 5.1 1.4 7-.3 1.3-1.2 1.8-2.6 1.6-4z\"/><path d=\"M20 4l-4.6 7.5\"/>");
    public static readonly byte[] Eraser = Svg("<path d=\"M8.5 20H20\"/><path d=\"M4.6 14.4l9.2-9.2a2 2 0 012.8 0l3.2 3.2a2 2 0 010 2.8L11 20H8.2l-3.6-3.6a1.4 1.4 0 010-2z\"/><path d=\"M9.5 9.5l5 5\"/>");
    public static readonly byte[] Line = Svg("<path d=\"M5 19L19 5\"/>");
    public static readonly byte[] Rectangle = Svg("<rect x=\"4\" y=\"6\" width=\"16\" height=\"12\" rx=\"1.5\"/>");
    public static readonly byte[] Ellipse = Svg("<ellipse cx=\"12\" cy=\"12\" rx=\"8.5\" ry=\"6.5\"/>");
    public static readonly byte[] Fill = Svg("<path d=\"M10.5 3.5l8 8-6.6 6.6a2 2 0 01-2.8 0l-5.2-5.2a2 2 0 010-2.8z\"/><path d=\"M4.5 12h13.5\"/><path d=\"M20 15.5s1.8 2.1 1.8 3.3a1.8 1.8 0 01-3.6 0c0-1.2 1.8-3.3 1.8-3.3z\"/>");
    public static readonly byte[] Eyedropper = Svg("<path d=\"M13 7l4 4\"/><path d=\"M15.2 4.8a2.5 2.5 0 013.5 0l.5.5a2.5 2.5 0 010 3.5L17 11l-4-4z\"/><path d=\"M14 8l-8.3 8.3a1.8 1.8 0 00-.5 1L5 20l2.7-.2a1.8 1.8 0 001-.5L17 11\"/>");
    public static readonly byte[] Text = Svg("<path d=\"M5 7V5h14v2\"/><path d=\"M12 5v14\"/><path d=\"M9 19h6\"/>");
    public static readonly byte[] NewImage = Svg("<path d=\"M14 3H7a2 2 0 00-2 2v14a2 2 0 002 2h10a2 2 0 002-2V8z\"/><path d=\"M14 3v5h5\"/><path d=\"M12 11.5v6\"/><path d=\"M9 14.5h6\"/>");
    public static readonly byte[] Save = Svg("<path d=\"M12 4v10.5\"/><path d=\"M7.5 10.5L12 15l4.5-4.5\"/><path d=\"M5 19.5h14\"/>");
    /// <summary>The floppy disk Windows apps save with.</summary>
    public static readonly byte[] Floppy = Svg("<path d=\"M5.5 3.5h10.8l4.2 4.2v10.8a2 2 0 01-2 2h-13a2 2 0 01-2-2v-13a2 2 0 012-2z\"/><path d=\"M8 3.5v4.5h7V3.5\"/><path d=\"M7.5 20.5v-6.5h9v6.5\"/>", 1.5f);
    public static readonly byte[] Swap = Svg("<path d=\"M6 9.5V7a2 2 0 012-2h9\"/><path d=\"M14.5 2.5L17 5l-2.5 2.5\"/><path d=\"M18 14.5V17a2 2 0 01-2 2H7\"/><path d=\"M9.5 21.5L7 19l2.5-2.5\"/>", 1.6f);
    public static readonly byte[] Fit = Svg("<path d=\"M4 9V5a1 1 0 011-1h4\"/><path d=\"M20 9V5a1 1 0 00-1-1h-4\"/><path d=\"M4 15v4a1 1 0 001 1h4\"/><path d=\"M20 15v4a1 1 0 01-1 1h-4\"/>");
    public static readonly byte[] Crop = Svg("<path d=\"M6 3v13a2 2 0 002 2h13\"/><path d=\"M18 21V8a2 2 0 00-2-2H3\"/>");
    public static readonly byte[] Resize = Svg("<rect x=\"3.5\" y=\"9.5\" width=\"11\" height=\"11\" rx=\"1.5\"/><path d=\"M13 3.5h7.5V11\"/><path d=\"M20.5 3.5L14 10\"/>");
    public static readonly byte[] RotateRight = Svg("<path d=\"M19.5 12.5A7.5 7.5 0 1112 4.5c2.3 0 4.3 1 5.7 2.6\"/><path d=\"M18.5 3v4.5H14\"/>");
    public static readonly byte[] RotateLeft = Svg("<path d=\"M4.5 12.5A7.5 7.5 0 1012 4.5c-2.3 0-4.3 1-5.7 2.6\"/><path d=\"M5.5 3v4.5H10\"/>");
    public static readonly byte[] Rotate180 = Svg("<path d=\"M5 9.5a7.5 7.5 0 0114 0\"/><path d=\"M19.5 4.5v5h-5\"/><path d=\"M19 14.5a7.5 7.5 0 01-14 0\"/><path d=\"M4.5 19.5v-5h5\"/>");
    public static readonly byte[] FlipHorizontal = Svg("<path d=\"M12 3v18\" stroke-dasharray=\"2 2.5\"/><path d=\"M9 6.5L3.5 17.5H9z\"/><path d=\"M15 6.5l5.5 11H15z\"/>");
    public static readonly byte[] FlipVertical = Svg("<path d=\"M3 12h18\" stroke-dasharray=\"2 2.5\"/><path d=\"M6.5 9L17.5 3.5V9z\"/><path d=\"M6.5 15l11 5.5V15z\"/>");
    public static readonly byte[] Pointer = Svg("<path d=\"M6 3.5l12 7.2-5.3 1.2-2.7 5.1z\"/>", 1.5f);
    public static readonly byte[] CanvasSize = Svg("<rect x=\"4\" y=\"4\" width=\"16\" height=\"16\" rx=\"1.5\"/><path d=\"M4 9h16M9 4v16\"/>", 1.5f);
    public static readonly byte[] Shapes = Svg("<rect x=\"3.5\" y=\"11\" width=\"9.5\" height=\"9.5\" rx=\"1\"/><circle cx=\"15.5\" cy=\"8.5\" r=\"5\"/>");
    public static readonly byte[] Thickness = Svg("<path d=\"M4 6h16\" stroke-width=\"1\"/><path d=\"M4 11h16\" stroke-width=\"2\"/><path d=\"M4 17.5h16\" stroke-width=\"3.4\"/>");

    public static byte[] For(Tool tool) => tool switch
    {
        Tool.Select => Select,
        Tool.Pencil => Pencil,
        Tool.Brush => Brush,
        Tool.Eraser => Eraser,
        Tool.Line => Line,
        Tool.Rectangle => Rectangle,
        Tool.Ellipse => Ellipse,
        Tool.Fill => Fill,
        Tool.Eyedropper => Eyedropper,
        Tool.Text => Text,
    };

    public static byte[] For(ImageTransform transform) => transform switch
    {
        ImageTransform.RotateRight => RotateRight,
        ImageTransform.RotateLeft => RotateLeft,
        ImageTransform.Rotate180 => Rotate180,
        ImageTransform.FlipHorizontal => FlipHorizontal,
        ImageTransform.FlipVertical => FlipVertical,
    };

    /// <summary>An icon element <paramref name="size"/> pixels square in <paramref name="color"/>.</summary>
    public static SvgElement Icon(byte[] icon, float size, Hsla color) =>
        Elements.Svg().Data(icon).Size(Px(size)).FlexShrink0().TextColor(color);
}
