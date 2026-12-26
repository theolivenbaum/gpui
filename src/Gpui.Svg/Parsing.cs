using System.Globalization;
using System.Numerics;

namespace Gpui.Svg;

/// <summary>A cursor over attribute text for numbers, flags and separators.</summary>
internal ref struct Scanner(ReadOnlySpan<char> text)
{
    private readonly ReadOnlySpan<char> _text = text;
    private int _pos;

    public readonly bool AtEnd => _pos >= _text.Length;

    public readonly char Peek => _pos < _text.Length ? _text[_pos] : '\0';

    public readonly ReadOnlySpan<char> Rest => _text[_pos..];

    public void Advance(int count = 1) => _pos += count;

    public int Position
    {
        readonly get => _pos;
        set => _pos = value;
    }

    public readonly string Slice(int start, int end) => new(_text[start..end]);

    public void SkipSpaces()
    {
        while (_pos < _text.Length && IsSpace(_text[_pos]))
        {
            _pos++;
        }
    }

    public void SkipSpacesAndComma()
    {
        SkipSpaces();
        if (_pos < _text.Length && _text[_pos] == ',')
        {
            _pos++;
            SkipSpaces();
        }
    }

    public static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    public bool TryNumber(out float value)
    {
        SkipSpaces();
        int start = _pos;
        int p = _pos;
        if (p < _text.Length && _text[p] is '+' or '-')
        {
            p++;
        }
        bool digits = false;
        while (p < _text.Length && char.IsAsciiDigit(_text[p]))
        {
            p++;
            digits = true;
        }
        if (p < _text.Length && _text[p] == '.')
        {
            p++;
            while (p < _text.Length && char.IsAsciiDigit(_text[p]))
            {
                p++;
                digits = true;
            }
        }
        if (!digits)
        {
            value = 0;
            return false;
        }
        if (p < _text.Length && _text[p] is 'e' or 'E')
        {
            int q = p + 1;
            if (q < _text.Length && _text[q] is '+' or '-')
            {
                q++;
            }
            if (q < _text.Length && char.IsAsciiDigit(_text[q]))
            {
                while (q < _text.Length && char.IsAsciiDigit(_text[q]))
                {
                    q++;
                }
                p = q;
            }
        }
        if (!float.TryParse(_text[start..p], NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }
        _pos = p;
        return true;
    }

    /// <summary>An arc flag: a single 0 or 1 that needn't be separated from what follows.</summary>
    public bool TryFlag(out bool flag)
    {
        SkipSpaces();
        if (_pos < _text.Length && _text[_pos] is '0' or '1')
        {
            flag = _text[_pos] == '1';
            _pos++;
            SkipSpacesAndComma();
            return true;
        }
        flag = false;
        return false;
    }
}

internal static class PathDataParser
{
    /// <summary>
    /// Parses SVG path data. As the spec requires, an error stops parsing but keeps the path
    /// rendered up to it.
    /// </summary>
    public static SvgPath Parse(ReadOnlySpan<char> d)
    {
        var path = new SvgPath();
        var s = new Scanner(d);
        Vector2 pen = default, start = default, lastControl = default;
        char previous = ' ';
        char command = ' ';
        while (true)
        {
            s.SkipSpaces();
            if (s.AtEnd)
            {
                break;
            }
            char c = s.Peek;
            if (char.IsAsciiLetter(c))
            {
                command = c;
                s.Advance();
            }
            else if (command == ' ' || !(char.IsAsciiDigit(c) || c is '-' or '+' or '.'))
            {
                break;
            }
            else if (command is 'M')
            {
                command = 'L'; // implicit lineto after moveto
            }
            else if (command is 'm')
            {
                command = 'l';
            }
            else if (command is 'Z' or 'z')
            {
                break;
            }
            bool relative = char.IsAsciiLetterLower(command);
            Vector2 origin = relative ? pen : default;
            bool ok = false;
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    if (Point(ref s, out Vector2 m))
                    {
                        ok = true;
                        pen = start = origin + m;
                        path.MoveTo(pen);
                    }
                    break;
                case 'L':
                    if (Point(ref s, out Vector2 l))
                    {
                        ok = true;
                        pen = origin + l;
                        LineToEnsuringMove(path, pen, start);
                    }
                    break;
                case 'H':
                    if (s.TryNumber(out float hx))
                    {
                        ok = true;
                        s.SkipSpacesAndComma();
                        pen = new Vector2((relative ? pen.X : 0) + hx, pen.Y);
                        LineToEnsuringMove(path, pen, start);
                    }
                    break;
                case 'V':
                    if (s.TryNumber(out float vy))
                    {
                        ok = true;
                        s.SkipSpacesAndComma();
                        pen = new Vector2(pen.X, (relative ? pen.Y : 0) + vy);
                        LineToEnsuringMove(path, pen, start);
                    }
                    break;
                case 'C':
                    if (Point(ref s, out Vector2 c1) && Point(ref s, out Vector2 c2) && Point(ref s, out Vector2 cp))
                    {
                        ok = true;
                        EnsureMove(path, start);
                        path.CubicTo(origin + c1, origin + c2, origin + cp);
                        lastControl = origin + c2;
                        pen = origin + cp;
                    }
                    break;
                case 'S':
                    if (Point(ref s, out Vector2 s2) && Point(ref s, out Vector2 sp))
                    {
                        ok = true;
                        Vector2 s1 = char.ToUpperInvariant(previous) is 'C' or 'S' ? (2 * pen) - lastControl : pen;
                        EnsureMove(path, start);
                        path.CubicTo(s1, origin + s2, origin + sp);
                        lastControl = origin + s2;
                        pen = origin + sp;
                    }
                    break;
                case 'Q':
                    if (Point(ref s, out Vector2 q1) && Point(ref s, out Vector2 qp))
                    {
                        ok = true;
                        EnsureMove(path, start);
                        path.QuadTo(origin + q1, origin + qp);
                        lastControl = origin + q1;
                        pen = origin + qp;
                    }
                    break;
                case 'T':
                    if (Point(ref s, out Vector2 tp))
                    {
                        ok = true;
                        Vector2 t1 = char.ToUpperInvariant(previous) is 'Q' or 'T' ? (2 * pen) - lastControl : pen;
                        EnsureMove(path, start);
                        path.QuadTo(t1, origin + tp);
                        lastControl = t1;
                        pen = origin + tp;
                    }
                    break;
                case 'A':
                    if (s.TryNumber(out float rx) && Sep(ref s) && s.TryNumber(out float ry) && Sep(ref s)
                        && s.TryNumber(out float angle) && Sep(ref s) && s.TryFlag(out bool large) && s.TryFlag(out bool sweep)
                        && Point(ref s, out Vector2 ap))
                    {
                        ok = true;
                        EnsureMove(path, start);
                        ArcTo(path, pen, rx, ry, angle, large, sweep, origin + ap);
                        pen = origin + ap;
                    }
                    break;
                case 'Z':
                    ok = true;
                    if (!path.IsEmpty)
                    {
                        path.Close();
                    }
                    pen = start;
                    s.SkipSpacesAndComma();
                    break;
                default:
                    ok = false;
                    break;
            }
            if (!ok)
            {
                break;
            }
            previous = command;
        }
        return path;
    }

    private static bool Sep(ref Scanner s)
    {
        s.SkipSpacesAndComma();
        return true;
    }

    private static bool Point(ref Scanner s, out Vector2 p)
    {
        p = default;
        if (!s.TryNumber(out float x))
        {
            return false;
        }
        s.SkipSpacesAndComma();
        if (!s.TryNumber(out float y))
        {
            return false;
        }
        s.SkipSpacesAndComma();
        p = new Vector2(x, y);
        return true;
    }

    private static void EnsureMove(SvgPath path, Vector2 start)
    {
        if (path.IsEmpty)
        {
            path.MoveTo(start);
        }
    }

    private static void LineToEnsuringMove(SvgPath path, Vector2 p, Vector2 start)
    {
        EnsureMove(path, start);
        path.LineTo(p);
    }

    /// <summary>Converts an endpoint-parameterized elliptical arc to cubics (SVG 1.1 F.6).</summary>
    public static void ArcTo(SvgPath path, Vector2 from, float rx, float ry, float angleDegrees, bool largeArc, bool sweep, Vector2 to)
    {
        if (from == to)
        {
            return;
        }
        rx = MathF.Abs(rx);
        ry = MathF.Abs(ry);
        if (rx == 0 || ry == 0)
        {
            path.LineTo(to);
            return;
        }
        (float sin, float cos) = MathF.SinCos(angleDegrees * MathF.PI / 180f);
        Vector2 half = (from - to) / 2;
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
        Vector2 mid = (from + to) / 2;
        float cx = (cos * cxp) - (sin * cyp) + mid.X;
        float cy = (sin * cxp) + (cos * cyp) + mid.Y;
        float theta1 = Angle(1, 0, (x1 - cxp) / rx, (y1 - cyp) / ry);
        float delta = Angle((x1 - cxp) / rx, (y1 - cyp) / ry, (-x1 - cxp) / rx, (-y1 - cyp) / ry);
        if (!sweep && delta > 0)
        {
            delta -= 2 * MathF.PI;
        }
        else if (sweep && delta < 0)
        {
            delta += 2 * MathF.PI;
        }
        int segments = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(delta) / (MathF.PI / 2) - 1e-3f));
        float step = delta / segments;
        float t = 4f / 3f * MathF.Tan(step / 4);
        float a = theta1;
        for (int i = 0; i < segments; i++)
        {
            (float s1, float c1) = MathF.SinCos(a);
            (float s2, float c2) = MathF.SinCos(a + step);
            Vector2 p1 = EllipsePoint(c1 - (t * s1), s1 + (t * c1));
            Vector2 p2 = EllipsePoint(c2 + (t * s2), s2 - (t * c2));
            Vector2 p3 = i == segments - 1 ? to : EllipsePoint(c2, s2);
            path.CubicTo(p1, p2, p3);
            a += step;
        }

        Vector2 EllipsePoint(float ux, float uy) =>
            new((cos * rx * ux) - (sin * ry * uy) + cx, (sin * rx * ux) + (cos * ry * uy) + cy);
    }

    private static float Angle(float ux, float uy, float vx, float vy)
    {
        float dot = (ux * vx) + (uy * vy);
        float len = MathF.Sqrt(((ux * ux) + (uy * uy)) * ((vx * vx) + (vy * vy)));
        float angle = MathF.Acos(Math.Clamp(len == 0 ? 1 : dot / len, -1f, 1f));
        return (ux * vy) - (uy * vx) < 0 ? -angle : angle;
    }
}

