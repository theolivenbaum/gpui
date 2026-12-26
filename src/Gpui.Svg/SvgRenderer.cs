using System.Buffers;
using System.Globalization;
using System.Numerics;

namespace Gpui.Svg;

internal enum PaintKind : byte
{
    None,
    Color,
    CurrentColor,
    Server,
    /// <summary><c>context-fill</c>: the fill of the shape a marker is drawn for.</summary>
    ContextFill,
    /// <summary><c>context-stroke</c>: the stroke of the shape a marker is drawn for.</summary>
    ContextStroke,
}

/// <summary>A fill or stroke paint: none, a color, currentColor, or a paint server with a fallback.</summary>
internal readonly record struct Paint(PaintKind Kind, SvgColor Color, string? ServerId, PaintKind FallbackKind, SvgColor Fallback)
{
    public static Paint None => new(PaintKind.None, default, null, PaintKind.None, default);

    public static Paint Black => new(PaintKind.Color, SvgColor.Black, null, PaintKind.None, default);

    public static bool TryParse(string text, out Paint paint)
    {
        text = text.Trim();
        paint = None;
        if (text == "none")
        {
            return true;
        }
        if (text == "currentColor")
        {
            paint = new Paint(PaintKind.CurrentColor, default, null, PaintKind.None, default);
            return true;
        }
        if (text is "context-fill" or "context-stroke")
        {
            paint = new Paint(text == "context-fill" ? PaintKind.ContextFill : PaintKind.ContextStroke, default, null, PaintKind.None, default);
            return true;
        }
        if (text.StartsWith("url(", StringComparison.Ordinal))
        {
            int close = text.IndexOf(')', StringComparison.Ordinal);
            if (close < 0)
            {
                return false;
            }
            string id = text[4..close].Trim().Trim('\'', '"');
            if (id.StartsWith('#'))
            {
                id = id[1..];
            }
            string rest = text[(close + 1)..].Trim();
            PaintKind fallbackKind = PaintKind.None;
            SvgColor fallback = default;
            if (rest == "currentColor")
            {
                fallbackKind = PaintKind.CurrentColor;
            }
            else if (rest.Length > 0 && rest != "none" && SvgColor.TryParse(rest, out fallback))
            {
                fallbackKind = PaintKind.Color;
            }
            paint = new Paint(PaintKind.Server, default, id, fallbackKind, fallback);
            return true;
        }
        if (SvgColor.TryParse(text, out SvgColor color))
        {
            paint = new Paint(PaintKind.Color, color, null, PaintKind.None, default);
            return true;
        }
        return false;
    }
}

/// <summary>Inherited presentation state.</summary>
internal sealed record RenderState
{
    public Paint Fill { get; init; } = Paint.Black;
    public float FillOpacity { get; init; } = 1;
    public SvgFillRule FillRule { get; init; } = SvgFillRule.NonZero;
    public Paint Stroke { get; init; } = Paint.None;
    public float StrokeOpacity { get; init; } = 1;
    public float StrokeWidth { get; init; } = 1;
    public StrokeLineCap LineCap { get; init; } = StrokeLineCap.Butt;
    public StrokeLineJoin LineJoin { get; init; } = StrokeLineJoin.Miter;
    public float MiterLimit { get; init; } = 4;
    public float[]? DashArray { get; init; }
    public float DashOffset { get; init; }
    public SvgColor Color { get; init; } = SvgColor.Black;
    public bool Visible { get; init; } = true;
    public SvgFillRule ClipRule { get; init; } = SvgFillRule.NonZero;

    public static readonly RenderState Initial = new();

    /// <summary>Applies a node's cascaded properties over the inherited state.</summary>
    public RenderState Derive(SvgNode node, float viewportDiagonal)
    {
        if (node.Properties.Count == 0)
        {
            return this;
        }
        RenderState s = this;
        foreach ((string name, string raw) in node.Properties)
        {
            string value = raw.Trim();
            if (value == "inherit")
            {
                continue;
            }
            switch (name)
            {
                case "color" when SvgColor.TryParse(value, out SvgColor c):
                    s = s with { Color = c };
                    break;
                case "fill" when Paint.TryParse(value, out Paint p):
                    s = s with { Fill = p };
                    break;
                case "stroke" when Paint.TryParse(value, out Paint p):
                    s = s with { Stroke = p };
                    break;
                case "fill-opacity":
                    s = s with { FillOpacity = Math.Clamp(Lengths.ParseFraction(value, s.FillOpacity), 0, 1) };
                    break;
                case "stroke-opacity":
                    s = s with { StrokeOpacity = Math.Clamp(Lengths.ParseFraction(value, s.StrokeOpacity), 0, 1) };
                    break;
                case "fill-rule":
                    s = s with { FillRule = value == "evenodd" ? SvgFillRule.EvenOdd : SvgFillRule.NonZero };
                    break;
                case "clip-rule":
                    s = s with { ClipRule = value == "evenodd" ? SvgFillRule.EvenOdd : SvgFillRule.NonZero };
                    break;
                case "stroke-width" when Lengths.TryParse(value, viewportDiagonal, out float w) && w >= 0:
                    s = s with { StrokeWidth = w };
                    break;
                case "stroke-linecap":
                    s = s with { LineCap = value switch { "round" => StrokeLineCap.Round, "square" => StrokeLineCap.Square, _ => StrokeLineCap.Butt } };
                    break;
                case "stroke-linejoin":
                    s = value switch
                    {
                        "miter" => s with { LineJoin = StrokeLineJoin.Miter },
                        "miter-clip" => s with { LineJoin = StrokeLineJoin.MiterClip },
                        "round" => s with { LineJoin = StrokeLineJoin.Round },
                        "bevel" => s with { LineJoin = StrokeLineJoin.Bevel },
                        _ => s, // usvg ignores unknown values (inherits)
                    };
                    break;
                case "stroke-miterlimit" when float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float m) && m >= 1:
                    s = s with { MiterLimit = m };
                    break;
                case "stroke-dasharray":
                    s = s with { DashArray = value == "none" ? null : [.. Lengths.ParseList(value)] };
                    break;
                case "stroke-dashoffset" when Lengths.TryParse(value, viewportDiagonal, out float o):
                    s = s with { DashOffset = o };
                    break;
                case "visibility":
                    s = s with { Visible = value is not ("hidden" or "collapse") };
                    break;
                default:
                    break;
            }
        }
        return s;
    }
}

