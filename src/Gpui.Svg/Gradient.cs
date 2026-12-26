using System.Numerics;

namespace Gpui.Svg;

internal enum SpreadMethod : byte
{
    Pad,
    Reflect,
    Repeat,
}

/// <summary>A resolved linear or radial gradient, sampled per device pixel.</summary>
internal sealed class Gradient
{
    private const int LutSize = 256;
    private readonly Vector4[] _lut = new Vector4[LutSize];
    private readonly SvgTransform _deviceToGradient;
    private readonly bool _radial;
    private readonly Vector2 _p1, _p2; // linear: start/end; radial: focal / center
    private readonly float _r;
    private readonly SpreadMethod _spread;

    /// <summary>Set when the gradient degenerates to a single color.</summary>
    public SvgColor? SolidColor { get; private init; }

    private Gradient(SvgColor solid) => SolidColor = solid;

    private Gradient(List<(float Offset, SvgColor Color)> stops, SvgTransform deviceToGradient, bool radial, Vector2 p1, Vector2 p2, float r, SpreadMethod spread)
    {
        _deviceToGradient = deviceToGradient;
        _radial = radial;
        _p1 = p1;
        _p2 = p2;
        _r = r;
        _spread = spread;
        for (int i = 0; i < LutSize; i++)
        {
            float t = i / (float)(LutSize - 1);
            SvgColor c = Interpolate(stops, t);
            _lut[i] = new Vector4(c.R * c.A, c.G * c.A, c.B * c.A, c.A);
        }
    }

    private static SvgColor Interpolate(List<(float Offset, SvgColor Color)> stops, float t)
    {
        if (t <= stops[0].Offset)
        {
            return stops[0].Color;
        }
        for (int i = 1; i < stops.Count; i++)
        {
            if (t <= stops[i].Offset)
            {
                (float o0, SvgColor c0) = stops[i - 1];
                (float o1, SvgColor c1) = stops[i];
                float f = o1 > o0 ? (t - o0) / (o1 - o0) : 1;
                return new SvgColor(c0.R + ((c1.R - c0.R) * f), c0.G + ((c1.G - c0.G) * f), c0.B + ((c1.B - c0.B) * f), c0.A + ((c1.A - c0.A) * f));
            }
        }
        return stops[^1].Color;
    }

    /// <summary>The premultiplied RGBA color at a device position.</summary>
    public Vector4 Sample(float x, float y)
    {
        Vector2 p = _deviceToGradient.Apply(new Vector2(x, y));
        float t;
        if (!_radial)
        {
            Vector2 d = _p2 - _p1;
            t = Vector2.Dot(p - _p1, d) / d.LengthSquared();
        }
        else
        {
            // Focal point f = _p1, center c = _p2: find t with |p - f - t(c - f)| = t·r.
            Vector2 d = _p2 - _p1;
            Vector2 q = p - _p1;
            float a = d.LengthSquared() - (_r * _r);
            float b = Vector2.Dot(q, d);
            float c = q.LengthSquared();
            if (MathF.Abs(a) < 1e-9f)
            {
                t = b != 0 ? c / (2 * b) : 0;
            }
            else
            {
                float disc = (b * b) - (a * c);
                if (disc < 0)
                {
                    return default;
                }
                // The focus is inside the circle (a < 0): one root is ≥ 0, the other ≤ 0.
                float sq = MathF.Sqrt(disc);
                t = a < 0 ? (b - sq) / a : MathF.Max((b + sq) / a, (b - sq) / a);
            }
        }
        if (!float.IsFinite(t))
        {
            t = 0;
        }
        t = _spread switch
        {
            SpreadMethod.Pad => Math.Clamp(t, 0, 1),
            SpreadMethod.Repeat => t - MathF.Floor(t),
            SpreadMethod.Reflect => 1 - MathF.Abs((MathF.Abs(t) % 2) - 1),
        };
        return _lut[(int)((t * (LutSize - 1)) + 0.5f)];
    }

