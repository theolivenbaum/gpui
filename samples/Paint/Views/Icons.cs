using System.Text;

namespace Gpui.Samples.Paint;

/// <summary>Monochrome line icons (24-unit grid, drawn for this sample), tinted with the text color.</summary>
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
    public static readonly byte[] Undo = Svg("<path d=\"M9 14L4 9l5-5\"/><path d=\"M4 9h10.5a5.5 5.5 0 010 11H11\"/>");
    public static readonly byte[] Redo = Svg("<path d=\"M15 14l5-5-5-5\"/><path d=\"M20 9H9.5a5.5 5.5 0 000 11H13\"/>");
    public static readonly byte[] NewImage = Svg("<path d=\"M14 3H7a2 2 0 00-2 2v14a2 2 0 002 2h10a2 2 0 002-2V8z\"/><path d=\"M14 3v5h5\"/><path d=\"M12 11.5v6\"/><path d=\"M9 14.5h6\"/>");
    public static readonly byte[] Open = Svg("<path d=\"M3.5 7.5a2 2 0 012-2h3.8l2 2h7.2a2 2 0 012 2v7.5a2 2 0 01-2 2h-13a2 2 0 01-2-2z\"/>");
    public static readonly byte[] Save = Svg("<path d=\"M12 4v10.5\"/><path d=\"M7.5 10.5L12 15l4.5-4.5\"/><path d=\"M5 19.5h14\"/>");
    public static readonly byte[] Swap = Svg("<path d=\"M6 9.5V7a2 2 0 012-2h9\"/><path d=\"M14.5 2.5L17 5l-2.5 2.5\"/><path d=\"M18 14.5V17a2 2 0 01-2 2H7\"/><path d=\"M9.5 21.5L7 19l2.5-2.5\"/>", 1.6f);
    public static readonly byte[] Minus = Svg("<path d=\"M6 12h12\"/>");
    public static readonly byte[] Plus = Svg("<path d=\"M12 6v12\"/><path d=\"M6 12h12\"/>");
    public static readonly byte[] Fit = Svg("<path d=\"M4 9V5a1 1 0 011-1h4\"/><path d=\"M20 9V5a1 1 0 00-1-1h-4\"/><path d=\"M4 15v4a1 1 0 001 1h4\"/><path d=\"M20 15v4a1 1 0 01-1 1h-4\"/>");
    public static readonly byte[] Crop = Svg("<path d=\"M6 3v13a2 2 0 002 2h13\"/><path d=\"M18 21V8a2 2 0 00-2-2H3\"/>");
    public static readonly byte[] Trash = Svg("<path d=\"M4 7h16\"/><path d=\"M9 7V5a1 1 0 011-1h4a1 1 0 011 1v2\"/><path d=\"M6.5 7l.8 12a2 2 0 002 1.8h5.4a2 2 0 002-1.8l.8-12\"/>");
    public static readonly byte[] Grid = Svg("<rect x=\"4\" y=\"4\" width=\"16\" height=\"16\" rx=\"1.5\"/><path d=\"M4 9.3h16M4 14.7h16M9.3 4v16M14.7 4v16\"/>", 1.4f);
    public static readonly byte[] Check = Svg("<path d=\"M6 12.5l4 4 8-9\"/>", 2.2f);
    public static readonly byte[] Chevron = Svg("<path d=\"M8 10l4 4 4-4\"/>", 1.8f);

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

    /// <summary>An icon element <paramref name="size"/> pixels square in <paramref name="color"/>.</summary>
    public static SvgElement Icon(byte[] icon, float size, Hsla color) =>
        Elements.Svg().Data(icon).Size(Px(size)).FlexShrink0().TextColor(color);
}
