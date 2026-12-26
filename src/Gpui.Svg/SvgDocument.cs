using System.Globalization;
using System.Numerics;
using System.Text;

namespace Gpui.Svg;

/// <summary>How a rendered SVG's pixels are produced.</summary>
public enum SvgRenderMode : byte
{
    /// <summary>One byte of coverage per pixel: what GPUI's monochrome SVG sprites use.</summary>
    AlphaMask,

    /// <summary>Premultiplied BGRA8, for SVGs shown as images.</summary>
    Bgra,
}

/// <summary>A rendered SVG.</summary>
public sealed record SvgRaster(int Width, int Height, SvgRenderMode Mode, byte[] Pixels);

/// <summary>
/// A parsed SVG document: the subset of SVG 1.1/2 used for icons and simple illustrations —
/// shapes and paths (all commands), groups, <c>use</c>/<c>defs</c>/<c>symbol</c>, nested
/// <c>svg</c>, transforms, fill and stroke (joins, caps, dashes), fill rules, opacity,
/// linear/radial gradients, clip paths, masks, <c>viewBox</c>/<c>preserveAspectRatio</c>,
/// presentation attributes, <c>style</c> attributes and simple <c>&lt;style&gt;</c> sheets, and
/// <c>currentColor</c>. Text, images, filters, patterns and markers are not rendered.
/// Immutable after parsing, so it can be rendered from several threads.
/// </summary>
public sealed class SvgDocument
{
    internal SvgNode Root { get; }

    internal Dictionary<string, SvgNode> Ids { get; } = new(StringComparer.Ordinal);

    private readonly Lock _textLock = new();
    private object? _textLayout;
    private readonly Dictionary<SvgNode, LaidOutText?> _laidOutText = [];

    /// <summary>Whether an <c>image</c> element embeds a raster (non-SVG) image (Rust's <c>contains_raster_image</c>).</summary>
    public bool ContainsRasterImage { get; private set; }

    /// <summary>What the document may load: fonts for text, files for images.</summary>
    public SvgOptions Options { get; }

    private SvgDocument(SvgNode root, SvgOptions? options)
    {
        Root = root;
        Options = options ?? SvgOptions.Default;
        LoadImages(root);
        Index(root);
        (Width, Height, ViewBox) = ComputeSize(root);
    }

    /// <summary>The intrinsic width in CSS pixels.</summary>
    public float Width { get; }

    /// <summary>The intrinsic height in CSS pixels.</summary>
    public float Height { get; }

    /// <summary>The root viewBox (x, y, width, height), if any.</summary>
    public (float X, float Y, float W, float H)? ViewBox { get; }

    public static SvgDocument Parse(string text) => Parse(text, null);

    public static SvgDocument Parse(string text, SvgOptions? options)
    {
        using var reader = new StringReader(text);
        return new SvgDocument(SvgParser.Parse(reader), options);
    }

    public static SvgDocument Parse(ReadOnlySpan<byte> utf8) => Parse(utf8, null);