/// <summary>A float RGBA (premultiplied) or alpha-only pixel buffer.</summary>
internal sealed class Layer(int width, int height, int channels) : IDisposable
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int Channels { get; } = channels;
    public float[] Data { get; } = Rent(width * height * channels);

    private static float[] Rent(int length)
    {
        float[] data = ArrayPool<float>.Shared.Rent(length);
        Array.Clear(data, 0, length);
        return data;
    }

    public void Dispose() => ArrayPool<float>.Shared.Return(Data);
}

/// <summary>Walks the document tree and rasterizes it into layers.</summary>
internal sealed partial class SvgRenderer : IDisposable
{
    private const float Tolerance = 0.03f;
    private const int MaxUseDepth = 24;
    private readonly SvgDocument _doc;
    private readonly int _width, _height;
    private readonly Rasterizer _raster = new();
    private readonly float[] _coverage;
    private readonly HashSet<SvgNode> _active = [];
    private float _viewportDiagonal;
    private (float W, float H) _viewport;

    /// <summary>The pixels a filter layer may cover, in this renderer's pixel space (resvg's <c>max_bbox</c>).</summary>
    private readonly Filters.IntRect _maxBbox;

    public SvgRenderer(SvgDocument doc, int width, int height)
    {
        _doc = doc;
        _width = width;
        _height = height;
        _raster.Reset(width, height);
        _coverage = ArrayPool<float>.Shared.Rent(width * height);
        // Up to twice the canvas size beyond each edge.
        _maxBbox = new Filters.IntRect(SatMul(width, -2), SatMul(height, -2), SatMul(width, 3), SatMul(height, 3));
    }

    /// <summary>A renderer for a layer of the same document (filter content), sharing the parent's state.</summary>
    private SvgRenderer(SvgRenderer parent, int width, int height, Filters.IntRect maxBbox)
        : this(parent._doc, width, height)
    {
        _viewport = parent._viewport;
        _viewportDiagonal = parent._viewportDiagonal;
        _active = parent._active;
        _maxBbox = maxBbox;
        _markerContext = parent._markerContext;
    }

    private static int SatMul(int a, int b) => (int)Math.Clamp((long)a * b, int.MinValue, int.MaxValue);

    public void Dispose()
    {
        _raster.Dispose();
        ArrayPool<float>.Shared.Return(_coverage);
    }

    public SvgRaster Render(SvgRenderMode mode)
    {
        SvgNode root = _doc.Root;
        var viewBox = _doc.ViewBox;
        _viewport = viewBox is { } vb ? (vb.W, vb.H) : (_doc.Width, _doc.Height);
        _viewportDiagonal = MathF.Sqrt(((_viewport.W * _viewport.W) + (_viewport.H * _viewport.H)) / 2);
        SvgTransform ctm = SvgTransform.Scale(_width / _doc.Width, _height / _doc.Height)
            .Then(ViewBoxTransform(viewBox, _doc.Width, _doc.Height, root.Attr("preserveAspectRatio")));
        using var layer = new Layer(_width, _height, mode == SvgRenderMode.AlphaMask ? 1 : 4);
        RenderState state = RenderState.Initial.Derive(root, _viewportDiagonal);
        RenderChildrenIsolated(root, ctm, state, layer);
        return mode switch
        {
            SvgRenderMode.AlphaMask => new SvgRaster(_width, _height, mode, ToAlpha(layer)),
            SvgRenderMode.Bgra => new SvgRaster(_width, _height, mode, ToBgra(layer)),
        };
    }

    private static byte[] ToAlpha(Layer layer)
    {
        int n = layer.Width * layer.Height;
        var bytes = new byte[n];
        float[] d = layer.Data;
        for (int i = 0; i < n; i++)
        {
            bytes[i] = (byte)((Math.Clamp(d[i], 0, 1) * 255) + 0.5f);
        }
        return bytes;
    }

    private static byte[] ToBgra(Layer layer)
    {
        int n = layer.Width * layer.Height;
        var bytes = new byte[n * 4];
        float[] d = layer.Data;
        for (int i = 0; i < n; i++)
        {
            float a = Math.Clamp(d[(i * 4) + 3], 0, 1);
            bytes[(i * 4) + 0] = (byte)((Math.Clamp(d[(i * 4) + 2], 0, a) * 255) + 0.5f);
            bytes[(i * 4) + 1] = (byte)((Math.Clamp(d[(i * 4) + 1], 0, a) * 255) + 0.5f);
            bytes[(i * 4) + 2] = (byte)((Math.Clamp(d[i * 4], 0, a) * 255) + 0.5f);
            bytes[(i * 4) + 3] = (byte)((a * 255) + 0.5f);
        }
        return bytes;
    }

