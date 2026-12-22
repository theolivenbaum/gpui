using System.Text;

namespace Gpui.Samples.VideoEditor.Views;

/// <summary>
/// The editor's own line icons (1.6 px strokes on a 20 px grid, SVG alpha masks) for what the shared <see cref="Symbol"/>
/// set doesn't have: media kinds, track toggles, editing tools.
/// </summary>
public enum Icon
{
    SkipBack,
    SkipForward,
    Split,
    Film,
    Music,
    Text,
    EyeOff,
    Speaker,
    SpeakerOff,
    Magnet,
    Sparkles,
    Layers,
}

public static class Icons
{
    private const string Open = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 20 20" fill="none" stroke="#000" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round">""";

    // Built once (windows on several threads, e.g. parallel tests, read it).
    private static readonly byte[][] s_cache = [.. Enum.GetValues<Icon>().Select(icon => Encoding.UTF8.GetBytes(Open + Body(icon) + "</svg>"))];

    private static string Body(Icon icon) => icon switch
    {
        Icon.SkipBack => """<path d="M5 4.5v11"/><path d="M15.5 4.8v10.4L8 10z" fill="#000"/>""",
        Icon.SkipForward => """<path d="M15 4.5v11"/><path d="M4.5 4.8v10.4L12 10z" fill="#000"/>""",
        Icon.Split => """<circle cx="5.5" cy="5.5" r="2.3"/><circle cx="5.5" cy="14.5" r="2.3"/><path d="M7.4 6.8L16 15M7.4 13.2L16 5"/>""",
        Icon.Film => """<rect x="3" y="4" width="14" height="12" rx="2"/><path d="M6.5 4v12M13.5 4v12M3 8h3.5M3 12h3.5M13.5 8H17M13.5 12H17"/>""",
        Icon.Music => """<path d="M8 14.5V5l8-1.5V13"/><circle cx="6" cy="14.5" r="2"/><circle cx="14" cy="13" r="2"/>""",
        Icon.Text => """<path d="M4.5 5.5V4h11v1.5M10 4v12M7.5 16h5"/>""",
        Icon.EyeOff => """<path d="M2.5 10s2.8-5 7.5-5 7.5 5 7.5 5-2.8 5-7.5 5-7.5-5-7.5-5z"/><path d="M4 16L16 4"/>""",
        Icon.Speaker => """<path d="M3.5 8v4h3l4 3.5v-11l-4 3.5z"/><path d="M13.5 7.5a3.5 3.5 0 0 1 0 5M15.5 5.5a6.5 6.5 0 0 1 0 9"/>""",
        Icon.SpeakerOff => """<path d="M3.5 8v4h3l4 3.5v-11l-4 3.5z"/><path d="M13.5 8l4 4M17.5 8l-4 4"/>""",
        Icon.Magnet => """<path d="M5 3.5v6.5a5 5 0 0 0 10 0V3.5h-3.2V10a1.8 1.8 0 0 1-3.6 0V3.5z"/><path d="M5 6.5h3.2M11.8 6.5H15"/>""",
        Icon.Sparkles => """<path d="M8.5 3.5l1.3 3.7 3.7 1.3-3.7 1.3-1.3 3.7-1.3-3.7-3.7-1.3 3.7-1.3z"/><path d="M14.5 12l.7 1.8 1.8.7-1.8.7-.7 1.8-.7-1.8-1.8-.7 1.8-.7z"/>""",
        Icon.Layers => """<path d="M10 3.5l7 3.5-7 3.5-7-3.5z"/><path d="M3 10.5l7 3.5 7-3.5"/><path d="M3 14l7 3.5 7-3.5"/>""",
    };

    /// <summary>The icon's SVG bytes (the same array each time, so the SVG renderer's cache hits).</summary>
    public static byte[] Data(Icon icon) => s_cache[(int)icon];

    /// <summary>The icon as an <see cref="IconSource"/> for the shared controls.</summary>
    public static IconSource Source(Icon icon) => Data(icon);

    /// <summary>An icon element <paramref name="size"/> px square, tinted <paramref name="color"/>.</summary>
    public static SvgElement Of(Icon icon, Hsla color, float size = 16) => Controls.Icon(Data(icon), color, size);

    /// <inheritdoc cref="Of(Icon, Hsla, float)"/>
    public static SvgElement Of(Symbol symbol, Hsla color, float size = 16) => Controls.Icon(symbol, color, size);
}
