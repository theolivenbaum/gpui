using System.Numerics;
using Gpui.Svg;

namespace Gpui;

/// <summary>How a stroked path's segments meet (lyon's <c>LineJoin</c>).</summary>
public enum LineJoin : byte
{
    Miter,
    /// <summary>A miter cut off at the miter limit instead of beveled past it.</summary>
    MiterClip,
    Round,
    Bevel,
}

/// <summary>How a stroked path's open ends are drawn (lyon's <c>LineCap</c>).</summary>
public enum LineCap : byte
{
    Butt,
    Round,
    Square,
}

/// <summary>
/// Stroke parameters (GPUI's <c>StrokeOptions</c>). Defaults match Rust's: 1 px, miter joins (beveled past a miter
/// limit of 4 line widths), butt caps. Caps apply to the ends of open contours and dashes; closed contours join at
/// their start.
/// </summary>
public readonly record struct StrokeOptions(float LineWidth = 1, LineJoin LineJoin = LineJoin.Miter, LineCap LineCap = LineCap.Butt, float MiterLimit = 4)
{
    /// <summary>Rust's defaults (a struct's implicit parameterless constructor would zero the width and miter limit).</summary>
    public StrokeOptions()
        : this(1)
    {
    }
}

/// <summary>Fill parameters (GPUI's <c>FillOptions</c>). Rust's default rule is even-odd.</summary>
public readonly record struct FillOptions(FillRule FillRule)
{
    /// <summary>Rust's default: even-odd.</summary>
    public FillOptions()
        : this(FillRule.EvenOdd)
    {
    }
}

/// <summary>Strokes, arcs and polygons for <see cref="PathBuilder"/>, ported from GPUI's lyon-based builder.</summary>
public sealed partial class PathBuilder
{
    private readonly List<bool> _contourClosed = [];
    private float[]? _dashArray;

    /// <summary>A builder for a filled path (Rust's <c>PathBuilder::fill</c>).</summary>
    public static PathBuilder Fill() => new();

    /// <summary>A builder for a stroked path of the given width (Rust's <c>PathBuilder::stroke</c>).</summary>
    public static PathBuilder Stroke(Pixels width) => new() { StrokeOptions = new StrokeOptions(width.Value) };

    /// <summary>Stroke options; null for a filled path.</summary>
    public StrokeOptions? StrokeOptions { get; set; }

    public bool IsStroke => StrokeOptions is not null;

    /// <summary>Sets the stroke style (Rust's <c>with_style(PathStyle::Stroke(options))</c>).</summary>
    public PathBuilder WithStyle(StrokeOptions options)
    {
        StrokeOptions = options;
        return this;
    }

    /// <summary>Makes this a filled path with <paramref name="options"/>' rule (Rust's <c>with_style(PathStyle::Fill(options))</c>).</summary>
    public PathBuilder WithStyle(FillOptions options)
    {
        StrokeOptions = null;
        FillRule = options.FillRule;
        return this;
    }

    private Matrix3x2? _transform;

    /// <summary>The transform applied to the path's points when it is painted or outlined (null for none).</summary>
    public Matrix3x2? Transformation => _transform;

    /// <summary>
    /// Transforms the path's points by <paramref name="transform"/> when it is painted, replacing any earlier transform
    /// (Rust's <c>transform</c>). A stroke is outlined after the transform, so its width isn't scaled.
    /// </summary>
    public PathBuilder Transform(Matrix3x2 transform)
    {
        _transform = transform;
        return this;
    }

    /// <summary>Translates the path by <paramref name="offset"/>, after any earlier transform (Rust's <c>translate</c>).</summary>
    public PathBuilder Translate(Point<Pixels> offset) => Then(Matrix3x2.CreateTranslation(offset.X.Value, offset.Y.Value));

    /// <summary>Scales the path about the origin, after any earlier transform (Rust's <c>scale</c>).</summary>
    public PathBuilder Scale(float scale) => Then(Matrix3x2.CreateScale(scale));

    /// <summary>Rotates the path about the origin by <paramref name="degrees"/> (clockwise on screen), after any earlier transform (Rust's <c>rotate</c>).</summary>
    public PathBuilder Rotate(float degrees) => Then(Matrix3x2.CreateRotation(degrees * MathF.PI / 180f));

    private PathBuilder Then(Matrix3x2 next)
    {
        _transform = _transform is { } current ? current * next : next;
        return this;
    }

    /// <summary>Equivalent to <see cref="ArcTo"/> with <paramref name="to"/> relative to the current point (Rust's <c>relative_arc_to</c>).</summary>
    public PathBuilder RelativeArcTo(Point<Pixels> radii, Pixels xRotation, bool largeArc, bool sweep, Point<Pixels> to)
    {
        EnsureOpen();
        return ArcTo(radii, xRotation, largeArc, sweep, new Point<Pixels>(_current.X + to.X.Value, _current.Y + to.Y.Value));
    }

    /// <summary>Dashes the stroke with alternating on/off lengths (Rust's <c>dash_array</c>).</summary>
    public PathBuilder DashArray(params ReadOnlySpan<Pixels> dashes)
    {
        _dashArray = new float[dashes.Length];
        for (int i = 0; i < dashes.Length; i++)
        {
            _dashArray[i] = dashes[i].Value;
        }
        return this;
    }

    /// <summary>Adds a polygon through <paramref name="points"/>, closed if <paramref name="closed"/> (Rust's <c>add_polygon</c>).</summary>
    public PathBuilder AddPolygon(ReadOnlySpan<Point<Pixels>> points, bool closed)
    {
        if (points.IsEmpty)
        {
            return this;
        }
        MoveTo(points[0]);
        for (int i = 1; i < points.Length; i++)
        {
            LineTo(points[i]);
        }
        if (closed)
        {
            Close();
        }
        return this;
    }