internal static class TransformParser
{
    public static SvgTransform Parse(ReadOnlySpan<char> text)
    {
        SvgTransform result = SvgTransform.Identity;
        var s = new Scanner(text);
        Span<float> args = stackalloc float[6];
        while (true)
        {
            s.SkipSpacesAndComma();
            if (s.AtEnd)
            {
                break;
            }
            ReadOnlySpan<char> rest = s.Rest;
            int paren = rest.IndexOf('(');
            if (paren < 0)
            {
                break;
            }
            ReadOnlySpan<char> name = rest[..paren].Trim();
            s.Advance(paren + 1);
            int count = 0;
            while (count < 6 && s.TryNumber(out float v))
            {
                args[count++] = v;
                s.SkipSpacesAndComma();
            }
            s.SkipSpaces();
            if (s.Peek != ')')
            {
                return SvgTransform.Identity; // invalid lists are ignored entirely
            }
            s.Advance();
            SvgTransform t;
            switch (name)
            {
                case "matrix" when count == 6:
                    t = new SvgTransform(args[0], args[1], args[2], args[3], args[4], args[5]);
                    break;
                case "translate" when count is 1 or 2:
                    t = SvgTransform.Translate(args[0], count == 2 ? args[1] : 0);
                    break;
                case "scale" when count is 1 or 2:
                    t = SvgTransform.Scale(args[0], count == 2 ? args[1] : args[0]);
                    break;
                case "rotate" when count == 1:
                    t = SvgTransform.Rotate(args[0]);
                    break;
                case "rotate" when count == 3:
                    t = SvgTransform.Translate(args[1], args[2]).Then(SvgTransform.Rotate(args[0])).Then(SvgTransform.Translate(-args[1], -args[2]));
                    break;
                case "skewX" when count == 1:
                    t = SvgTransform.SkewX(args[0]);
                    break;
                case "skewY" when count == 1:
                    t = SvgTransform.SkewY(args[0]);
                    break;
                default:
                    return SvgTransform.Identity;
            }
            result = result.Then(t);
        }
        return result;
    }
}