    public static Gradient? Resolve(SvgDocument doc, string id, (Vector2 Min, Vector2 Max)? bbox, SvgTransform ctm, SvgColor currentColor)
    {
        if (!doc.Ids.TryGetValue(id, out SvgNode? node) || node.Name is not ("linearGradient" or "radialGradient"))
        {
            return null;
        }
        bool radial = node.Name == "radialGradient";
        // The href chain supplies unspecified attributes and stops.
        var chain = new List<SvgNode>();
        for (SvgNode? n = node; n is not null && chain.Count < 16 && !chain.Contains(n);)
        {
            chain.Add(n);
            string? href = n.Attr("href");
            n = href is not null && href.StartsWith('#') ? doc.Ids.GetValueOrDefault(href[1..]) : null;
        }
        string? Attr(string name)
        {
            foreach (SvgNode n in chain)
            {
                if (n.Attr(name) is { } v)
                {
                    return v;
                }
            }
            return null;
        }
        var stops = new List<(float, SvgColor)>();
        foreach (SvgNode n in chain)
        {
            if (n.Children.Any(c => c.Name == "stop"))
            {
                float last = 0;
                foreach (SvgNode stop in n.Children.Where(c => c.Name == "stop"))
                {
                    float offset = Math.Clamp(Lengths.ParseFraction(stop.Attr("offset") ?? stop.Prop("offset"), 0), 0, 1);
                    offset = MathF.Max(offset, last);
                    last = offset;
                    string colorText = stop.Prop("stop-color") ?? "black";
                    SvgColor color = colorText == "currentColor"
                        ? (stop.Prop("color") is { } sc && SvgColor.TryParse(sc, out SvgColor own) ? own : currentColor)
                        : SvgColor.TryParse(colorText, out SvgColor parsed) ? parsed : SvgColor.Black;
                    float opacity = Math.Clamp(Lengths.ParseFraction(stop.Prop("stop-opacity"), 1), 0, 1);
                    stops.Add((offset, color.WithAlpha(color.A * opacity)));
                }
                break;
            }
        }
        if (stops.Count == 0)
        {
            return null; // paints nothing (and the fallback isn't used either; callers treat null as none-ish)
        }
        if (stops.Count == 1)
        {
            return new Gradient(stops[0].Item2);
        }
        bool userSpace = Attr("gradientUnits") == "userSpaceOnUse";
        SvgTransform toUser = SvgTransform.Identity;
        if (!userSpace)
        {
            if (bbox is not { } b || b.Max.X - b.Min.X <= 0 || b.Max.Y - b.Min.Y <= 0)
            {
                return null;
            }
            toUser = SvgTransform.Translate(b.Min.X, b.Min.Y).Then(SvgTransform.Scale(b.Max.X - b.Min.X, b.Max.Y - b.Min.Y));
        }
        if (Attr("gradientTransform") is { } gt)
        {
            toUser = toUser.Then(TransformParser.Parse(gt));
        }
        SvgTransform full = ctm.Then(toUser);
        if (!full.IsInvertible)
        {
            return new Gradient(stops[^1].Item2);
        }
        float Coord(string name, float fallback) => userSpace
            ? Lengths.Parse(Attr(name), 100, fallback)
            : Lengths.ParseFraction(Attr(name), fallback);
        SpreadMethod spread = Attr("spreadMethod") switch { "reflect" => SpreadMethod.Reflect, "repeat" => SpreadMethod.Repeat, _ => SpreadMethod.Pad };
        if (!radial)
        {
            var p1 = new Vector2(Coord("x1", 0), Coord("y1", 0));
            var p2 = new Vector2(Coord("x2", userSpace ? 100 : 1), Coord("y2", 0));
            if (Vector2.DistanceSquared(p1, p2) < 1e-12f)
            {
                return new Gradient(stops[^1].Item2);
            }
            return new Gradient(stops, full.Invert(), radial: false, p1, p2, 0, spread);
        }
        float half = userSpace ? 50 : 0.5f;
        var center = new Vector2(Coord("cx", half), Coord("cy", half));
        float r = Coord("r", half);
        var focal = new Vector2(Attr("fx") is null ? center.X : Coord("fx", center.X), Attr("fy") is null ? center.Y : Coord("fy", center.Y));
        if (r <= 0)
        {
            return new Gradient(stops[^1].Item2);
        }
        // Keep the focal point inside the circle, as SVG 1.1 requires.
        Vector2 fc = focal - center;
        if (fc.Length() > r * 0.999f)
        {
            focal = center + (Vector2.Normalize(fc) * r * 0.999f);
        }
        return new Gradient(stops, full.Invert(), radial: true, focal, center, r, spread);
    }
}