    /// <summary>
    /// An elliptical arc to <paramref name="to"/> with radii <paramref name="radii"/>, rotated by <paramref name="xRotation"/>
    /// degrees (SVG's endpoint parameterization, Rust's <c>arc_to</c>).
    /// </summary>
    public PathBuilder ArcTo(Point<Pixels> radii, Pixels xRotation, bool largeArc, bool sweep, Point<Pixels> to)
    {
        EnsureOpen();
        Vector2 from = _current, end = ToVector(to);
        if (from == end)
        {
            return this;
        }
        float rx = MathF.Abs(radii.X.Value), ry = MathF.Abs(radii.Y.Value);
        if (rx == 0 || ry == 0)
        {
            return LineTo(to);
        }
        // SVG 1.1 implementation notes F.6.5: endpoint to center parameterization.
        (float sin, float cos) = MathF.SinCos(xRotation.Value * MathF.PI / 180f);
        Vector2 half = (from - end) / 2;
        float x1 = (cos * half.X) + (sin * half.Y);
        float y1 = (-sin * half.X) + (cos * half.Y);
        float lambda = (x1 * x1 / (rx * rx)) + (y1 * y1 / (ry * ry));
        if (lambda > 1)
        {
            float k = MathF.Sqrt(lambda);
            rx *= k;
            ry *= k;
        }
        float rx2 = rx * rx, ry2 = ry * ry;
        float num = (rx2 * ry2) - (rx2 * y1 * y1) - (ry2 * x1 * x1);
        float den = (rx2 * y1 * y1) + (ry2 * x1 * x1);
        float coef = den == 0 ? 0 : MathF.Sqrt(MathF.Max(0, num / den));
        if (largeArc == sweep)
        {
            coef = -coef;
        }
        float cxp = coef * rx * y1 / ry;
        float cyp = -coef * ry * x1 / rx;
        Vector2 mid = (from + end) / 2;
        float cx = (cos * cxp) - (sin * cyp) + mid.X;
        float cy = (sin * cxp) + (cos * cyp) + mid.Y;
        float theta1 = MathF.Atan2((y1 - cyp) / ry, (x1 - cxp) / rx);
        float theta2 = MathF.Atan2((-y1 - cyp) / ry, (-x1 - cxp) / rx);
        float delta = theta2 - theta1;
        if (!sweep && delta > 0)
        {
            delta -= 2 * MathF.PI;
        }
        else if (sweep && delta < 0)
        {
            delta += 2 * MathF.PI;
        }
        float radius = MathF.Max(rx, ry);
        float maxStep = 2 * MathF.Acos(Math.Clamp(1 - (Tolerance / radius), -1f, 1f));
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Abs(delta) / MathF.Max(maxStep, 1e-3f)), 1, 1024);
        for (int i = 1; i <= steps; i++)
        {
            float angle = theta1 + (delta * i / steps);
            (float s, float c) = MathF.SinCos(angle);
            Vector2 p = i == steps ? end : new Vector2((cos * rx * c) - (sin * ry * s) + cx, (sin * rx * c) + (cos * ry * s) + cy);
            Vertices.Add(p);
        }
        _current = end;
        return this;
    }

    /// <summary>
    /// The region this path's stroke covers, as a new filled builder of non-zero polygons (what
    /// <see cref="Window.PaintPath"/> fills for a stroke; the private <c>stroke_outline</c> of Rust's <c>build</c>). The
    /// stroke uses <see cref="StrokeOptions"/> (the default 1 px stroke when this is a fill builder) and the dash array,
    /// after <see cref="Transformation"/>; the outline has no transform of its own. Use it to hit-test a stroke or to
    /// combine it with other contours. The caller disposes the result.
    /// </summary>
    public PathBuilder StrokeOutline()
    {
        EndContour(closed: false);
        StrokeOptions options = StrokeOptions ?? new StrokeOptions();
        Matrix3x2 transform = _transform ?? Matrix3x2.Identity;
        var lines = new List<Polyline>(ContourEnds.Count);
        int start = 0;
        ReadOnlySpan<Vector2> vertices = Vertices.AsReadOnlySpan();
        ReadOnlySpan<int> ends = ContourEnds.AsReadOnlySpan();
        for (int i = 0; i < ends.Length; i++)
        {
            var line = new Polyline { Closed = _contourClosed[i] };
            for (int v = start; v < ends[i]; v++)
            {
                line.Points.Add(Vector2.Transform(vertices[v], transform));
            }
            lines.Add(line);
            start = ends[i];
        }
        var style = new StrokeStyle(
            options.LineWidth,
            options.LineCap switch
            {
                LineCap.Butt => StrokeLineCap.Butt,
                LineCap.Round => StrokeLineCap.Round,
                LineCap.Square => StrokeLineCap.Square,
            },
            options.LineJoin switch
            {
                LineJoin.Miter => StrokeLineJoin.Miter,
                LineJoin.MiterClip => StrokeLineJoin.MiterClip,
                LineJoin.Round => StrokeLineJoin.Round,
                LineJoin.Bevel => StrokeLineJoin.Bevel,
            },
            options.MiterLimit,
            _dashArray,
            0);
        var outline = new PathBuilder { FillRule = FillRule.NonZero };
        foreach (List<Vector2> polygon in Stroker.Stroke(lines, style, Tolerance))
        {
            if (polygon.Count < 3)
            {
                continue;
            }
            outline.MoveTo(new Point<Pixels>(polygon[0].X, polygon[0].Y));
            for (int i = 1; i < polygon.Count; i++)
            {
                outline.LineTo(new Point<Pixels>(polygon[i].X, polygon[i].Y));
            }
            outline.Close();
        }
        return outline;
    }
}