    internal static SvgTransform ViewBoxTransform((float X, float Y, float W, float H)? viewBox, float width, float height, string? preserveAspectRatio)
    {
        if (viewBox is not { } vb)
        {
            return SvgTransform.Identity;
        }
        string par = (preserveAspectRatio ?? "xMidYMid meet").Trim();
        if (par.StartsWith("defer", StringComparison.Ordinal))
        {
            par = par[5..].Trim();
        }
        float sx = width / vb.W, sy = height / vb.H;
        if (par.StartsWith("none", StringComparison.Ordinal))
        {
            return SvgTransform.Scale(sx, sy).Then(SvgTransform.Translate(-vb.X, -vb.Y));
        }
        bool slice = par.EndsWith("slice", StringComparison.Ordinal);
        float s = slice ? MathF.Max(sx, sy) : MathF.Min(sx, sy);
        string align = par.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } parts ? parts[0] : "xMidYMid";
        float fx = align.Contains("xMin", StringComparison.Ordinal) ? 0 : align.Contains("xMax", StringComparison.Ordinal) ? 1 : 0.5f;
        float fy = align.Contains("YMin", StringComparison.Ordinal) ? 0 : align.Contains("YMax", StringComparison.Ordinal) ? 1 : 0.5f;
        float tx = (width - (vb.W * s)) * fx;
        float ty = (height - (vb.H * s)) * fy;
        return SvgTransform.Translate(tx, ty).Then(SvgTransform.Scale(s, s)).Then(SvgTransform.Translate(-vb.X, -vb.Y));
    }

    // ---- Tree walk -------------------------------------------------------------------------

    private static bool IsNeverRendered(string name) => name is "defs" or "symbol" or "clipPath" or "mask" or "linearGradient"
        or "radialGradient" or "pattern" or "marker" or "style" or "title" or "desc" or "metadata"
        or "filter" or "script" or "foreignObject" or "stop" or "font" or "font-face" or "cursor" or "view";

    private void RenderChildrenIsolated(SvgNode node, SvgTransform ctm, RenderState state, Layer target)
    {
        if (node.Name == "switch")
        {
            foreach (SvgNode child in node.Children)
            {
                if (!IsNeverRendered(child.Name))
                {
                    RenderNode(child, ctm, state, target, 0);
                    break;
                }
            }
            return;
        }
        foreach (SvgNode child in node.Children)
        {
            RenderNode(child, ctm, state, target, 0);
        }
    }

    private void RenderNode(SvgNode node, SvgTransform ctm, RenderState parentState, Layer target, int useDepth, SvgNode? useSite = null)
    {
        if (IsNeverRendered(node.Name) && useSite is null)
        {
            return;
        }
        if (node.Prop("display") == "none")
        {
            return;
        }
        if (node.Attr("transform") is { } transform)
        {
            ctm = ctm.Then(TransformParser.Parse(transform));
        }
        RenderState state = parentState.Derive(node, _viewportDiagonal);
        float opacity = Math.Clamp(Lengths.ParseFraction(node.Prop("opacity"), 1), 0, 1);
        if (opacity <= 0)
        {
            return;
        }
        SvgNode? clip = Reference(node.Prop("clip-path"), "clipPath");
        SvgNode? mask = Reference(node.Prop("mask"), "mask");
        if (node.Prop("clip-path") is { } clipRef && clipRef != "none" && clip is null)
        {
            return; // A reference to a missing clip path disables rendering, per spec.
        }
        if (!TryConvertFilters(node, out List<Filters.FilterGraph> filters))
        {
            return; // An invalid filter reference disables rendering, as in usvg.
        }
        if (filters.Count > 0)
        {
            RenderFiltered(node, ctm, state, target, useDepth, useSite, filters, opacity, clip, mask);
            return;
        }
        bool isolate = opacity < 1 || clip is not null || mask is not null;
        if (!isolate)
        {
            RenderContent(node, ctm, state, target, useDepth, useSite);
            return;
        }
        using var layer = new Layer(_width, _height, target.Channels);
        RenderContent(node, ctm, state, layer, useDepth, useSite);
        if (clip is not null)
        {
            ApplyClip(layer, clip, node, ctm);
        }
        if (mask is not null)
        {
            ApplyMask(layer, mask, node, ctm, state);
        }
        CompositeLayer(layer, target, opacity);
    }

    private SvgNode? Reference(string? value, string expectedName)
    {
        if (value is null || !value.StartsWith("url(", StringComparison.Ordinal))
        {
            return null;
        }
        int close = value.IndexOf(')', StringComparison.Ordinal);
        if (close < 0)
        {
            return null;
        }
        string id = value[4..close].Trim().Trim('\'', '"').TrimStart('#');
        return _doc.Ids.TryGetValue(id, out SvgNode? node) && node.Name == expectedName ? node : null;
    }

    private SvgNode? Href(SvgNode node)
    {
        string? href = node.Attr("href");
        if (href is null || !href.StartsWith('#'))
        {
            return null;
        }
        return _doc.Ids.GetValueOrDefault(href[1..]);
    }

    private void RenderContent(SvgNode node, SvgTransform ctm, RenderState state, Layer target, int useDepth, SvgNode? useSite)
    {
        switch (node.Name)
        {
            case "g" or "a" or "switch":
                RenderChildren(node, ctm, state, target, useDepth);
                break;
            case "svg":
                RenderNestedSvg(node, ctm, state, target, useDepth, useSite);
                break;
            case "symbol":
                RenderNestedSvg(node, ctm, state, target, useDepth, useSite);
                break;
            case "use":
                RenderUse(node, ctm, state, target, useDepth);
                break;
            case "text":
                RenderText(node, ctm, state, target);
                break;
            case "image":
                RenderImageElement(node, ctm, state, target);
                break;
            default:
                if (Shapes.Build(node, _viewport) is { } path && state.Visible)
                {
                    PaintShapeInOrder(node, path, ctm, state, target);
                }
                break;
        }
    }

    private void RenderChildren(SvgNode node, SvgTransform ctm, RenderState state, Layer target, int useDepth)
    {
        if (node.Name == "switch")
        {
            foreach (SvgNode child in node.Children)
            {
                if (!IsNeverRendered(child.Name))
                {
                    RenderNode(child, ctm, state, target, useDepth);
                    break;
                }
            }
            return;
        }
        foreach (SvgNode child in node.Children)
        {
            RenderNode(child, ctm, state, target, useDepth);
        }
    }

    private void RenderNestedSvg(SvgNode node, SvgTransform ctm, RenderState state, Layer target, int useDepth, SvgNode? useSite)
    {
        bool isRoot = ReferenceEquals(node, _doc.Root);
        float x = Lengths.Parse(node.Attr("x"), _viewport.W, 0);
        float y = Lengths.Parse(node.Attr("y"), _viewport.H, 0);
        float w = Lengths.Parse(useSite?.Attr("width") ?? node.Attr("width"), _viewport.W, _viewport.W);
        float h = Lengths.Parse(useSite?.Attr("height") ?? node.Attr("height"), _viewport.H, _viewport.H);
        if (isRoot || w <= 0 || h <= 0)
        {
            if (!isRoot)
            {
                return;
            }
        }
        var viewBox = SvgDocument.ParseViewBox(node.Attr("viewBox"));
        SvgTransform inner = isRoot ? ctm : ctm.Then(SvgTransform.Translate(x, y)).Then(ViewBoxTransform(viewBox, w, h, node.Attr("preserveAspectRatio")));
        (float, float) saved = _viewport;
        if (viewBox is { } vb && !isRoot)
        {
            _viewport = (vb.W, vb.H);
        }
        RenderChildren(node, inner, state, target, useDepth);
        _viewport = saved;
    }

    private void RenderUse(SvgNode use, SvgTransform ctm, RenderState state, Layer target, int useDepth)
    {
        SvgNode? referenced = Href(use);
        if (referenced is null || useDepth >= MaxUseDepth || !_active.Add(referenced))
        {
            return; // missing, too deep, or a reference cycle
        }
        try
        {
            float x = Lengths.Parse(use.Attr("x"), _viewport.W, 0);
            float y = Lengths.Parse(use.Attr("y"), _viewport.H, 0);
            ctm = ctm.Then(SvgTransform.Translate(x, y));
            RenderNode(referenced, ctm, state, target, useDepth + 1, referenced.Name is "symbol" or "svg" ? use : null);
        }
        finally
        {
            _active.Remove(referenced);
        }
    }

    // ---- Images ----------------------------------------------------------------------------

    /// <summary>Renders the document's content into <paramref name="target"/> with <paramref name="ctm"/> (a nested SVG image).</summary>
    private void RenderRootInto(Layer target, SvgTransform ctm)
    {
        SvgNode root = _doc.Root;
        var viewBox = _doc.ViewBox;
        _viewport = viewBox is { } vb ? (vb.W, vb.H) : (_doc.Width, _doc.Height);
        _viewportDiagonal = MathF.Sqrt(((_viewport.W * _viewport.W) + (_viewport.H * _viewport.H)) / 2);
        SvgTransform inner = ctm.Then(ViewBoxTransform(viewBox, _doc.Width, _doc.Height, root.Attr("preserveAspectRatio")));
        RenderChildrenIsolated(root, inner, RenderState.Initial.Derive(root, _viewportDiagonal), target);
    }

    /// <summary>An <c>image</c> element: a raster sampled bilinearly, or a nested document, clipped as usvg clips it.</summary>
    private void RenderImageElement(SvgNode node, SvgTransform ctm, RenderState state, Layer target)
    {
        if (!state.Visible || _doc.ImageContent(node) is not { } content || SvgImageContent.Place(node, content, _viewport) is not { } place)
        {
            return;
        }
        SvgTransform t = ctm.Then(place.ImageTransform);
        if (!t.IsInvertible)
        {
            return;
        }
        DrawImageContent(content, ctm, place, node.FindProp("image-rendering") is not ("optimizeSpeed" or "pixelated" or "crisp-edges"), target,
            clipNested: node.Prop("opacity") is not null || node.Prop("clip-path") is not null || node.Prop("mask") is not null || node.Prop("filter") is not null);
    }

    /// <summary>Draws placed image content: a raster sampled bicubically, or a nested document, clipped as usvg clips it.</summary>
    private void DrawImageContent(SvgImageContent content, SvgTransform ctm, (Vector2 RectMin, Vector2 RectSize, SvgTransform ImageTransform, bool Slice) place,
        bool smooth, Layer target, bool clipNested)
    {
        SvgTransform t = ctm.Then(place.ImageTransform);
        if (!t.IsInvertible)
        {
            return;
        }
        using var layer = new Layer(_width, _height, target.Channels);
        if (content.Nested is { } nested)
        {
            using var renderer = new SvgRenderer(nested, _width, _height);
            // Not clipped to its own viewport: resvg draws a nested document's overflow too, except
            // that a group layer (opacity, clip, mask, filter) is only as large as the image's box.
            renderer.RenderRootInto(layer, t);
            if (clipNested)
            {
                ClipToRect(layer, t, Vector2.Zero, new Vector2(nested.Width, nested.Height));
            }
        }
        else
        {
            DrawRaster(layer, content, t, smooth);
            ClipToRect(layer, t, Vector2.Zero, new Vector2(content.Width, content.Height));
        }
        if (place.Slice)
        {
            ClipToRect(layer, ctm, place.RectMin, place.RectSize);
        }
        CompositeLayer(layer, target, 1);
    }

    /// <summary>Multiplies the layer by the coverage of a rectangle in the user space of <paramref name="t"/>.</summary>
    private void ClipToRect(Layer layer, SvgTransform t, Vector2 min, Vector2 size)
    {
        var rect = new SvgPath();
        rect.MoveTo(min);
        rect.LineTo(min + new Vector2(size.X, 0));
        rect.LineTo(min + size);
        rect.LineTo(min + new Vector2(0, size.Y));
        rect.Close();
        foreach (Polyline line in rect.Flatten(t, Tolerance))
        {
            _raster.AddPolygon(line.Points, SvgTransform.Identity);
        }
        Array.Clear(_coverage, 0, _width * _height);
        _raster.Resolve(SvgFillRule.NonZero, _coverage);
        MultiplyLayer(layer, _coverage);
    }

    /// <summary>Samples a premultiplied BGRA raster through the inverse of <paramref name="t"/> at each pixel center.</summary>
    private void DrawRaster(Layer layer, SvgImageContent image, SvgTransform t, bool smooth)
    {
        SvgTransform inverse = t.Invert();
        // tiny-skia samples the nearest texel when the image is only translated.
        smooth &= !(inverse.A == 1 && inverse.B == 0 && inverse.C == 0 && inverse.D == 1);
        int iw = image.Width, ih = image.Height;
        byte[] src = image.Bgra!;
        Vector2[] corners = [t.Apply(Vector2.Zero), t.Apply(new Vector2(iw, 0)), t.Apply(new Vector2(iw, ih)), t.Apply(new Vector2(0, ih))];
        float minX = corners.Min(c => c.X), maxX = corners.Max(c => c.X), minY = corners.Min(c => c.Y), maxY = corners.Max(c => c.Y);
        int x0 = Math.Max(0, (int)MathF.Floor(minX)), x1 = Math.Min(_width - 1, (int)MathF.Ceiling(maxX));
        int y0 = Math.Max(0, (int)MathF.Floor(minY)), y1 = Math.Min(_height - 1, (int)MathF.Ceiling(maxY));
        float[] d = layer.Data;
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                Vector2 p = inverse.Apply(new Vector2(x + 0.5f, y + 0.5f));
                // Pixels the image only partly covers sample the padded edge; the caller clips by coverage.
                Vector4 c = smooth ? Bicubic(src, iw, ih, p.X, p.Y) : Texel(src, iw, Math.Clamp((int)MathF.Floor(p.X), 0, iw - 1), Math.Clamp((int)MathF.Floor(p.Y), 0, ih - 1));
                int i = (y * _width) + x;
                if (layer.Channels == 1)
                {
                    d[i] = c.W;
                }
                else
                {
                    d[(i * 4) + 0] = c.X;
                    d[(i * 4) + 1] = c.Y;
                    d[(i * 4) + 2] = c.Z;
                    d[(i * 4) + 3] = c.W;
                }
            }
        }
    }

    /// <summary>A texel as premultiplied RGBA in 0..1.</summary>
    private static Vector4 Texel(byte[] bgra, int width, int x, int y)
    {
        int i = ((y * width) + x) * 4;
        return new Vector4(bgra[i + 2], bgra[i + 1], bgra[i], bgra[i + 3]) / 255f;
    }

    /// <summary>tiny-skia's bicubic sampler (resvg's quality for <c>optimizeQuality</c> images), edges padded.</summary>
    private static Vector4 Bicubic(byte[] bgra, int width, int height, float x, float y)
    {
        static float Near(float t) => (((((-21f / 18) * t) + (27f / 18)) * t) + (9f / 18)) * t + (1f / 18);
        static float Far(float t) => t * t * (((7f / 18) * t) - (6f / 18));
        float fx = (x + 0.5f) - MathF.Floor(x + 0.5f), fy = (y + 0.5f) - MathF.Floor(y + 0.5f);
        Span<float> wx = [Far(1 - fx), Near(1 - fx), Near(fx), Far(fx)];
        Span<float> wy = [Far(1 - fy), Near(1 - fy), Near(fy), Far(fy)];
        Vector4 sum = Vector4.Zero;
        for (int j = 0; j < 4; j++)
        {
            int ty = Math.Clamp((int)MathF.Floor(y - 1.5f + j), 0, height - 1);
            for (int i = 0; i < 4; i++)
            {
                int tx = Math.Clamp((int)MathF.Floor(x - 1.5f + i), 0, width - 1);
                sum += Texel(bgra, width, tx, ty) * (wx[i] * wy[j]);
            }
        }
        float a = Math.Clamp(sum.W, 0, 1);
        return new Vector4(Math.Clamp(sum.X, 0, a), Math.Clamp(sum.Y, 0, a), Math.Clamp(sum.Z, 0, a), a);
    }

    // ---- Text ------------------------------------------------------------------------------

    /// <summary>Paints a text element's glyph and decoration paths, each with its tspan's style.</summary>
    private void RenderText(SvgNode text, SvgTransform ctm, RenderState textState, Layer target)
    {
        if (_doc.LaidOut(text, _viewport) is not { } laidOut)
        {
            return;
        }
        foreach (TextPathPart part in laidOut.Parts)
        {
            if (!part.Visible)
            {
                continue;
            }
            // The fill rule doesn't apply to text (SVG 2 text rendering order).
            RenderState state = StateWithin(text, part.StyleNode, textState) with { FillRule = SvgFillRule.NonZero };
            PaintShape(part.Path, ctm, state, target, laidOut.Bounds);
        }
    }

    /// <summary>The style of <paramref name="node"/>, a descendant of <paramref name="ancestor"/> whose state is known.</summary>
    private RenderState StateWithin(SvgNode ancestor, SvgNode node, RenderState ancestorState)
    {
        if (ReferenceEquals(node, ancestor))
        {
            return ancestorState;
        }
        var chain = new List<SvgNode>();
        for (SvgNode? n = node; n is not null && !ReferenceEquals(n, ancestor); n = n.Parent)
        {
            chain.Add(n);
        }
        if (chain.Count == 0 || !ReferenceEquals(chain[^1].Parent, ancestor))
        {
            // A decoration declared above the text element: derive from the root.
            RenderState s = RenderState.Initial;
            var full = new List<SvgNode>();
            for (SvgNode? n = node; n is not null; n = n.Parent)
            {
                full.Add(n);
            }
            for (int i = full.Count - 1; i >= 0; i--)
            {
                s = s.Derive(full[i], _viewportDiagonal);
            }
            return s;
        }
        RenderState state = ancestorState;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            state = state.Derive(chain[i], _viewportDiagonal);
        }
        return state;
    }

    // ---- Shapes ----------------------------------------------------------------------------

    private void PaintShape(SvgPath path, SvgTransform ctm, RenderState state, Layer target, (Vector2 Min, Vector2 Max)? objectBounds = null)
    {
        PaintFill(path, ctm, state, target, objectBounds);
        PaintStroke(path, ctm, state, target, objectBounds);
    }

    private void PaintFill(SvgPath path, SvgTransform ctm, RenderState state, Layer target, (Vector2 Min, Vector2 Max)? objectBounds = null)
    {
        if (!ctm.IsInvertible)
        {
            return;
        }
        var bounds = objectBounds ?? path.Bounds();
        if (state.Fill.Kind != PaintKind.None)
        {
            foreach (Polyline line in path.Flatten(ctm, Tolerance))
            {
                _raster.AddPolygon(line.Points, SvgTransform.Identity);
            }
            (int minY, int maxY) = _raster.Resolve(state.FillRule, _coverage);
            Composite(target, minY, maxY, state.Fill, state.FillOpacity, state, bounds, ctm);
        }
    }

    private void PaintStroke(SvgPath path, SvgTransform ctm, RenderState state, Layer target, (Vector2 Min, Vector2 Max)? objectBounds = null)
    {
        if (!ctm.IsInvertible)
        {
            return;
        }
        var bounds = objectBounds ?? path.Bounds();
        if (state.Stroke.Kind != PaintKind.None && state.StrokeWidth > 0)
        {
            float scale = MathF.Max(ctm.MeanScale, 1e-6f);
            float userTolerance = Tolerance / scale;
            List<Polyline> lines = path.Flatten(SvgTransform.Identity, userTolerance);
            var style = new StrokeStyle(state.StrokeWidth, state.LineCap, state.LineJoin, state.MiterLimit, state.DashArray, state.DashOffset);
            foreach (List<Vector2> piece in Stroker.Stroke(lines, style, userTolerance))
            {
                _raster.AddPolygon(piece, ctm);
            }
            (int minY, int maxY) = _raster.Resolve(SvgFillRule.NonZero, _coverage);
            Composite(target, minY, maxY, state.Stroke, state.StrokeOpacity, state, bounds, ctm);
        }
    }

    /// <summary>Composites the current coverage, painted with <paramref name="paint"/>, over the target rows.</summary>
    private void Composite(Layer target, int minY, int maxY, Paint paint, float opacity, RenderState state, (Vector2 Min, Vector2 Max)? bounds, SvgTransform ctm)
    {
        if (maxY < minY)
        {
            return;
        }
        if (paint.Kind is PaintKind.ContextFill or PaintKind.ContextStroke)
        {
            // The paint of the shape whose marker this is, with that shape's bounding box and transform.
            if (_markerContext is not { } context)
            {
                return;
            }
            paint = paint.Kind == PaintKind.ContextFill ? context.State.Fill : context.State.Stroke;
            if (paint.Kind is PaintKind.ContextFill or PaintKind.ContextStroke)
            {
                return;
            }
            state = context.State;
            bounds = context.Bounds;
            ctm = context.Ctm;
        }
        Gradient? gradient = null;
        SvgColor color;
        switch (paint.Kind)
        {
            case PaintKind.Color:
                color = paint.Color;
                break;
            case PaintKind.CurrentColor:
                color = state.Color;
                break;
            case PaintKind.Server:
                if (_doc.Ids.TryGetValue(paint.ServerId!, out SvgNode? server) && server.Name == "pattern")
                {
                    switch (ResolvePattern(server, bounds, ctm))
                    {
                        case { } tile:
                            CompositePattern(target, minY, maxY, tile, opacity);
                            return;
                        case null when _patternPaintsNothing:
                            return;
                        case null:
                            break;
                    }
                }
                else
                {
                    gradient = Gradient.Resolve(_doc, paint.ServerId!, bounds, ctm, state.Color);
                }
                if (gradient is null)
                {
                    switch (paint.FallbackKind)
                    {
                        case PaintKind.Color:
                            color = paint.Fallback;
                            break;
                        case PaintKind.CurrentColor:
                            color = state.Color;
                            break;
                        default:
                            return;
                    }
                }
                else if (gradient.SolidColor is { } solid)
                {
                    color = solid;
                    gradient = null;
                }
                else
                {
                    color = default;
                }
                break;
            case PaintKind.None or PaintKind.ContextFill or PaintKind.ContextStroke:
            default:
                return;
        }
        float[] d = target.Data;
        int w = _width;
        if (gradient is null)
        {
            // resvg paints solid colors as RGBA8: the alpha (color alpha × opacity) is rounded to 8 bits.
            float a = MathF.Floor((Math.Clamp(color.A * opacity, 0, 1) * 255) + 0.5f) / 255;
            if (a <= 0)
            {
                return;
            }
            float r = color.R * a, g = color.G * a, b = color.B * a;
            for (int y = minY; y <= maxY; y++)
            {
                ReadOnlySpan<float> cov = _coverage.AsSpan(y * w, w);
                if (target.Channels == 1)
                {
                    Span<float> row = d.AsSpan(y * w, w);
                    for (int x = 0; x < w; x++)
                    {
                        float sa = cov[x] * a;
                        row[x] = sa + (row[x] * (1 - sa));
                    }
                }
                else
                {
                    Span<float> row = d.AsSpan(y * w * 4, w * 4);
                    for (int x = 0; x < w; x++)
                    {
                        float c = cov[x];
                        if (c <= 0)
                        {
                            continue;
                        }
                        float sa = c * a;
                        float k = 1 - sa;
                        int i = x * 4;
                        row[i] = (c * r) + (row[i] * k);
                        row[i + 1] = (c * g) + (row[i + 1] * k);
                        row[i + 2] = (c * b) + (row[i + 2] * k);
                        row[i + 3] = sa + (row[i + 3] * k);
                    }
                }
            }
            return;
        }
        for (int y = minY; y <= maxY; y++)
        {
            ReadOnlySpan<float> cov = _coverage.AsSpan(y * w, w);
            for (int x = 0; x < w; x++)
            {
                float c = cov[x];
                if (c <= 0)
                {
                    continue;
                }
                Vector4 px = gradient.Sample(x + 0.5f, y + 0.5f) * (c * opacity); // premultiplied RGBA
                float k = 1 - px.W;
                if (target.Channels == 1)
                {
                    d[(y * w) + x] = px.W + (d[(y * w) + x] * k);
                }
                else
                {
                    int i = ((y * w) + x) * 4;
                    d[i] = px.X + (d[i] * k);
                    d[i + 1] = px.Y + (d[i + 1] * k);
                    d[i + 2] = px.Z + (d[i + 2] * k);
                    d[i + 3] = px.W + (d[i + 3] * k);
                }
            }
        }
    }

    private static void CompositeLayer(Layer source, Layer target, float opacity)
    {
        float[] s = source.Data, d = target.Data;
        int n = source.Width * source.Height;
        if (source.Channels == 1)
        {
            for (int i = 0; i < n; i++)
            {
                float a = s[i] * opacity;
                d[i] = a + (d[i] * (1 - a));
            }
            return;
        }
        for (int i = 0; i < n * 4; i += 4)
        {
            float a = s[i + 3] * opacity;
            if (a <= 0)
            {
                continue;
            }
            float k = 1 - a;
            d[i] = (s[i] * opacity) + (d[i] * k);
            d[i + 1] = (s[i + 1] * opacity) + (d[i + 1] * k);
            d[i + 2] = (s[i + 2] * opacity) + (d[i + 2] * k);
            d[i + 3] = a + (d[i + 3] * k);
        }
    }

    private static void MultiplyLayer(Layer layer, float[] mask)
    {
        float[] d = layer.Data;
        int n = layer.Width * layer.Height;
        int c = layer.Channels;
        for (int i = 0; i < n; i++)
        {
            float m = mask[i];
            for (int k = 0; k < c; k++)
            {
                d[(i * c) + k] *= m;
            }
        }
    }

    // ---- Clipping and masking ----------------------------------------------------------------

    private (Vector2 Min, Vector2 Max)? ObjectBounds(SvgNode node, SvgTransform transform, int depth = 0)
    {
        if (depth > MaxUseDepth || node.Prop("display") == "none")
        {
            return null;
        }
        SvgPath? shape = Shapes.Build(node, _viewport);
        if (node.Name == "image" && _doc.ImageContent(node) is { } image && SvgImageContent.Place(node, image, _viewport) is { } place)
        {
            shape = new SvgPath();
            shape.MoveTo(place.RectMin);
            shape.LineTo(place.RectMin + place.RectSize);
        }
        if (node.Name == "text")
        {
            if (_doc.LaidOut(node, _viewport)?.Bounds is not { } tb)
            {
                return null;
            }
            shape = new SvgPath();
            shape.MoveTo(tb.Min);
            shape.LineTo(tb.Max);
        }
        if (shape is { } path)
        {
            (Vector2 Min, Vector2 Max)? local = path.Bounds();
            if (local is not { } b)
            {
                return null;
            }
            Vector2[] corners = [transform.Apply(b.Min), transform.Apply(new Vector2(b.Max.X, b.Min.Y)), transform.Apply(b.Max), transform.Apply(new Vector2(b.Min.X, b.Max.Y))];
            return (Vector2.Min(Vector2.Min(corners[0], corners[1]), Vector2.Min(corners[2], corners[3])),
                Vector2.Max(Vector2.Max(corners[0], corners[1]), Vector2.Max(corners[2], corners[3])));
        }
        (Vector2 Min, Vector2 Max)? result = null;
        IEnumerable<SvgNode> children = node.Name == "use" && Href(node) is { } r ? [r] : node.Children;
        foreach (SvgNode child in children)
        {
            if (IsNeverRendered(child.Name) && node.Name != "use")
            {
                continue;
            }
            SvgTransform t = transform;
            if (node.Name == "use")
            {
                t = t.Then(SvgTransform.Translate(Lengths.Parse(node.Attr("x"), _viewport.W, 0), Lengths.Parse(node.Attr("y"), _viewport.H, 0)));
            }
            if (child.Attr("transform") is { } ct)
            {
                t = t.Then(TransformParser.Parse(ct));
            }
            if (ObjectBounds(child, t, depth + 1) is { } cb)
            {
                result = result is { } acc ? (Vector2.Min(acc.Min, cb.Min), Vector2.Max(acc.Max, cb.Max)) : cb;
            }
        }
        return result;
    }

    private static SvgTransform BoundingBoxUnits((Vector2 Min, Vector2 Max) b) =>
        SvgTransform.Translate(b.Min.X, b.Min.Y).Then(SvgTransform.Scale(b.Max.X - b.Min.X, b.Max.Y - b.Min.Y));

    private void ApplyClip(Layer layer, SvgNode clip, SvgNode element, SvgTransform ctm)
    {
        float[] mask = ArrayPool<float>.Shared.Rent(_width * _height);
        try
        {
            Array.Clear(mask, 0, _width * _height);
            SvgTransform t = ctm;
            if (clip.Attr("transform") is { } ct)
            {
                t = t.Then(TransformParser.Parse(ct));
            }
            if (clip.Attr("clipPathUnits") == "objectBoundingBox")
            {
                if (ObjectBounds(element, SvgTransform.Identity) is not { } b || b.Max.X <= b.Min.X || b.Max.Y <= b.Min.Y)
                {
                    MultiplyLayer(layer, mask);
                    return;
                }
                t = t.Then(BoundingBoxUnits(b));
            }
            RenderState clipState = RenderState.Initial.Derive(clip, _viewportDiagonal);
            foreach (SvgNode child in clip.Children)
            {
                AddClipChild(child, t, clipState, mask, 0);
            }
            MultiplyLayer(layer, mask);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(mask);
        }
    }

    private void AddClipChild(SvgNode child, SvgTransform t, RenderState parent, float[] mask, int depth)
    {
        if (child.Prop("display") == "none" || depth > MaxUseDepth)
        {
            return;
        }
        if (child.Attr("transform") is { } transform)
        {
            t = t.Then(TransformParser.Parse(transform));
        }
        RenderState state = parent.Derive(child, _viewportDiagonal);
        if (child.Name == "use")
        {
            if (Href(child) is { } referenced && referenced.Name != "use")
            {
                t = t.Then(SvgTransform.Translate(Lengths.Parse(child.Attr("x"), _viewport.W, 0), Lengths.Parse(child.Attr("y"), _viewport.H, 0)));
                AddClipChild(referenced, t, state, mask, depth + 1);
            }
            return;
        }
        if (!state.Visible || Shapes.Build(child, _viewport) is not { } path || !t.IsInvertible)
        {
            return;
        }
        foreach (Polyline line in path.Flatten(t, Tolerance))
        {
            _raster.AddPolygon(line.Points, SvgTransform.Identity);
        }
        (int minY, int maxY) = _raster.Resolve(state.ClipRule, _coverage);
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = 0; x < _width; x++)
            {
                int i = (y * _width) + x;
                float c = _coverage[i];
                mask[i] = c + (mask[i] * (1 - c));
            }
        }
    }

    private void ApplyMask(Layer layer, SvgNode maskNode, SvgNode element, SvgTransform ctm, RenderState state)
    {
        (Vector2 Min, Vector2 Max)? bbox = ObjectBounds(element, SvgTransform.Identity);
        bool bboxUnits = maskNode.Attr("maskUnits") != "userSpaceOnUse";
        float x, y, w, h;
        if (bboxUnits)
        {
            if (bbox is not { } b || b.Max.X <= b.Min.X || b.Max.Y <= b.Min.Y)
            {
                MultiplyLayer(layer, new float[_width * _height]);
                return;
            }
            Vector2 size = b.Max - b.Min;
            x = b.Min.X + (Lengths.ParseFraction(maskNode.Attr("x"), -0.1f) * size.X);
            y = b.Min.Y + (Lengths.ParseFraction(maskNode.Attr("y"), -0.1f) * size.Y);
            w = Lengths.ParseFraction(maskNode.Attr("width"), 1.2f) * size.X;
            h = Lengths.ParseFraction(maskNode.Attr("height"), 1.2f) * size.Y;
        }
        else
        {
            x = Lengths.Parse(maskNode.Attr("x"), _viewport.W, -0.1f * _viewport.W);
            y = Lengths.Parse(maskNode.Attr("y"), _viewport.H, -0.1f * _viewport.H);
            w = Lengths.Parse(maskNode.Attr("width"), _viewport.W, 1.2f * _viewport.W);
            h = Lengths.Parse(maskNode.Attr("height"), _viewport.H, 1.2f * _viewport.H);
        }
        SvgTransform contentTransform = ctm;
        if (maskNode.Attr("maskContentUnits") == "objectBoundingBox")
        {
            if (bbox is not { } b)
            {
                return;
            }
            contentTransform = ctm.Then(BoundingBoxUnits(b));
        }
        using var content = new Layer(_width, _height, 4);
        if (_active.Add(maskNode))
        {
            try
            {
                RenderState maskState = RenderState.Initial.Derive(maskNode, _viewportDiagonal);
                foreach (SvgNode child in maskNode.Children)
                {
                    RenderNode(child, contentTransform, maskState, content, 0);
                }
            }
            finally
            {
                _active.Remove(maskNode);
            }
        }
        // The mask region.
        var region = new SvgPath();
        region.MoveTo(new Vector2(x, y));
        region.LineTo(new Vector2(x + w, y));
        region.LineTo(new Vector2(x + w, y + h));
        region.LineTo(new Vector2(x, y + h));
        region.Close();
        foreach (Polyline line in region.Flatten(ctm, Tolerance))
        {
            _raster.AddPolygon(line.Points, SvgTransform.Identity);
        }
        float[] values = new float[_width * _height];
        (int minY, int maxY) = _raster.Resolve(SvgFillRule.NonZero, _coverage);
        bool alphaMask = maskNode.Prop("mask-type") == "alpha";
        float[] c = content.Data;
        for (int py = Math.Max(minY, 0); py <= maxY; py++)
        {
            for (int px = 0; px < _width; px++)
            {
                int i = (py * _width) + px;
                float m = alphaMask ? c[(i * 4) + 3] : (0.2125f * c[i * 4]) + (0.7154f * c[(i * 4) + 1]) + (0.0721f * c[(i * 4) + 2]);
                values[i] = m * _coverage[i];
            }
        }
        _ = state;
        MultiplyLayer(layer, values);
    }
}

