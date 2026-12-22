using System.Text;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>Monochrome 16 px stroke icons (SF Symbols-like weight), tinted with the element's text color.</summary>
public static class Icons
{
    private static byte[] Svg(string body) => Encoding.UTF8.GetBytes(
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"16\" height=\"16\" viewBox=\"0 0 16 16\" fill=\"none\" stroke=\"#000\" stroke-width=\"1.3\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{body}</svg>");

    public static readonly byte[] Database = Svg("<ellipse cx=\"8\" cy=\"3.8\" rx=\"5.2\" ry=\"1.9\"/><path d=\"M2.8 3.8v8.4c0 1.05 2.33 1.9 5.2 1.9s5.2-.85 5.2-1.9V3.8\"/><path d=\"M2.8 8c0 1.05 2.33 1.9 5.2 1.9s5.2-.85 5.2-1.9\"/>");
    public static readonly byte[] Table = Svg("<rect x=\"2.2\" y=\"2.7\" width=\"11.6\" height=\"10.6\" rx=\"1.6\"/><path d=\"M2.2 6.3h11.6M2.2 9.8h11.6M6.4 6.3v7\"/>");
    public static readonly byte[] View = Svg("<path d=\"M1.6 8s2.4-4.4 6.4-4.4S14.4 8 14.4 8s-2.4 4.4-6.4 4.4S1.6 8 1.6 8z\"/><circle cx=\"8\" cy=\"8\" r=\"1.9\"/>");
    public static readonly byte[] Index = Svg("<path d=\"M3 4h10M3 8h6.5M3 12h3.5\"/><path d=\"M12 7.2v6M10.2 11.4l1.8 1.8 1.8-1.8\"/>");
    public static readonly byte[] Column = Svg("<rect x=\"5.2\" y=\"2.4\" width=\"5.6\" height=\"11.2\" rx=\"1.4\"/>");
    public static readonly byte[] Key = Svg("<circle cx=\"5.3\" cy=\"8\" r=\"2.6\"/><path d=\"M7.9 8h6M12.2 8v2.2M10.4 8v1.6\"/>");
    public static readonly byte[] ChevronRight = Svg("<path d=\"M6.2 3.8 10.4 8l-4.2 4.2\"/>");
    public static readonly byte[] ChevronDown = Svg("<path d=\"M3.8 6.2 8 10.4l4.2-4.2\"/>");
    public static readonly byte[] Play = Svg("<path d=\"M5 3.2v9.6c0 .4.44.64.78.42l7.3-4.8a.5.5 0 0 0 0-.84l-7.3-4.8A.5.5 0 0 0 5 3.2z\" fill=\"#000\"/>");
    public static readonly byte[] Folder = Svg("<path d=\"M1.9 4.4c0-.7.56-1.3 1.3-1.3h3l1.4 1.6h5.2c.7 0 1.3.56 1.3 1.3v6.2c0 .7-.56 1.3-1.3 1.3H3.2c-.7 0-1.3-.56-1.3-1.3z\"/>");
    public static readonly byte[] Clock = Svg("<circle cx=\"8\" cy=\"8\" r=\"5.9\"/><path d=\"M8 4.6V8l2.3 1.5\"/>");
    public static readonly byte[] Grid = Svg("<rect x=\"2.2\" y=\"2.7\" width=\"11.6\" height=\"10.6\" rx=\"1.6\"/><path d=\"M2.2 6.3h11.6M2.2 9.8h11.6M6.1 2.7v10.6M9.9 2.7v10.6\"/>");
    public static readonly byte[] Warning = Svg("<path d=\"M7.1 2.6a1 1 0 0 1 1.8 0l5.4 9.6a1 1 0 0 1-.9 1.5H2.6a1 1 0 0 1-.9-1.5z\"/><path d=\"M8 6.4v3\"/><circle cx=\"8\" cy=\"11.4\" r=\".35\" fill=\"#000\"/>");
    public static readonly byte[] Check = Svg("<circle cx=\"8\" cy=\"8\" r=\"5.9\"/><path d=\"m5.4 8.2 1.8 1.8 3.5-3.6\"/>");
    public static readonly byte[] Refresh = Svg("<path d=\"M13 8a5 5 0 1 1-1.5-3.6\"/><path d=\"M11.8 1.9v2.8H9\"/>");
    public static readonly byte[] Close = Svg("<path d=\"m4.5 4.5 7 7M11.5 4.5l-7 7\"/>");
    public static readonly byte[] SortUp = Svg("<path d=\"M8 12.5v-9M4.6 6.8 8 3.4l3.4 3.4\"/>");
    public static readonly byte[] SortDown = Svg("<path d=\"M8 3.5v9M4.6 9.2 8 12.6l3.4-3.4\"/>");

    /// <summary>An icon element: <paramref name="size"/> px, tinted <paramref name="color"/>.</summary>
    public static SvgElement Icon(byte[] icon, Hsla color, float size = 14) =>
        Elements.Svg().Data(icon).Size(Px(size)).FlexShrink0().TextColor(color);
}
