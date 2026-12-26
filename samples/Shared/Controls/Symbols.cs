using System.Text;

namespace Gpui.Samples.Ui;

/// <summary>
/// The shared line icons: monochrome, SF-Symbols-like 1.3 px strokes on a 16-unit grid, drawn as SVG alpha masks and
/// tinted with the element's text color. Window caption glyphs (<see cref="CaptionMinimize"/> …) are thinner, as
/// Segoe Fluent Icons draws them.
/// </summary>
public enum Symbol : byte
{
    ChevronLeft,
    ChevronRight,
    ChevronUp,
    ChevronDown,
    Check,
    Close,
    Plus,
    Minus,
    Search,
    Trash,
    Folder,
    FolderPlus,
    Document,
    Link,
    Disk,
    Home,
    Open,
    Refresh,
    Stop,
    Warning,
    Info,
    Copy,
    Pencil,
    Play,
    Pause,
    Undo,
    Redo,
    Import,
    Export,
    Gear,
    Grid,
    List,
    Sidebar,
    Eye,
    Image,
    Sun,
    Moon,
    More,
    Filter,
    SortAscending,
    SortDescending,
    Star,
    Clock,
    Sunburst,
    Treemap,
    Palette,
    CaptionMinimize,
    CaptionMaximize,
    CaptionRestore,
    CaptionClose,
}

/// <summary>An icon from any source the samples use: a <see cref="Symbol"/>, raw SVG bytes, or an asset path.</summary>
public readonly record struct IconSource
{
    public Symbol? Symbol { get; init; }
    public byte[]? Data { get; init; }
    public string? Path { get; init; }

    public static implicit operator IconSource(Symbol symbol) => new() { Symbol = symbol };
    public static implicit operator IconSource(byte[] svg) => new() { Data = svg };
    public static implicit operator IconSource(string assetPath) => new() { Path = assetPath };

    /// <summary>An icon element <paramref name="size"/> px square, tinted <paramref name="color"/>.</summary>
    public SvgElement Element(Hsla color, float size)
    {
        SvgElement svg = Elements.Svg();
        svg = Symbol is { } symbol ? svg.Data(Symbols.Data(symbol)) : Data is { } data ? svg.Data(data) : svg.Path(Path ?? "");
        return svg.Size(Px(size)).FlexShrink0().TextColor(color);
    }
}

public static class Symbols
{
    private const string Open = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" fill="none" stroke="#000" stroke-width="1.3" stroke-linecap="round" stroke-linejoin="round">""";
    private const string OpenThin = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16" fill="none" stroke="#000" stroke-width="1" stroke-linecap="square" stroke-linejoin="miter">""";

    private static readonly byte[]?[] s_cache = new byte[]?[(int)Symbol.CaptionClose + 1];