/// <summary>Builds the geometry of basic shapes and paths in user units.</summary>
internal static class Shapes
{
    public static SvgPath? Build(SvgNode node, (float W, float H) viewport)
    {
        float diag = MathF.Sqrt(((viewport.W * viewport.W) + (viewport.H * viewport.H)) / 2);
        float X(string name, float fallback = 0) => Lengths.Parse(node.Attr(name), viewport.W, fallback);
        float Y(string name, float fallback = 0) => Lengths.Parse(node.Attr(name), viewport.H, fallback);
        switch (node.Name)
        {
            case "path":
                return node.Attr("d") is { } d && PathDataParser.Parse(d) is { IsEmpty: false } p ? p : null;
            case "rect":
            {
                float x = X("x"), y = Y("y"), w = X("width"), h = Y("height");
                if (!(w > 0) || !(h > 0))
                {
                    return null;
                }
                string? rxText = node.Attr("rx"), ryText = node.Attr("ry");
                float rx = rxText is null || rxText == "auto" ? -1 : X("rx");
                float ry = ryText is null || ryText == "auto" ? -1 : Y("ry");
                if (rx < 0 && ry < 0)
                {
                    rx = ry = 0;
                }
                else if (rx < 0)
                {
                    rx = ry;
                }
                else if (ry < 0)
                {
                    ry = rx;
                }
                rx = MathF.Min(rx, w / 2);
                ry = MathF.Min(ry, h / 2);
                var path = new SvgPath();
                if (rx <= 0 || ry <= 0)
                {
                    path.MoveTo(new Vector2(x, y));
                    path.LineTo(new Vector2(x + w, y));
                    path.LineTo(new Vector2(x + w, y + h));
                    path.LineTo(new Vector2(x, y + h));
                    path.Close();
                    return path;
                }
                path.MoveTo(new Vector2(x + rx, y));
                path.LineTo(new Vector2(x + w - rx, y));
                PathDataParser.ArcTo(path, new Vector2(x + w - rx, y), rx, ry, 0, false, true, new Vector2(x + w, y + ry));
                path.LineTo(new Vector2(x + w, y + h - ry));
                PathDataParser.ArcTo(path, new Vector2(x + w, y + h - ry), rx, ry, 0, false, true, new Vector2(x + w - rx, y + h));
                path.LineTo(new Vector2(x + rx, y + h));
                PathDataParser.ArcTo(path, new Vector2(x + rx, y + h), rx, ry, 0, false, true, new Vector2(x, y + h - ry));
                path.LineTo(new Vector2(x, y + ry));
                PathDataParser.ArcTo(path, new Vector2(x, y + ry), rx, ry, 0, false, true, new Vector2(x + rx, y));
                path.Close();
                return path;
            }
            case "circle":
            {
                float r = Lengths.Parse(node.Attr("r"), diag, 0);
                return r > 0 ? Ellipse(X("cx"), Y("cy"), r, r) : null;
            }
            case "ellipse":
            {
                string? rxText = node.Attr("rx"), ryText = node.Attr("ry");
                float rx = rxText is null || rxText == "auto" ? -1 : X("rx");
                float ry = ryText is null || ryText == "auto" ? -1 : Y("ry");
                if (rx < 0)
                {
                    rx = ry;
                }
                if (ry < 0)
                {
                    ry = rx;
                }
                return rx > 0 && ry > 0 ? Ellipse(X("cx"), Y("cy"), rx, ry) : null;
            }
            case "line":
            {
                var path = new SvgPath();
                path.MoveTo(new Vector2(X("x1"), Y("y1")));
                path.LineTo(new Vector2(X("x2"), Y("y2")));
                return path;
            }
            case "polyline" or "polygon":
            {
                List<float> v = Lengths.ParseList(node.Attr("points"));
                if (v.Count < 4)
                {
                    return null;
                }
                var path = new SvgPath();
                path.MoveTo(new Vector2(v[0], v[1]));
                for (int i = 2; i + 1 < v.Count; i += 2)
                {
                    path.LineTo(new Vector2(v[i], v[i + 1]));
                }
                if (node.Name == "polygon")
                {
                    path.Close();
                }
                return path;
            }
            default:
                return null;
        }
    }

    private static SvgPath Ellipse(float cx, float cy, float rx, float ry)
    {
        const float K = 0.5522847498f;
        var path = new SvgPath();
        path.MoveTo(new Vector2(cx + rx, cy));
        path.CubicTo(new Vector2(cx + rx, cy + (K * ry)), new Vector2(cx + (K * rx), cy + ry), new Vector2(cx, cy + ry));
        path.CubicTo(new Vector2(cx - (K * rx), cy + ry), new Vector2(cx - rx, cy + (K * ry)), new Vector2(cx - rx, cy));
        path.CubicTo(new Vector2(cx - rx, cy - (K * ry)), new Vector2(cx - (K * rx), cy - ry), new Vector2(cx, cy - ry));
        path.CubicTo(new Vector2(cx + (K * rx), cy - ry), new Vector2(cx + rx, cy - (K * ry)), new Vector2(cx + rx, cy));
        path.Close();
        return path;
    }
}
