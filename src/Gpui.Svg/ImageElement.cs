using System.Numerics;
using Gpui.Imaging;

namespace Gpui.Svg;

/// <summary>The content of an SVG <c>image</c> element: a decoded raster (premultiplied BGRA) or a nested document.</summary>
internal sealed class SvgImageContent
{
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[]? Bgra { get; init; }
    public SvgDocument? Nested { get; init; }

    public float IntrinsicWidth => Nested?.Width ?? Width;
    public float IntrinsicHeight => Nested?.Height ?? Height;

    /// <summary>
    /// Resolves an <c>href</c> as usvg's default resolvers do: data URLs by MIME type (or sniffed for
    /// <c>text/plain</c>), anything else through <paramref name="options"/>' image resolver. Nested
    /// SVGs keep the fonts but can't load further files.
    /// </summary>
    public static SvgImageContent? Load(string href, SvgOptions options)
    {
        byte[]? data;
        string? mime = null;
        if (href.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryDecodeDataUrl(href, out mime, out data))
            {
                return null;
            }
        }
        else
        {
            data = options.ImageResolver?.Load(href);
            if (data is null)
            {
                return null;
            }
            mime = href.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || href.EndsWith(".svgz", StringComparison.OrdinalIgnoreCase)
                ? "image/svg+xml"
                : "text/plain";
        }
        bool svg = mime switch
        {
            "image/svg+xml" => true,
            "image/png" or "image/jpg" or "image/jpeg" or "image/gif" or "image/webp" => false,
            "text/plain" => ImageDecoder.DetectFormat(data) is null && SvgDocument.LooksLikeSvg(data),
            _ => (bool?)null,
        } ?? false;
        if (mime is not ("image/svg+xml" or "image/png" or "image/jpg" or "image/jpeg" or "image/gif" or "image/webp" or "text/plain"))
        {
            return null;
        }
        try
        {
            if (svg)
            {
                SvgDocument nested = SvgDocument.Parse(data, options with { ImageResolver = null });
                return new SvgImageContent { Nested = nested };
            }
            if (ImageDecoder.TryDecode(data) is not { Frames.Count: > 0 } decoded)
            {
                return null;
            }
            ImageFrame frame = decoded.Frames[0];
            return new SvgImageContent { Width = frame.Width, Height = frame.Height, Bgra = frame.Pixels };
        }
        catch (Exception e) when (e is SvgFormatException or ImageFormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A <c>data:</c> URL's MIME type (lowercased, without parameters; text/plain when omitted) and payload.</summary>
    internal static bool TryDecodeDataUrl(string url, out string mime, out byte[] data)
    {
        mime = "text/plain";
        data = [];
        int comma = url.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return false;
        }
        string header = url[5..comma];
        string payload = url[(comma + 1)..];
        string[] parts = header.Split(';');
        if (parts[0].Trim().Length > 0)
        {
            mime = parts[0].Trim().ToLowerInvariant();
        }
        bool base64 = parts.Skip(1).Any(p => p.Trim().Equals("base64", StringComparison.OrdinalIgnoreCase));
        try
        {
            if (base64)
            {
                string clean = new([.. Uri.UnescapeDataString(payload).Where(c => !char.IsWhiteSpace(c))]);
                // Accept missing padding, as the data-url crate does.
                clean = clean.PadRight(clean.Length + ((4 - (clean.Length % 4)) % 4), '=');
                data = Convert.FromBase64String(clean);
            }
            else
            {
                data = System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            }
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>usvg's image placement: the rect from x/y/width/height and the view box the content is fitted into.</summary>
    public static (Vector2 RectMin, Vector2 RectSize, SvgTransform ImageTransform, bool Slice)? Place(SvgNode node, SvgImageContent content, (float W, float H) viewport)
    {
        float iw = content.IntrinsicWidth, ih = content.IntrinsicHeight;
        if (!(iw > 0) || !(ih > 0))
        {
            return null;
        }
        float x = Lengths.Parse(node.Attr("x"), viewport.W, 0);
        float y = Lengths.Parse(node.Attr("y"), viewport.H, 0);
        bool hasW = node.Attr("width") is { } ws && Lengths.TryParse(ws, viewport.W, out _);
        bool hasH = node.Attr("height") is { } hs && Lengths.TryParse(hs, viewport.H, out _);
        float w = Lengths.Parse(node.Attr("width"), viewport.W, iw);
        float h = Lengths.Parse(node.Attr("height"), viewport.H, ih);
        if (hasW && !hasH)
        {
            h = ih * (w / iw);
        }
        else if (hasH && !hasW)
        {
            w = iw * (h / ih);
        }
        return Place(content, x, y, w, h, node.Attr("preserveAspectRatio"));
    }

    /// <summary>Fits the content into the rect (x, y, w, h) per <paramref name="preserveAspectRatio"/>.</summary>
    public static (Vector2 RectMin, Vector2 RectSize, SvgTransform ImageTransform, bool Slice)? Place(SvgImageContent content, float x, float y, float w, float h, string? preserveAspectRatio)
    {
        float iw = content.IntrinsicWidth, ih = content.IntrinsicHeight;
        if (!(iw > 0) || !(ih > 0) || !(w > 0) || !(h > 0))
        {
            return null;
        }
        string par = (preserveAspectRatio ?? "xMidYMid meet").Trim();        if (par.StartsWith("defer", StringComparison.Ordinal))
        {
            par = par[5..].Trim();
        }
        bool none = par.StartsWith("none", StringComparison.Ordinal);
        bool slice = !none && par.EndsWith("slice", StringComparison.Ordinal);
        float vw, vh;
        if (none)
        {
            (vw, vh) = (w, h);
        }
        else
        {
            float s = slice ? MathF.Max(w / iw, h / ih) : MathF.Min(w / iw, h / ih);
            (vw, vh) = (iw * s, ih * s);
        }
        string align = par.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } p ? p[0] : "xMidYMid";
        float fx = none ? 0 : align.Contains("xMin", StringComparison.Ordinal) ? 0 : align.Contains("xMax", StringComparison.Ordinal) ? 1 : 0.5f;
        float fy = none ? 0 : align.Contains("YMin", StringComparison.Ordinal) ? 0 : align.Contains("YMax", StringComparison.Ordinal) ? 1 : 0.5f;
        float vx = x + ((w - vw) * fx), vy = y + ((h - vh) * fy);
        var transform = new SvgTransform(vw / iw, 0, 0, vh / ih, vx, vy);
        return (new Vector2(x, y), new Vector2(w, h), transform, slice);
    }
}