/// <summary>A straight-alpha RGBA color with components in 0..1.</summary>
public readonly record struct SvgColor(float R, float G, float B, float A)
{
    public static SvgColor Black => new(0, 0, 0, 1);

    public static SvgColor Transparent => new(0, 0, 0, 0);

    public SvgColor WithAlpha(float a) => this with { A = a };

    internal static bool TryParse(ReadOnlySpan<char> text, out SvgColor color)
    {
        text = text.Trim();
        color = Black;
        if (text.Length == 0)
        {
            return false;
        }
        if (text[0] == '#')
        {
            ReadOnlySpan<char> hex = text[1..];
            if (!uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint v))
            {
                return false;
            }
            switch (hex.Length)
            {
                case 3:
                    color = new(((v >> 8) & 15) * 17 / 255f, ((v >> 4) & 15) * 17 / 255f, (v & 15) * 17 / 255f, 1);
                    return true;
                case 4:
                    color = new(((v >> 12) & 15) * 17 / 255f, ((v >> 8) & 15) * 17 / 255f, ((v >> 4) & 15) * 17 / 255f, (v & 15) * 17 / 255f);
                    return true;
                case 6:
                    color = new(((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f, 1);
                    return true;
                case 8:
                    color = new(((v >> 24) & 255) / 255f, ((v >> 16) & 255) / 255f, ((v >> 8) & 255) / 255f, (v & 255) / 255f);
                    return true;
                default:
                    return false;
            }
        }
        int open = text.IndexOf('(');
        if (open > 0 && text[^1] == ')')
        {
            string fn = text[..open].Trim().ToString().ToLowerInvariant();
            var s = new Scanner(text[(open + 1)..^1]);
            Span<float> v = stackalloc float[4];
            Span<bool> percent = stackalloc bool[4];
            int n = 0;
            while (n < 4 && s.TryNumber(out float x))
            {
                v[n] = x;
                s.SkipSpaces();
                if (s.Peek == '%')
                {
                    percent[n] = true;
                    s.Advance();
                }
                else if (fn.StartsWith("hsl", StringComparison.Ordinal) && n == 0 && s.Rest.StartsWith("deg"))
                {
                    s.Advance(3);
                }
                n++;
                s.SkipSpaces();
                if (s.Peek is ',' or '/')
                {
                    s.Advance();
                }
            }
            if (n < 3)
            {
                return false;
            }
            float alpha = n == 4 ? (percent[3] ? v[3] / 100 : v[3]) : 1;
            alpha = Math.Clamp(alpha, 0, 1);
            if (fn is "rgb" or "rgba")
            {
                color = new(Channel(v[0], percent[0]), Channel(v[1], percent[1]), Channel(v[2], percent[2]), alpha);
                return true;
            }
            if (fn is "hsl" or "hsla")
            {
                float h = ((v[0] % 360) + 360) % 360 / 360, sat = Math.Clamp(v[1] / 100, 0, 1), l = Math.Clamp(v[2] / 100, 0, 1);
                float q = l < 0.5f ? l * (1 + sat) : l + sat - (l * sat);
                float p = (2 * l) - q;
                color = new(Hue(p, q, h + (1f / 3)), Hue(p, q, h), Hue(p, q, h - (1f / 3)), alpha);
                return true;
            }
            return false;
        }
        string name = text.ToString().ToLowerInvariant();
        if (name == "transparent")
        {
            color = Transparent;
            return true;
        }
        if (NamedColors.Table.TryGetValue(name, out uint rgb))
        {
            color = new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
            return true;
        }
        return false;
    }

    private static float Channel(float v, bool percent) => Math.Clamp(percent ? v / 100 : v / 255, 0, 1);

    private static float Hue(float p, float q, float t)
    {
        if (t < 0)
        {
            t += 1;
        }
        if (t > 1)
        {
            t -= 1;
        }
        return t < 1f / 6 ? p + ((q - p) * 6 * t) : t < 0.5f ? q : t < 2f / 3 ? p + ((q - p) * ((2f / 3) - t) * 6) : p;
    }
}

internal static class Lengths
{
    public const float DefaultFontSize = 16;

    /// <summary>Parses a length; percentages resolve against <paramref name="reference"/>.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, float reference, out float value)
    {
        var s = new Scanner(text.Trim());
        if (!s.TryNumber(out value))
        {
            return false;
        }
        ReadOnlySpan<char> unit = s.Rest.Trim();
        float scale = unit switch
        {
            "" or "px" => 1,
            "%" => reference / 100,
            "pt" => 4f / 3,
            "pc" => 16,
            "mm" => 96 / 25.4f,
            "cm" => 96 / 2.54f,
            "in" => 96,
            "em" => DefaultFontSize,
            "ex" => DefaultFontSize / 2,
            _ => float.NaN,
        };
        if (float.IsNaN(scale))
        {
            return false;
        }
        value *= scale;
        return float.IsFinite(value);
    }

    public static float Parse(string? text, float reference, float fallback) =>
        text is not null && TryParse(text, reference, out float v) ? v : fallback;

    /// <summary>A number or percentage, as used by opacity and gradient stop offsets.</summary>
    public static float ParseFraction(string? text, float fallback)
    {
        if (text is null)
        {
            return fallback;
        }
        ReadOnlySpan<char> t = text.AsSpan().Trim();
        bool percent = t.EndsWith('%');
        if (percent)
        {
            t = t[..^1];
        }
        if (!float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
        {
            return fallback;
        }
        return percent ? v / 100 : v;
    }

    public static List<float> ParseList(string? text)
    {
        var result = new List<float>();
        if (text is null)
        {
            return result;
        }
        var s = new Scanner(text);
        while (true)
        {
            s.SkipSpacesAndComma();
            if (s.AtEnd || !s.TryNumber(out float v))
            {
                break;
            }
            // Accept (and ignore) px units in lists such as stroke-dasharray.
            if (s.Rest.StartsWith("px"))
            {
                s.Advance(2);
            }
            else if (s.Peek == '%')
            {
                s.Advance();
            }
            result.Add(v);
        }
        return result;
    }
}