    private static string Body(Symbol symbol) => symbol switch
    {
        Symbol.ChevronLeft => """<path d="M10 3.5L5.5 8l4.5 4.5"/>""",
        Symbol.ChevronRight => """<path d="M6 3.5l4.5 4.5L6 12.5"/>""",
        Symbol.ChevronUp => """<path d="M3.5 10l4.5-4.5 4.5 4.5"/>""",
        Symbol.ChevronDown => """<path d="M3.5 6l4.5 4.5L12.5 6"/>""",
        Symbol.Check => """<path d="M3.25 8.4l3 3 6.5-6.8"/>""",
        Symbol.Close => """<path d="M4.25 4.25l7.5 7.5M11.75 4.25l-7.5 7.5"/>""",
        Symbol.Plus => """<path d="M8 3v10M3 8h10"/>""",
        Symbol.Minus => """<path d="M3 8h10"/>""",
        Symbol.Search => """<circle cx="7" cy="7" r="4.25"/><path d="M10.25 10.25l3.5 3.5"/>""",
        Symbol.Trash => """<path d="M2.5 4h11"/><path d="M6 4V2.75h4V4"/><path d="M3.75 4l.7 9.1a1 1 0 0 0 1 .9h5.1a1 1 0 0 0 1-.9l.7-9.1"/><path d="M6.6 6.75v4.5M9.4 6.75v4.5"/>""",
        Symbol.Folder => """<path d="M1.75 4.25v7.5a1 1 0 0 0 1 1h10.5a1 1 0 0 0 1-1V5.75a1 1 0 0 0-1-1H7.6L6.2 3.25H2.75a1 1 0 0 0-1 1z"/><path d="M1.75 6.25h12.5"/>""",
        Symbol.FolderPlus => """<path d="M1.75 4.25v7.5a1 1 0 0 0 1 1h10.5a1 1 0 0 0 1-1V5.75a1 1 0 0 0-1-1H7.6L6.2 3.25H2.75a1 1 0 0 0-1 1z"/><path d="M6.25 8.75h3.5M8 7v3.5"/>""",
        Symbol.Document => """<path d="M3.75 1.75h5.5l3 3v9.5h-8.5z"/><path d="M9.25 1.75v3h3"/>""",
        Symbol.Link => """<path d="M6.5 9.5l3-3"/><path d="M7.25 4.75l1.1-1.1a2.5 2.5 0 0 1 3.55 3.55l-1.1 1.1"/><path d="M8.75 11.25l-1.1 1.1a2.5 2.5 0 0 1-3.55-3.55l1.1-1.1"/>""",
        Symbol.Disk => """<rect x="1.75" y="4" width="12.5" height="8" rx="1.75"/><path d="M4.5 9.5h.1M7 9.5h4.25"/>""",
        Symbol.Home => """<path d="M2.25 7.25L8 2.5l5.75 4.75"/><path d="M3.75 6v7.25h8.5V6"/>""",
        Symbol.Open => """<path d="M9.5 2.25h4.25V6.5"/><path d="M13.75 2.25L7.5 8.5"/><path d="M11.75 9.5v3.25a1 1 0 0 1-1 1h-7.5a1 1 0 0 1-1-1v-7.5a1 1 0 0 1 1-1H6.5"/>""",
        Symbol.Refresh => """<path d="M13.25 8A5.25 5.25 0 1 1 11.7 4.3"/><path d="M13.25 2.25v3.5h-3.5"/>""",
        Symbol.Stop => """<rect x="3.75" y="3.75" width="8.5" height="8.5" rx="1.5"/>""",
        Symbol.Warning => """<path d="M7.13 2.5a1 1 0 0 1 1.74 0l5.2 9.25a1 1 0 0 1-.87 1.5H2.8a1 1 0 0 1-.87-1.5z"/><path d="M8 6.5v2.75"/><path d="M8 11.4v.1"/>""",
        Symbol.Info => """<circle cx="8" cy="8" r="6.25"/><path d="M8 7.25v4"/><path d="M8 4.9v.1"/>""",
        Symbol.Copy => """<rect x="5.25" y="5.25" width="8.5" height="8.5" rx="1.5"/><path d="M10.75 5.25V3.75a1.5 1.5 0 0 0-1.5-1.5h-5.5a1.5 1.5 0 0 0-1.5 1.5v5.5a1.5 1.5 0 0 0 1.5 1.5h1.5"/>""",
        Symbol.Pencil => """<path d="M10.6 2.9l2.5 2.5-7.6 7.6-3.25.75.75-3.25z"/><path d="M9.2 4.3l2.5 2.5"/>""",
        Symbol.Play => """<path d="M5 3.2v9.6c0 .4.44.64.78.42l7.3-4.8a.5.5 0 0 0 0-.84l-7.3-4.8A.5.5 0 0 0 5 3.2z" fill="#000"/>""",
        Symbol.Pause => """<rect x="4" y="3" width="2.5" height="10" rx=".8" fill="#000" stroke="none"/><rect x="9.5" y="3" width="2.5" height="10" rx=".8" fill="#000" stroke="none"/>""",
        Symbol.Undo => """<path d="M5.75 3.5L2.75 6.5l3 3"/><path d="M3 6.5h6.5a3.75 3.75 0 0 1 0 7.5H7"/>""",
        Symbol.Redo => """<path d="M10.25 3.5l3 3-3 3"/><path d="M13 6.5H6.5a3.75 3.75 0 0 0 0 7.5H9"/>""",
        Symbol.Import => """<path d="M8 2.25v7.5M5 6.75l3 3 3-3"/><path d="M2.75 10.75v1.5a1.5 1.5 0 0 0 1.5 1.5h7.5a1.5 1.5 0 0 0 1.5-1.5v-1.5"/>""",
        Symbol.Export => """<path d="M8 10V2.5M5 5.25l3-3 3 3"/><path d="M5.5 7.25h-1.25a1.5 1.5 0 0 0-1.5 1.5v3.5a1.5 1.5 0 0 0 1.5 1.5h7.5a1.5 1.5 0 0 0 1.5-1.5v-3.5a1.5 1.5 0 0 0-1.5-1.5H10.5"/>""",
        Symbol.Gear => """<circle cx="8" cy="8" r="2.1"/><path d="M8 1.75v1.6M8 12.65v1.6M14.25 8h-1.6M3.35 8h-1.6M12.42 3.58l-1.13 1.13M4.71 11.29l-1.13 1.13M12.42 12.42l-1.13-1.13M4.71 4.71L3.58 3.58"/><circle cx="8" cy="8" r="4.6"/>""",
        Symbol.Grid => """<rect x="2.25" y="2.25" width="4.5" height="4.5" rx="1"/><rect x="9.25" y="2.25" width="4.5" height="4.5" rx="1"/><rect x="2.25" y="9.25" width="4.5" height="4.5" rx="1"/><rect x="9.25" y="9.25" width="4.5" height="4.5" rx="1"/>""",
        Symbol.List => """<path d="M5.75 4h8M5.75 8h8M5.75 12h8"/><path d="M2.4 4h.1M2.4 8h.1M2.4 12h.1"/>""",
        Symbol.Sidebar => """<rect x="1.75" y="2.75" width="12.5" height="10.5" rx="1.75"/><path d="M6 2.75v10.5"/>""",
        Symbol.Eye => """<path d="M1.6 8s2.4-4.4 6.4-4.4S14.4 8 14.4 8s-2.4 4.4-6.4 4.4S1.6 8 1.6 8z"/><circle cx="8" cy="8" r="1.9"/>""",
        Symbol.Image => """<rect x="1.75" y="2.75" width="12.5" height="10.5" rx="1.75"/><circle cx="5.75" cy="6.25" r="1.1"/><path d="M2.25 12l3.75-3.5 2.5 2.25 2-1.75 3.25 3"/>""",
        Symbol.Sun => """<circle cx="8" cy="8" r="2.75"/><path d="M8 1.75v1.25M8 13v1.25M14.25 8H13M3 8H1.75M12.42 3.58l-.88.88M4.46 11.54l-.88.88M12.42 12.42l-.88-.88M4.46 4.46l-.88-.88"/>""",
        Symbol.Moon => """<path d="M13.25 9.6A5.6 5.6 0 0 1 6.4 2.75a5.6 5.6 0 1 0 6.85 6.85z"/>""",
        Symbol.More => """<circle cx="3.5" cy="8" r=".9" fill="#000" stroke="none"/><circle cx="8" cy="8" r=".9" fill="#000" stroke="none"/><circle cx="12.5" cy="8" r=".9" fill="#000" stroke="none"/>""",
        Symbol.Filter => """<path d="M2.25 3.25h11.5L9.5 8.5v4.25l-3 1.25V8.5z"/>""",
        Symbol.SortAscending => """<path d="M8 12.5v-9M4.6 6.8L8 3.4l3.4 3.4"/>""",
        Symbol.SortDescending => """<path d="M8 3.5v9M4.6 9.2L8 12.6l3.4-3.4"/>""",
        Symbol.Star => """<path d="M8 1.9l1.85 3.85 4.2.55-3.07 2.92.78 4.18L8 11.38l-3.76 2.02.78-4.18L1.95 6.3l4.2-.55z"/>""",
        Symbol.Clock => """<circle cx="8" cy="8" r="5.9"/><path d="M8 4.6V8l2.3 1.5"/>""",
        Symbol.Sunburst => """<circle cx="8" cy="8" r="6.25"/><circle cx="8" cy="8" r="2.5"/><path d="M8 1.75v3.75M13.4 11.1L10.2 9.25M2.6 11.1l3.25-1.85"/>""",
        Symbol.Treemap => """<rect x="1.75" y="2.25" width="12.5" height="11.5" rx="1.5"/><path d="M8.5 2.25v11.5M1.75 9h6.75M8.5 6.5h5.75M11.5 6.5v7.25"/>""",
        Symbol.Palette => """<path d="M8 1.75a6.25 6.25 0 0 0 0 12.5c.9 0 1.4-.6 1.4-1.3 0-.9-.8-1.2-.8-2 0-.6.5-1.1 1.1-1.1h1.6a2.95 2.95 0 0 0 2.95-2.95C14.25 4.2 11.45 1.75 8 1.75z"/><circle cx="5" cy="7" r=".8"/><circle cx="7.5" cy="4.5" r=".8"/><circle cx="10.75" cy="5.5" r=".8"/>""",
        Symbol.CaptionMinimize => """<path d="M3 8.5h10"/>""",
        Symbol.CaptionMaximize => """<rect x="3.5" y="3.5" width="9" height="9" rx="1"/>""",
        Symbol.CaptionRestore => """<rect x="3.5" y="5.5" width="7" height="7" rx="1"/><path d="M5.5 3.5h5.5a1.5 1.5 0 0 1 1.5 1.5v5.5"/>""",
        Symbol.CaptionClose => """<path d="M3.5 3.5l9 9M12.5 3.5l-9 9"/>""",
    };

    /// <summary>The symbol's SVG document (cached; the same array every call, so the SVG renderer caches it too).</summary>
    public static byte[] Data(Symbol symbol)
    {
        ref byte[]? slot = ref s_cache[(int)symbol];
        return slot ??= Encoding.UTF8.GetBytes(
            (symbol is Symbol.CaptionMinimize or Symbol.CaptionMaximize or Symbol.CaptionRestore or Symbol.CaptionClose ? OpenThin : Open)
            + Body(symbol) + "</svg>");
    }

    /// <summary>An icon element <paramref name="size"/> px square, tinted <paramref name="color"/>.</summary>
    public static SvgElement Icon(IconSource icon, Hsla color, float size = 16) => icon.Element(color, size);
}
