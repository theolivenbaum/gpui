using Gpui.Svg;

namespace Gpui;

/// <summary>
/// SVG text fonts from the application's text system (Rust's <c>SvgFonts</c> in
/// <c>svg_renderer.rs</c>): generic families map through the platform, the first family the
/// platform has wins (<c>resolve_font_stack</c>), else the system UI font; fallbacks and font data
/// come from the platform. Thread-safe as far as the platform text system is.
/// </summary>
public sealed class SvgFonts(IPlatformTextSystem platform) : ISvgFontResolver
{
    public SvgFontKey? SelectFont(SvgFont font)
    {
        var descriptor = new Font(TextStyle.SystemUiFont, FontFeatures.Default, new FontWeight(font.Weight), font.Style switch
        {
            SvgFontStyle.Normal => FontStyle.Normal,
            SvgFontStyle.Italic => FontStyle.Italic,
            SvgFontStyle.Oblique => FontStyle.Oblique,
        });
        var names = new List<string>(font.Families.Count);
        foreach (SvgFontFamily family in font.Families)
        {
            string? name = family.Generic is not { } generic ? family.Name : generic switch
            {
                SvgGenericFamily.Serif => platform.GenericFontFamily(GenericFontFamily.Serif),
                SvgGenericFamily.SansSerif => platform.GenericFontFamily(GenericFontFamily.SansSerif),
                SvgGenericFamily.Monospace => platform.GenericFontFamily(GenericFontFamily.Monospace),
                SvgGenericFamily.Cursive => platform.GenericFontFamily(GenericFontFamily.Cursive),
                SvgGenericFamily.Fantasy => platform.GenericFontFamily(GenericFontFamily.Fantasy),
            };
            if (name is not null)
            {
                names.Add(name);
            }
        }
        for (int i = 0; i < names.Count; i++)
        {
            if (platform.FindFontId(descriptor with { Family = names[i] }) is not { } id)
            {
                continue;
            }
            // The families after the one found become its fallbacks (resolve_font_stack).
            if (i + 1 < names.Count && platform.FindFontId(descriptor with { Family = names[i], Fallbacks = names[(i + 1)..] }) is { } withFallbacks)
            {
                return new SvgFontKey(withFallbacks.Value);
            }
            return new SvgFontKey(id.Value);
        }
        return platform.FindFontId(descriptor with { Family = TextStyle.SystemUiFont }) is { } fallback ? new SvgFontKey(fallback.Value) : null;
    }

    public SvgFontKey? SelectFallback(int codepoint, SvgFont font, IReadOnlyList<SvgFontKey> used)
    {
        if (used.Count == 0)
        {
            return null;
        }
        var excluded = new FontId[used.Count];
        for (int i = 0; i < used.Count; i++)
        {
            excluded[i] = new FontId((uint)used[i].Value);
        }
        return platform.FallbackFont(excluded[0], codepoint, excluded) is { } id ? new SvgFontKey(id.Value) : null;
    }

    public SvgFontData? Load(SvgFontKey key) =>
        platform.FontData(new FontId((uint)key.Value)) is { } data ? new SvgFontData(data.Data, data.Index) : null;
}

/// <summary>
/// Files referenced by an SVG loaded from a path (Rust's <c>prepare_svg</c>): relative paths resolve
/// against the document's directory; up to 64 distinct paths, 128 MiB in all; missing, denied or
/// oversized files are omitted; URLs other than paths are ignored.
/// </summary>
public sealed class SvgFileImages(string directory) : ISvgImageResolver
{
    private const int MaxReferences = 64;
    private const long MaxReferencedBytes = 128L * 1024 * 1024;
    private readonly HashSet<string> _paths = new(StringComparer.Ordinal);
    private long _remaining = MaxReferencedBytes;

    public byte[]? Load(string href)
    {
        if (href.Length == 0 || href.StartsWith('#') || (!Path.IsPathRooted(href) && Uri.TryCreate(href, UriKind.Absolute, out _)))
        {
            return null;
        }
        string path = Path.Combine(directory, href);
        if (!_paths.Contains(path))
        {
            if (_paths.Count >= MaxReferences)
            {
                return null;
            }
            _paths.Add(path);
        }
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > _remaining)
            {
                return null;
            }
            byte[] data = File.ReadAllBytes(path);
            _remaining -= data.Length;
            return data;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
