using System.Text;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// The app's own schema icons (the shared <see cref="Symbol"/> set has the generic ones): 16-unit line icons in the
/// shared icons' 1.3 px weight, tinted with the element's text color. They convert to <see cref="IconSource"/>.
/// </summary>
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
    /// <summary>A check in a circle: a statement that ran.</summary>
    public static readonly byte[] Success = Svg("<circle cx=\"8\" cy=\"8\" r=\"5.9\"/><path d=\"m5.4 8.2 1.8 1.8 3.5-3.6\"/>");
    /// <summary>A lock: a read-only result.</summary>
    public static readonly byte[] Lock = Svg("<rect x=\"3.4\" y=\"7\" width=\"9.2\" height=\"6.6\" rx=\"1.4\"/><path d=\"M5.4 7V5.2a2.6 2.6 0 0 1 5.2 0V7\"/>");
}
