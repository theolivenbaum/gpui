using Gpui.Svg;
using Gpui.Util.Collections;

namespace Gpui;

/// <summary>
/// Parses and rasterizes SVGs for <see cref="SvgElement"/> elements (Rust's <c>SvgRenderer</c>).
/// Parsed documents are cached by path; masks are cached by the sprite atlas.
/// </summary>
public sealed class SvgRenderer : IGlobal
{
    /// <summary>SVG masks rasterize at this multiple of their painted size, then the GPU (or software renderer) scales them down.</summary>
    public const float SmoothScaleFactor = 2f;

    private readonly Dictionary<string, SvgDocument?> _documents = new(StringComparer.Ordinal);
    private SvgOptions? _options;

    /// <summary>
    /// What documents parsed for the app may load (Rust's <c>parse_svg</c> resolvers): text uses the
    /// app's fonts; images resolve data URLs only.
    /// </summary>
    public SvgOptions Options(App cx) =>
        _options ??= new SvgOptions { FontResolver = new SvgFonts(cx.TextSystem.Platform) };

    /// <summary>The parsed document for an asset path (or for <paramref name="data"/>), or null if it can't be loaded.</summary>
    public SvgDocument? Document(string path, byte[]? data, App cx)
    {
        if (_documents.TryGetValue(path, out SvgDocument? cached))
        {
            return cached;
        }
        SvgDocument? document = null;
        byte[]? bytes = data ?? cx.AssetSource().Load(path);
        if (bytes is not null)
        {
            try
            {
                document = SvgDocument.Parse(bytes, Options(cx));
            }
            catch (SvgFormatException)
            {
                document = null; // logged by callers in Rust; cached so we don't retry every frame
            }
        }
        _documents[path] = document;
        return document;
    }

    /// <summary>Forgets a cached document, e.g. after its asset changed.</summary>
    public void Invalidate(string path) => _documents.Remove(path);

    /// <summary>
    /// Rasterizes an alpha mask whose width is <paramref name="size"/>'s width and whose height
    /// follows the intrinsic aspect ratio, capped at <paramref name="maxDimension"/> per side.
    /// </summary>
    public static RasterizedTile? RenderAlphaMask(SvgDocument document, Size<DevicePixels> size, int maxDimension = 8192)
    {
        int width = size.Width.Value;
        if (width <= 0 || size.Height.Value <= 0)
        {
            return null;
        }
        (int w, int h) = document.SizeForWidth(width);
        if (w > maxDimension || h > maxDimension)
        {
            float scale = (float)maxDimension / Math.Max(w, h);
            w = Math.Max(1, (int)(w * scale));
            h = Math.Max(1, (int)(h * scale));
        }
        byte[] mask = document.RenderAlphaMask(w, h);
        return new RasterizedTile(new Size<DevicePixels>(w, h), mask);
    }

    /// <summary>A stable atlas id for an SVG path.</summary>
    public static ulong PathHash(string path) => FxHasher.Hash(path);

    /// <summary>A stable cache path for raw SVG bytes.</summary>
    public static string DataPath(ReadOnlySpan<byte> data)
    {
        FxHasher hasher = default;
        hasher.Add(data);
        return $"__binary_svg__{hasher.Finish():x16}";
    }
}

public static class SvgRendererExtensions
{
    public static SvgRenderer SvgRenderer(this AppContextBase cx) => cx.DefaultGlobal<SvgRenderer>();
}
