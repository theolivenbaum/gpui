using System.Text;

namespace Gpui.Samples.VideoEditor.Views;

/// <summary>Monochrome line icons (SF Symbols-like, 1.6 px strokes on a 20 px grid), drawn as SVG alpha masks.</summary>
public enum Icon
{
    Play,
    Pause,
    SkipBack,
    SkipForward,
    Split,
    Trash,
    Undo,
    Redo,
    Plus,
    Minus,
    Film,
    Music,
    Text,
    Image,
    Export,
    Eye,
    EyeOff,
    Speaker,
    SpeakerOff,
    Magnet,
    Import,
    Sparkles,
    Layers,
    Check,
}

public static class Icons
{
    private const string Open = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 20 20" fill="none" stroke="#000" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round">""";

    private static readonly Dictionary<Icon, byte[]> s_cache = [];

    private static string Body(Icon icon) => icon switch
    {
        Icon.Play => """<path d="M6.5 4.5v11l9-5.5z" fill="#000"/>""",
        Icon.Pause => """<rect x="5.5" y="4.5" width="3" height="11" rx="0.8" fill="#000" stroke="none"/><rect x="11.5" y="4.5" width="3" height="11" rx="0.8" fill="#000" stroke="none"/>""",
        Icon.SkipBack => """<path d="M5 4.5v11"/><path d="M15.5 4.8v10.4L8 10z" fill="#000"/>""",
        Icon.SkipForward => """<path d="M15 4.5v11"/><path d="M4.5 4.8v10.4L12 10z" fill="#000"/>""",
        Icon.Split => """<circle cx="5.5" cy="5.5" r="2.3"/><circle cx="5.5" cy="14.5" r="2.3"/><path d="M7.4 6.8L16 15M7.4 13.2L16 5"/>""",
        Icon.Trash => """<path d="M3.5 5.5h13M8 5.5V3.8h4v1.7M5.2 5.5l.8 10.7h8l.8-10.7M8.3 8.5v5M11.7 8.5v5"/>""",
        Icon.Undo => """<path d="M7.5 4.5L4 8l3.5 3.5"/><path d="M4.5 8H12a4 4 0 0 1 0 8H8.5"/>""",
        Icon.Redo => """<path d="M12.5 4.5L16 8l-3.5 3.5"/><path d="M15.5 8H8a4 4 0 0 0 0 8h3.5"/>""",
        Icon.Plus => """<path d="M10 4.5v11M4.5 10h11"/>""",
        Icon.Minus => """<path d="M4.5 10h11"/>""",
        Icon.Film => """<rect x="3" y="4" width="14" height="12" rx="2"/><path d="M6.5 4v12M13.5 4v12M3 8h3.5M3 12h3.5M13.5 8H17M13.5 12H17"/>""",
        Icon.Music => """<path d="M8 14.5V5l8-1.5V13"/><circle cx="6" cy="14.5" r="2"/><circle cx="14" cy="13" r="2"/>""",
        Icon.Text => """<path d="M4.5 5.5V4h11v1.5M10 4v12M7.5 16h5"/>""",
        Icon.Image => """<rect x="3" y="4" width="14" height="12" rx="2"/><circle cx="7.5" cy="8" r="1.3"/><path d="M3.5 14.5l4-4 3 3 2-2 4 4"/>""",
        Icon.Export => """<path d="M10 12.5V3.5M6.5 7L10 3.5 13.5 7"/><path d="M6 9.5H5a1.5 1.5 0 0 0-1.5 1.5v4.5A1.5 1.5 0 0 0 5 17h10a1.5 1.5 0 0 0 1.5-1.5V11A1.5 1.5 0 0 0 15 9.5h-1"/>""",
        Icon.Eye => """<path d="M2.5 10s2.8-5 7.5-5 7.5 5 7.5 5-2.8 5-7.5 5-7.5-5-7.5-5z"/><circle cx="10" cy="10" r="2.2"/>""",
        Icon.EyeOff => """<path d="M2.5 10s2.8-5 7.5-5 7.5 5 7.5 5-2.8 5-7.5 5-7.5-5-7.5-5z"/><path d="M4 16L16 4"/>""",
        Icon.Speaker => """<path d="M3.5 8v4h3l4 3.5v-11l-4 3.5z"/><path d="M13.5 7.5a3.5 3.5 0 0 1 0 5M15.5 5.5a6.5 6.5 0 0 1 0 9"/>""",
        Icon.SpeakerOff => """<path d="M3.5 8v4h3l4 3.5v-11l-4 3.5z"/><path d="M13.5 8l4 4M17.5 8l-4 4"/>""",
        Icon.Magnet => """<path d="M5 3.5v6.5a5 5 0 0 0 10 0V3.5h-3.2V10a1.8 1.8 0 0 1-3.6 0V3.5z"/><path d="M5 6.5h3.2M11.8 6.5H15"/>""",
        Icon.Import => """<path d="M10 3.5v9M6.5 9l3.5 3.5L13.5 9"/><path d="M4 13.5v1.5A1.5 1.5 0 0 0 5.5 16.5h9a1.5 1.5 0 0 0 1.5-1.5v-1.5"/>""",
        Icon.Sparkles => """<path d="M8.5 3.5l1.3 3.7 3.7 1.3-3.7 1.3-1.3 3.7-1.3-3.7-3.7-1.3 3.7-1.3z"/><path d="M14.5 12l.7 1.8 1.8.7-1.8.7-.7 1.8-.7-1.8-1.8-.7 1.8-.7z"/>""",
        Icon.Layers => """<path d="M10 3.5l7 3.5-7 3.5-7-3.5z"/><path d="M3 10.5l7 3.5 7-3.5"/><path d="M3 14l7 3.5 7-3.5"/>""",
        Icon.Check => """<path d="M4.5 10.5l3.5 3.5 7.5-8"/>""",
    };

    public static byte[] Data(Icon icon)
    {
        if (!s_cache.TryGetValue(icon, out byte[]? data))
        {
            data = Encoding.UTF8.GetBytes(Open + Body(icon) + "</svg>");
            s_cache[icon] = data;
        }
        return data;
    }

    /// <summary>An icon element <paramref name="size"/> px square, tinted <paramref name="color"/>.</summary>
    public static SvgElement Of(Icon icon, Hsla color, float size = 16) =>
        Elements.Svg().Data(Data(icon)).Size(Px(size)).FlexShrink0().TextColor(color);
}