    public static SvgDocument Parse(ReadOnlySpan<byte> utf8, SvgOptions? options)
    {
        if (utf8.Length >= 2 && utf8[0] == 0x1F && utf8[1] == 0x8B)
        {
            // svgz
            using var compressed = new MemoryStream(utf8.ToArray());
            using var gzip = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = gzip.Read(buffer)) > 0)
            {
                output.Write(buffer, 0, read);
                if (output.Length > 64 << 20)
                {
                    throw new SvgFormatException("Compressed SVG is too large.");
                }
            }
            return Parse(output.ToArray(), options);
        }
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            utf8 = utf8[3..];
        }
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(utf8);
        }
        catch (DecoderFallbackException e)
        {
            throw new SvgFormatException("SVG is not valid UTF-8.", e);
        }
        return Parse(text, options);
    }

    private readonly Dictionary<SvgNode, SvgImageContent> _images = [];

    /// <summary>Resolves and decodes every <c>image</c> element up front, as usvg does while parsing.</summary>
    private void LoadImages(SvgNode node)
    {
        foreach (SvgNode child in node.Children)
        {
            if (child.Name is "image" or "feImage" && child.Attr("href") is { Length: > 0 } href && !(child.Name == "feImage" && href.StartsWith('#'))
                && SvgImageContent.Load(href, Options) is { } content)
            {
                _images[child] = content;
                ContainsRasterImage |= content.Bgra is not null || content.Nested?.ContainsRasterImage == true;
            }
            if (!child.IsTextNode)
            {
                LoadImages(child);
            }
        }
    }

    internal SvgImageContent? ImageContent(SvgNode node) => _images.GetValueOrDefault(node);

    /// <summary>The image an <c>feImage</c> loads from a non-fragment <c>href</c> (loaded up front like <c>image</c> elements).</summary>
    internal SvgImageContent? FeImageContent(SvgNode node) => _images.GetValueOrDefault(node);

    /// <summary>The text element laid out as paths (cached: layout doesn't depend on the raster size).</summary>
    internal LaidOutText? LaidOut(SvgNode text, (float W, float H) viewport)
    {
        if (Options.FontResolver is not { } resolver)
        {
            return null;
        }
        lock (_textLock)
        {
            if (!_laidOutText.TryGetValue(text, out LaidOutText? laidOut))
            {
                laidOut = TextLayout.Layout(this, text, resolver, viewport);
                _laidOutText[text] = laidOut;
            }
            return laidOut;
        }
    }

    internal TextLayout TextLayoutFor(ISvgFontResolver resolver, Func<TextLayout> create)
    {
        _ = resolver;
        return (TextLayout)(_textLayout ??= create());
    }

    /// <summary>True if the bytes look like SVG (an XML document with an svg root).</summary>
    public static bool LooksLikeSvg(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B)
        {
            return true;
        }
        ReadOnlySpan<byte> head = data[..Math.Min(data.Length, 4096)];
        return head.IndexOf("<svg"u8) >= 0;
    }

    private void Index(SvgNode node)
    {
        if (node.Id is { Length: > 0 } id)
        {
            Ids.TryAdd(id, node);
        }
        foreach (SvgNode child in node.Children)
        {
            Index(child);
        }
    }

    internal static (float X, float Y, float W, float H)? ParseViewBox(string? text)
    {
        if (text is null)
        {
            return null;
        }
        List<float> v = Lengths.ParseList(text);
        return v.Count == 4 && v[2] > 0 && v[3] > 0 ? (v[0], v[1], v[2], v[3]) : null;
    }

    private static (float, float, (float, float, float, float)?) ComputeSize(SvgNode root)
    {
        var viewBox = ParseViewBox(root.Attr("viewBox"));
        float? width = ParseSize(root.Attr("width"), viewBox?.W);
        float? height = ParseSize(root.Attr("height"), viewBox?.H);
        float w, h;
        if (viewBox is { } vb)
        {
            w = width ?? (height is { } hh ? hh * vb.W / vb.H : vb.W);
            h = height ?? (width is { } ww ? ww * vb.H / vb.W : vb.H);
        }
        else
        {
            w = width ?? 100;
            h = height ?? 100;
        }
        if (!(w > 0) || !(h > 0) || !float.IsFinite(w) || !float.IsFinite(h))
        {
            throw new SvgFormatException("SVG has an invalid size.");
        }
        return (w, h, viewBox);
    }

    private static float? ParseSize(string? text, float? viewBoxLength)
    {
        if (text is null)
        {
            return null;
        }
        if (text.Trim().EndsWith('%'))
        {
            // Percentages of an unknown viewport: use the viewBox, as usvg does.
            return viewBoxLength is { } v && Lengths.TryParse(text, v, out float pct) ? pct : null;
        }
        if (!Lengths.TryParse(text, 0, out float value))
        {
            return null;
        }
        return value > 0 ? value : throw new SvgFormatException("SVG has a zero or negative size.");
    }

    /// <summary>The raster size for a requested width, keeping the intrinsic aspect ratio (as GPUI's renderer does).</summary>
    public (int Width, int Height) SizeForWidth(int width) =>
        (width, Math.Max(1, (int)(Height * (width / Width))));

    /// <summary>
    /// Renders the document stretched to <paramref name="width"/> × <paramref name="height"/>
    /// pixels.
    /// </summary>
    public SvgRaster Render(int width, int height, SvgRenderMode mode)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if ((long)width * height > 1L << 26)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "SVG raster is too large.");
        }
        using var renderer = new SvgRenderer(this, width, height);
        return renderer.Render(mode);
    }

    /// <summary>Renders an 8-bit coverage mask stretched to the given size.</summary>
    public byte[] RenderAlphaMask(int width, int height) => Render(width, height, SvgRenderMode.AlphaMask).Pixels;

    /// <summary>Renders premultiplied BGRA8 stretched to the given size.</summary>
    public byte[] RenderBgra(int width, int height) => Render(width, height, SvgRenderMode.Bgra).Pixels;

    internal static string Format(float v) => v.ToString(CultureInfo.InvariantCulture);
}
