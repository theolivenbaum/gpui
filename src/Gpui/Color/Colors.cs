using System.Globalization;
using System.Runtime.InteropServices;

namespace Gpui;

/// <summary>An sRGB color with straight (non-premultiplied) alpha, channels in [0, 1].</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Rgba(float R, float G, float B, float A)
{
    /// <summary>From <c>0xRRGGBB</c>, fully opaque.</summary>
    public static Rgba FromRgb(uint hex) => FromRgba((hex << 8) | 0xFF);

    /// <summary>From <c>0xRRGGBBAA</c>.</summary>
    public static Rgba FromRgba(uint hex) => new(
        ((hex >> 24) & 0xFF) / 255f,
        ((hex >> 16) & 0xFF) / 255f,
        ((hex >> 8) & 0xFF) / 255f,
        (hex & 0xFF) / 255f);

    /// <summary>To <c>0xRRGGBBAA</c>, each channel rounded to the nearest byte and saturated (Rust's <c>From&lt;Rgba&gt; for u32</c>).</summary>
    public uint ToRgbaHex() => ((uint)Byte(R) << 24) | ((uint)Byte(G) << 16) | ((uint)Byte(B) << 8) | Byte(A);

    // Rust's `(channel * 255.0).round() as u8`: rounds half away from zero, saturates, NaN is 0.
    private static byte Byte(float channel) =>
        float.IsNaN(channel) ? (byte)0 : (byte)Math.Clamp(MathF.Round(channel * 255f, MidpointRounding.AwayFromZero), 0f, 255f);

    /// <summary>Blends <paramref name="other"/> over this color, keeping this color's alpha.</summary>
    public Rgba Blend(Rgba other)
    {
        if (other.A >= 1f)
        {
            return other;
        }
        if (other.A <= 0f)
        {
            return this;
        }
        float inv = 1f - other.A;
        return new((R * inv) + (other.R * other.A), (G * inv) + (other.G * other.A), (B * inv) + (other.B * other.A), A);
    }

    public Rgba WithAlpha(float a) => this with { A = Math.Clamp(a, 0f, 1f) };

    public Rgba Opacity(float factor) => this with { A = A * Math.Clamp(factor, 0f, 1f) };

    public static implicit operator Hsla(Rgba color) => Hsla.FromRgba(color);

    /// <summary>Parses <c>#rgb</c>, <c>#rgba</c>, <c>#rrggbb</c> or <c>#rrggbbaa</c>.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out Rgba color)
    {
        color = default;
        if (text.Length == 0 || text[0] != '#')
        {
            return false;
        }
        ReadOnlySpan<char> hex = text[1..];
        if (!uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
        {
            return false;
        }
        switch (hex.Length)
        {
            case 3:
                value = Expand((value << 4) | 0xF);
                break;
            case 4:
                value = Expand(value);
                break;
            case 6:
                value = (value << 8) | 0xFF;
                break;
            case 8:
                break;
            default:
                return false;
        }
        color = FromRgba(value);
        return true;

        static uint Expand(uint v)
        {
            uint r = (v >> 12) & 0xF, g = (v >> 8) & 0xF, b = (v >> 4) & 0xF, a = v & 0xF;
            return (r * 0x11 << 24) | (g * 0x11 << 16) | (b * 0x11 << 8) | (a * 0x11);
        }
    }

    public override string ToString() => $"rgba(0x{ToRgbaHex():x8})";
}

/// <summary>A color in hue/saturation/lightness space with alpha; all channels in [0, 1].</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Hsla(float H, float S, float L, float A) : IComparable<Hsla>
{
    public static Hsla Black => new(0, 0, 0, 1);
    public static Hsla White => new(0, 0, 1, 1);
    public static Hsla TransparentBlack => new(0, 0, 0, 0);
    public static Hsla TransparentWhite => new(0, 0, 1, 0);
    public static Hsla Red => new(0, 1, 0.5f, 1);
    public static Hsla Green => new(1f / 3f, 1, 0.25f, 1);
    public static Hsla Blue => new(2f / 3f, 1, 0.5f, 1);
    public static Hsla Yellow => new(1f / 6f, 1, 0.5f, 1);

    public static Hsla Create(float h, float s, float l, float a) =>
        new(Math.Clamp(h, 0f, 1f), Math.Clamp(s, 0f, 1f), Math.Clamp(l, 0f, 1f), Math.Clamp(a, 0f, 1f));

    public static Hsla OpaqueGrey(float lightness, float opacity) => new(0, 0, Math.Clamp(lightness, 0f, 1f), Math.Clamp(opacity, 0f, 1f));

    public bool IsTransparent => A == 0f;

    public bool IsOpaque => A == 1f;

    public Rgba ToRgba()
    {
        float c = (1f - MathF.Abs((2f * L) - 1f)) * S;
        float x = c * (1f - MathF.Abs(((H * 6f) % 2f) - 1f));
        float m = L - (c / 2f);
        float cm = c + m;
        float xm = x + m;
        (float r, float g, float b) = (int)MathF.Floor(H * 6f) switch
        {
            0 or 6 => (cm, xm, m),
            1 => (xm, cm, m),
            2 => (m, cm, xm),
            3 => (m, xm, cm),
            4 => (xm, m, cm),
            _ => (cm, m, xm),
        };
        return new(Math.Clamp(r, 0f, 1f), Math.Clamp(g, 0f, 1f), Math.Clamp(b, 0f, 1f), A);
    }

    public static Hsla FromRgba(Rgba color)
    {
        float r = color.R, g = color.G, b = color.B;
        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float delta = max - min;
        float l = (max + min) / 2f;
        float s = l == 0f || l == 1f ? 0f : l < 0.5f ? delta / (2f * l) : delta / (2f - (2f * l));
        float h;
        if (delta == 0f)
        {
            h = 0f;
        }
        else if (max == r)
        {
            float v = (g - b) / delta;
            h = (((v % 6f) + 6f) % 6f) / 6f;
        }
        else if (max == g)
        {
            h = (((b - r) / delta) + 2f) / 6f;
        }
        else
        {
            h = (((r - g) / delta) + 4f) / 6f;
        }
        return new(h, s, l, color.A);
    }

    /// <summary>Blends <paramref name="other"/> over this color.</summary>
    public Hsla Blend(Hsla other)
    {
        if (other.A >= 1f)
        {
            return other;
        }
        if (other.A <= 0f)
        {
            return this;
        }
        return FromRgba(ToRgba().Blend(other.ToRgba()));
    }

    public Hsla Grayscale() => this with { S = 0 };

    public Hsla FadeOut(float factor) => this with { A = A * (1f - Math.Clamp(factor, 0f, 1f)) };

    public Hsla Opacity(float factor) => this with { A = A * Math.Clamp(factor, 0f, 1f) };

    public Hsla WithAlpha(float a) => this with { A = Math.Clamp(a, 0f, 1f) };

    public int CompareTo(Hsla other)
    {
        int c = H.CompareTo(other.H);
        if (c != 0)
        {
            return c;
        }
        c = S.CompareTo(other.S);
        if (c != 0)
        {
            return c;
        }
        c = L.CompareTo(other.L);
        return c != 0 ? c : A.CompareTo(other.A);
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"hsla({H * 360:0.00}, {S * 100:0.00}%, {L * 100:0.00}%, {A:0.00})");
}

/// <summary>Free color constructors, mirroring GPUI's <c>rgb()</c>, <c>hsla()</c>, <c>red()</c>, etc.</summary>
public static class ColorFunctions
{
    public static Gpui.Rgba Rgb(uint hex) => Gpui.Rgba.FromRgb(hex);

    public static Gpui.Rgba Rgba(uint hex) => Gpui.Rgba.FromRgba(hex);

    public static Gpui.Hsla Hsla(float h, float s, float l, float a) => Gpui.Hsla.Create(h, s, l, a);

    public static Gpui.Hsla Black() => Gpui.Hsla.Black;
    public static Gpui.Hsla White() => Gpui.Hsla.White;
    public static Gpui.Hsla Red() => Gpui.Hsla.Red;
    public static Gpui.Hsla Green() => Gpui.Hsla.Green;
    public static Gpui.Hsla Blue() => Gpui.Hsla.Blue;
    public static Gpui.Hsla Yellow() => Gpui.Hsla.Yellow;
    public static Gpui.Hsla TransparentBlack() => Gpui.Hsla.TransparentBlack;
    public static Gpui.Hsla TransparentWhite() => Gpui.Hsla.TransparentWhite;
    public static Gpui.Hsla OpaqueGrey(float lightness, float opacity) => Gpui.Hsla.OpaqueGrey(lightness, opacity);

    public static Background SolidBackground(Gpui.Hsla color) => Background.Solid(color);

    public static Background LinearGradient(float angle, Gpui.LinearColorStop from, Gpui.LinearColorStop to) =>
        Background.LinearGradient(angle, from, to);

    public static Gpui.LinearColorStop LinearColorStop(Gpui.Hsla color, float percentage) => new(color, percentage);

    /// <summary>Port-only: a CSS linear gradient with any number of stops (<see cref="Background.LinearGradient(float, ReadOnlySpan{Gpui.LinearColorStop})"/>).</summary>
    public static Background LinearGradient(float angle, params ReadOnlySpan<Gpui.LinearColorStop> stops) => Background.LinearGradient(angle, stops);

    /// <summary>Port-only: a CSS radial gradient (<see cref="Background.RadialGradient"/>).</summary>
    public static Background RadialGradient(RadialGradientShape shape, RadialGradientExtent extent, params ReadOnlySpan<Gpui.LinearColorStop> stops) =>
        Background.RadialGradient(shape, extent, stops);

    public static Background PatternSlash(Gpui.Hsla color, float width, float interval) => Background.PatternSlash(color, width, interval);

    public static Background Checkerboard(Gpui.Hsla color, float size) => Background.Checkerboard(color, size);
}

public enum ColorSpace : uint
{
    Srgb = 0,
    Oklab = 1,
}

public enum BackgroundTag : uint
{
    Solid = 0,
    LinearGradient = 1,
    PatternSlash = 2,
    Checkerboard = 3,
    /// <summary>Port-only: a CSS radial gradient (<see cref="Background.RadialGradient"/>).</summary>
    RadialGradient = 4,
    /// <summary>Port-only: a CSS conic gradient (<see cref="Background.ConicGradient"/>).</summary>
    ConicGradient = 5,
}

/// <summary>Port-only: the ending shape of a radial gradient (CSS <c>circle</c> / <c>ellipse</c>).</summary>
public enum RadialGradientShape : uint
{
    Ellipse = 0,
    Circle = 1,
}

/// <summary>Port-only: how big a radial gradient's ending shape is (CSS size keywords).</summary>
public enum RadialGradientExtent : uint
{
    FarthestCorner = 0,
    ClosestSide = 1,
    ClosestCorner = 2,
    FarthestSide = 3,
}

/// <summary>Port-only: what a stop table's positions measure.</summary>
public enum GradientStopUnits : byte
{
    /// <summary>Fractions of the gradient line (linear) or of the ending shape's radius (radial): CSS percentages.</summary>
    Fraction,
    /// <summary>Logical pixels along the gradient line (linear) or the ending shape's horizontal radius (radial): CSS lengths.</summary>
    Pixels,
}

/// <summary>Port-only: how a tiled gradient repeats (CSS <c>background-repeat</c>).</summary>
public enum BackgroundRepeat : byte
{
    /// <summary>Tiles in both directions.</summary>
    Repeat,
    /// <summary>Tiles horizontally only (one row of tiles).</summary>
    RepeatX,
    /// <summary>Tiles vertically only (one column of tiles).</summary>
    RepeatY,
    /// <summary>One tile; the rest of the box is transparent.</summary>
    NoRepeat,
}

/// <summary>
/// Port-only: CSS <c>background-size</c>/<c>background-position</c>/<c>background-repeat</c> for a gradient. The
/// gradient is painted into a tile of <paramref name="Width"/> × <paramref name="Height"/> (pixels, or fractions of the
/// painted box), whose first copy sits at (<paramref name="X"/>, <paramref name="Y"/>) from the box's origin: pixels, or
/// fractions as CSS percentages (<c>(box - tile) × fraction</c>). Rems are not supported (convert to pixels).
/// </summary>
public readonly record struct GradientTile(DefiniteLength Width, DefiniteLength Height, DefiniteLength X = default, DefiniteLength Y = default,
    BackgroundRepeat Repeat = BackgroundRepeat.Repeat)
{
    /// <summary>The tile's bounds for a box at device scale <paramref name="scale"/> (box and result in device pixels).</summary>
    public Bounds<ScaledPixels> Resolve(in Bounds<ScaledPixels> box, float scale)
    {
        float bw = box.Size.Width.Value, bh = box.Size.Height.Value;
        float w = MathF.Max(Size(Width, bw, scale), 1e-3f), h = MathF.Max(Size(Height, bh, scale), 1e-3f);
        float x = Position(X, bw - w, scale), y = Position(Y, bh - h, scale);
        return new Bounds<ScaledPixels>(new Point<ScaledPixels>(new ScaledPixels(box.Origin.X.Value + x), new ScaledPixels(box.Origin.Y.Value + y)),
            new Size<ScaledPixels>(new ScaledPixels(w), new ScaledPixels(h)));
    }

    private static float Size(DefiniteLength length, float box, float scale) => length.Kind switch
    {
        DefiniteLengthKind.Absolute => Pixels(length.Absolute) * scale,
        DefiniteLengthKind.Fraction => length.FractionValue * box,
        DefiniteLengthKind.Calc => (length.FractionValue * box) + (Pixels(length.Absolute) * scale),
    };

    private static float Position(DefiniteLength length, float free, float scale) => length.Kind switch
    {
        DefiniteLengthKind.Absolute => Pixels(length.Absolute) * scale,
        DefiniteLengthKind.Fraction => length.FractionValue * free,
        DefiniteLengthKind.Calc => (length.FractionValue * free) + (Pixels(length.Absolute) * scale),
    };

    private static float Pixels(AbsoluteLength length) => length.Kind switch
    {
        AbsoluteLengthKind.Pixels => length.Value,
        AbsoluteLengthKind.Rems => throw new InvalidOperationException("Gradient tiles take pixels or fractions, not rems."),
    };

    internal void Validate()
    {
        _ = Size(Width, 0, 1) + Size(Height, 0, 1) + Position(X, 0, 1) + Position(Y, 0, 1);
    }
}

/// <summary>
/// Port-only: the stop table of a CSS-style gradient (any number of stops, interpolated premultiplied, as CSS does),
/// and a radial gradient's geometry. Immutable; shared by every copy of its <see cref="Background"/>.
/// </summary>
public sealed class GradientStops : IEquatable<GradientStops>
{
    /// <summary>The most stops a gradient keeps; later ones are dropped.</summary>
    public const int MaxStops = 64;

    private readonly LinearColorStop[] _stops;

    internal GradientStops(LinearColorStop[] stops, RadialGradientShape shape, RadialGradientExtent extent, float centerX, float centerY,
        bool repeating = false, GradientStopUnits units = GradientStopUnits.Fraction, GradientTile? tile = null)
    {
        _stops = stops;
        Shape = shape;
        Extent = extent;
        CenterX = centerX;
        CenterY = centerY;
        Repeating = repeating;
        Units = units;
        Tile = tile;
    }

    /// <summary>Port-only: a <c>repeating-*-gradient</c>: the stops repeat with the period of the last minus the first position.</summary>
    public bool Repeating { get; }

    /// <summary>Port-only: what the stop positions measure.</summary>
    public GradientStopUnits Units { get; }

    /// <summary>Port-only: the tile the gradient is painted into (null: the whole painted bounds, as before).</summary>
    public GradientTile? Tile { get; }

    /// <summary>Whether painting needs the device scale (pixel stops or a tile).</summary>
    internal bool UsesDeviceLengths => Units == GradientStopUnits.Pixels || Tile is not null;

    internal GradientStops WithTile(GradientTile? tile) => new(_stops, Shape, Extent, CenterX, CenterY, Repeating, Units, tile);

    /// <summary>
    /// Port-only: the shader-side encoding of <see cref="Repeating"/>, <see cref="Units"/> and the tile's repeat mode
    /// (bit 0 repeating, bit 1 pixel units, bits 2-4 repeat mode + 1, 0 = no tile), as an exact float.
    /// </summary>
    public float ShaderFlags => (Repeating ? 1 : 0) | (Units == GradientStopUnits.Pixels ? 2 : 0) | (Tile is { } t ? ((int)t.Repeat + 1) << 2 : 0);

    /// <summary>
    /// Port-only: applies the tile and the repetition to a point, as the shaders do: returns the bounds the gradient
    /// is evaluated in and the point within them, or false when the point is outside a non-repeating tile.
    /// </summary>
    public bool MapToTile(in Bounds<ScaledPixels> bounds, float scale, ref float x, ref float y, out Bounds<ScaledPixels> gradientBounds)
    {
        gradientBounds = bounds;
        if (Tile is not { } tile)
        {
            return true;
        }
        gradientBounds = tile.Resolve(bounds, scale);
        return WrapToTile(gradientBounds, tile.Repeat, ref x, ref y);
    }

    internal static bool WrapToTile(in Bounds<ScaledPixels> tile, BackgroundRepeat repeat, ref float x, ref float y)
    {
        float ox = tile.Origin.X.Value, oy = tile.Origin.Y.Value, w = tile.Size.Width.Value, h = tile.Size.Height.Value;
        float cx = MathF.Floor((x - ox) / w), cy = MathF.Floor((y - oy) / h);
        bool repeatX = repeat is BackgroundRepeat.Repeat or BackgroundRepeat.RepeatX;
        bool repeatY = repeat is BackgroundRepeat.Repeat or BackgroundRepeat.RepeatY;
        if ((!repeatX && cx != 0) || (!repeatY && cy != 0))
        {
            return false;
        }
        x -= cx * w;
        y -= cy * h;
        return true;
    }

    /// <summary>
    /// Port-only: turns a progress along the gradient (fraction of its line or radius) into stop units and wraps it for
    /// a repeating gradient. <paramref name="lineLength"/> is the line's (or radius's) length in device pixels.
    /// </summary>
    public float StopProgress(float progress, float lineLength, float scale)
    {
        if (Units == GradientStopUnits.Pixels)
        {
            progress *= lineLength / scale;
        }
        if (Repeating)
        {
            float first = _stops[0].Percentage, period = _stops[^1].Percentage - first;
            if (period > 0)
            {
                float r = (progress - first) / period;
                progress = first + ((r - MathF.Floor(r)) * period);
            }
        }
        return progress;
    }

    /// <summary>The stops, with CSS's fix-ups applied: positions (fractions of the gradient line) never decrease.</summary>
    public ReadOnlySpan<LinearColorStop> Stops => _stops;

    public RadialGradientShape Shape { get; }

    public RadialGradientExtent Extent { get; }

    /// <summary>The radial gradient's center, as fractions of the painted bounds.</summary>
    public float CenterX { get; }

    public float CenterY { get; }

    /// <summary>
    /// Applies CSS's stop fix-ups (css-images-4 §3.5.3): a NaN position is "auto"; an auto first/last stop goes to
    /// 0/1, each position is at least the largest one before it, and runs of auto stops are spread evenly between
    /// their neighbors.
    /// </summary>
    internal static LinearColorStop[] Normalize(ReadOnlySpan<LinearColorStop> stops)
    {
        if (stops.IsEmpty)
        {
            throw new ArgumentException("A gradient needs at least one stop.", nameof(stops));
        }
        int count = Math.Min(stops.Length, MaxStops);
        var result = new LinearColorStop[Math.Max(count, 2)];
        stops[..count].CopyTo(result);
        if (count == 1)
        {
            result[1] = result[0];
            result[0] = result[0] with { Percentage = float.IsNaN(result[0].Percentage) ? 0 : result[0].Percentage };
            result[1] = result[1] with { Percentage = float.IsNaN(result[1].Percentage) ? 1 : result[1].Percentage };
            count = 2;
        }
        if (float.IsNaN(result[0].Percentage))
        {
            result[0] = result[0] with { Percentage = 0 };
        }
        if (float.IsNaN(result[count - 1].Percentage))
        {
            result[count - 1] = result[count - 1] with { Percentage = 1 };
        }
        float max = result[0].Percentage;
        for (int i = 1; i < count; i++)
        {
            if (!float.IsNaN(result[i].Percentage))
            {
                max = MathF.Max(max, result[i].Percentage);
                result[i] = result[i] with { Percentage = max };
            }
        }
        for (int i = 1; i < count - 1; i++)
        {
            if (!float.IsNaN(result[i].Percentage))
            {
                continue;
            }
            int end = i;
            while (float.IsNaN(result[end].Percentage))
            {
                end++;
            }
            float from = result[i - 1].Percentage, to = result[end].Percentage;
            int gaps = end - i + 1;
            for (int j = i; j < end; j++)
            {
                result[j] = result[j] with { Percentage = from + ((to - from) * (j - i + 1) / gaps) };
            }
            i = end;
        }
        return result;
    }

    /// <summary>
    /// The radii (in the units of <paramref name="width"/>) of the ending shape for bounds of the given size, with
    /// the center at (<paramref name="cx"/>, <paramref name="cy"/>) from the top-left corner (CSS's size keywords).
    /// </summary>
    public (float Rx, float Ry) Radii(float width, float height, float cx, float cy)
    {
        float left = MathF.Abs(cx), right = MathF.Abs(width - cx), top = MathF.Abs(cy), bottom = MathF.Abs(height - cy);
        float rx, ry;
        switch (Extent)
        {
            case RadialGradientExtent.ClosestSide:
                rx = MathF.Min(left, right);
                ry = MathF.Min(top, bottom);
                if (Shape == RadialGradientShape.Circle)
                {
                    rx = ry = MathF.Min(rx, ry);
                }
                break;
            case RadialGradientExtent.FarthestSide:
                rx = MathF.Max(left, right);
                ry = MathF.Max(top, bottom);
                if (Shape == RadialGradientShape.Circle)
                {
                    rx = ry = MathF.Max(rx, ry);
                }
                break;
            case RadialGradientExtent.ClosestCorner:
            case RadialGradientExtent.FarthestCorner:
            {
                bool closest = Extent == RadialGradientExtent.ClosestCorner;
                float dx = closest ? MathF.Min(left, right) : MathF.Max(left, right);
                float dy = closest ? MathF.Min(top, bottom) : MathF.Max(top, bottom);
                if (Shape == RadialGradientShape.Circle)
                {
                    rx = ry = MathF.Sqrt((dx * dx) + (dy * dy));
                }
                else
                {
                    // The side ellipse's aspect ratio, scaled to pass through the corner.
                    rx = dx * MathF.Sqrt(2f);
                    ry = dy * MathF.Sqrt(2f);
                }
                break;
            }
            default:
                rx = ry = 0;
                break;
        }
        return (MathF.Max(rx, 1e-3f), MathF.Max(ry, 1e-3f));
    }

    public bool Equals(GradientStops? other) =>
        other is not null && (ReferenceEquals(this, other)
            || (Shape == other.Shape && Extent == other.Extent && CenterX.Equals(other.CenterX) && CenterY.Equals(other.CenterY)
                && Repeating == other.Repeating && Units == other.Units && Tile == other.Tile
                && _stops.AsSpan().SequenceEqual(other._stops)));

    public override bool Equals(object? obj) => Equals(obj as GradientStops);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Shape);
        hash.Add(Extent);
        hash.Add(CenterX);
        hash.Add(CenterY);
        hash.Add(Repeating);
        hash.Add(Units);
        hash.Add(Tile);
        foreach (LinearColorStop stop in _stops)
        {
            hash.Add(stop);
        }
        return hash.ToHashCode();
    }
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct LinearColorStop(Hsla Color, float Percentage)
{
    public LinearColorStop Opacity(float factor) => this with { Color = Color.Opacity(factor) };
}

[System.Runtime.CompilerServices.InlineArray(2)]
public struct ColorStops2
{
    private LinearColorStop _element0;
}

/// <summary>
/// A fill for quads and paths. Renderers convert it for their shaders (GPUI's 72-byte layout plus the port-only
/// <see cref="Gradient"/> reference).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct Background : IEquatable<Background>
{
    public BackgroundTag Tag;
    public ColorSpace ColorSpace;
    public Hsla SolidColor;
    public float GradientAngleOrPatternHeight;
    public ColorStops2 Colors;
    /// <summary>Port-only: how much <see cref="Opacity"/> faded the <see cref="Gradient"/>'s stops (0: not at all).</summary>
    private float _gradientFade;
    /// <summary>Port-only: device pixels per logical pixel for pixel stops and tiles (0 until painted: 1).</summary>
    private float _deviceScale;
    private GradientStops? _gradient;

    /// <summary>Port-only: the device scale the window painted this background at (1 before painting).</summary>
    public readonly float DeviceScale => _deviceScale == 0 ? 1 : _deviceScale;

    /// <summary>
    /// Port-only: records the device scale for gradients with pixel stops or a tile (the window does this when it paints);
    /// other backgrounds are returned unchanged.
    /// </summary>
    public readonly Background AtDeviceScale(float scale)
    {
        if (_gradient is not { UsesDeviceLengths: true })
        {
            return this;
        }
        Background copy = this;
        copy._deviceScale = scale;
        return copy;
    }

    /// <summary>
    /// Port-only: paints this stop-table gradient into tiles (CSS <c>background-size</c>/<c>-position</c>/<c>-repeat</c>).
    /// Allocates a new stop table: build tiled backgrounds once, not per frame.
    /// </summary>
    public readonly Background WithTile(GradientTile tile)
    {
        if (_gradient is null)
        {
            throw new InvalidOperationException("Only stop-table gradients (Background.LinearGradient with a span of stops, RadialGradient) can be tiled.");
        }
        tile.Validate();
        Background copy = this;
        copy._gradient = _gradient.WithTile(tile);
        return copy;
    }

    /// <summary>
    /// Port-only: a CSS linear gradient whose stop positions are <paramref name="units"/> (see
    /// <see cref="LinearGradient(float, ReadOnlySpan{LinearColorStop})"/>). With pixels, give every position.
    /// </summary>
    public static Background LinearGradient(float angle, ReadOnlySpan<LinearColorStop> stops, GradientStopUnits units) =>
        StopTableLinear(angle, stops, repeating: false, units);

    /// <summary>
    /// Port-only: CSS <c>repeating-linear-gradient()</c>: the stops repeat every (last - first) position, e.g. stripes
    /// <c>RepeatingLinearGradient(45, [new(black, 0), new(black, 2), new(clear, 2), new(clear, 6)], GradientStopUnits.Pixels)</c>.
    /// </summary>
    public static Background RepeatingLinearGradient(float angle, ReadOnlySpan<LinearColorStop> stops, GradientStopUnits units = GradientStopUnits.Fraction) =>
        StopTableLinear(angle, stops, repeating: true, units);

    /// <summary>
    /// Port-only: a CSS conic gradient: colors swept clockwise around (<paramref name="centerX"/>, <paramref name="centerY"/>)
    /// (fractions of the painted bounds, CSS <c>at</c>), starting at <paramref name="fromDegrees"/> (0 = up, CSS <c>from</c>);
    /// stop positions are fractions of a full turn (an angle stop is degrees / 360; NaN: auto), hard stops at equal positions.
    /// </summary>
    public static Background ConicGradient(float fromDegrees, ReadOnlySpan<LinearColorStop> stops, float centerX = 0.5f, float centerY = 0.5f) =>
        Conic(fromDegrees, stops, centerX, centerY, repeating: false);

    /// <summary>Port-only: CSS <c>repeating-conic-gradient()</c>: the stops repeat every (last - first) turn fraction.</summary>
    public static Background RepeatingConicGradient(float fromDegrees, ReadOnlySpan<LinearColorStop> stops, float centerX = 0.5f, float centerY = 0.5f) =>
        Conic(fromDegrees, stops, centerX, centerY, repeating: true);

    private static Background Conic(float fromDegrees, ReadOnlySpan<LinearColorStop> stops, float centerX, float centerY, bool repeating)
    {
        LinearColorStop[] normalized = GradientStops.Normalize(stops);
        var background = new Background
        {
            Tag = BackgroundTag.ConicGradient,
            GradientAngleOrPatternHeight = fromDegrees,
            _gradient = new GradientStops(normalized, RadialGradientShape.Ellipse, RadialGradientExtent.FarthestCorner, centerX, centerY, repeating),
        };
        background.Colors[0] = normalized[0];
        background.Colors[1] = normalized[^1];
        return background;
    }

    /// <summary>
    /// Port-only: a point's progress (0-1) around a conic gradient centered at (<paramref name="cx"/>, <paramref name="cy"/>),
    /// clockwise from <paramref name="fromDegrees"/> with 0 up. The shaders compute the same.
    /// </summary>
    public static float ConicProgress(float x, float y, float cx, float cy, float fromDegrees)
    {
        // atan2 in double, rounded once: the last bit of the C library's atan2f differs between glibc and Apple's libm,
        // which moved the pixels on a hard stop at the center's axes from one side to the other (seen under Darling).
        float t = (float)(((Math.Atan2(x - cx, cy - y) * (180.0 / Math.PI)) - fromDegrees) / 360.0);
        return t - MathF.Floor(t);
    }

    /// <summary>Port-only: CSS <c>repeating-radial-gradient()</c> (see <see cref="RadialGradient"/>).</summary>
    public static Background RepeatingRadialGradient(RadialGradientShape shape, RadialGradientExtent extent, ReadOnlySpan<LinearColorStop> stops,
        float centerX = 0.5f, float centerY = 0.5f, GradientStopUnits units = GradientStopUnits.Fraction)
    {
        Background background = RadialGradient(shape, extent, stops, centerX, centerY);
        background._gradient = new GradientStops(background._gradient!.Stops.ToArray(), shape, extent, centerX, centerY, repeating: true, units);
        return background;
    }

    private static Background StopTableLinear(float angle, ReadOnlySpan<LinearColorStop> stops, bool repeating, GradientStopUnits units)
    {
        LinearColorStop[] normalized = GradientStops.Normalize(stops);
        var background = new Background
        {
            Tag = BackgroundTag.LinearGradient,
            GradientAngleOrPatternHeight = angle,
            _gradient = new GradientStops(normalized, RadialGradientShape.Ellipse, RadialGradientExtent.FarthestCorner, 0.5f, 0.5f, repeating, units),
        };
        background.Colors[0] = normalized[0];
        background.Colors[1] = normalized[^1];
        return background;
    }

    /// <summary>
    /// Port-only: the stop table of a CSS-style gradient (<see cref="LinearGradient(float, ReadOnlySpan{LinearColorStop})"/>
    /// or <see cref="RadialGradient"/>), or null for GPUI's own backgrounds. <see cref="Colors"/> then hold its first
    /// and last stops.
    /// </summary>
    public readonly GradientStops? Gradient => _gradient;

    /// <summary>Port-only: the alpha factor <see cref="Opacity"/> applied to the <see cref="Gradient"/>'s stop colors.</summary>
    public readonly float GradientOpacity => 1f - _gradientFade;

    /// <summary>
    /// Port-only: a CSS linear gradient with any number of stops (positions are fractions of the gradient line; NaN
    /// means CSS "auto"), interpolated with premultiplied alpha as CSS does. The angle follows CSS and GPUI (0 is
    /// "to top", 90 "to right"). GPUI's two-stop <see cref="LinearGradient(float, LinearColorStop, LinearColorStop)"/>
    /// interpolates straight alpha and is unchanged.
    /// </summary>
    public static Background LinearGradient(float angle, ReadOnlySpan<LinearColorStop> stops)
    {
        LinearColorStop[] normalized = GradientStops.Normalize(stops);
        var background = new Background
        {
            Tag = BackgroundTag.LinearGradient,
            GradientAngleOrPatternHeight = angle,
            _gradient = new GradientStops(normalized, RadialGradientShape.Ellipse, RadialGradientExtent.FarthestCorner, 0.5f, 0.5f),
        };
        background.Colors[0] = normalized[0];
        background.Colors[1] = normalized[^1];
        return background;
    }

    /// <summary>
    /// Port-only: a CSS radial gradient centered at (<paramref name="centerX"/>, <paramref name="centerY"/>), fractions
    /// of the painted bounds; stop positions are fractions of the ending shape's radius (NaN: "auto").
    /// </summary>
    public static Background RadialGradient(RadialGradientShape shape, RadialGradientExtent extent, ReadOnlySpan<LinearColorStop> stops, float centerX = 0.5f, float centerY = 0.5f)
    {
        LinearColorStop[] normalized = GradientStops.Normalize(stops);
        var background = new Background
        {
            Tag = BackgroundTag.RadialGradient,
            _gradient = new GradientStops(normalized, shape, extent, centerX, centerY),
        };
        background.Colors[0] = normalized[0];
        background.Colors[1] = normalized[^1];
        return background;
    }

    public static Background Solid(Hsla color) => new() { Tag = BackgroundTag.Solid, SolidColor = color };

    public static Background LinearGradient(float angle, LinearColorStop from, LinearColorStop to)
    {
        var background = new Background { Tag = BackgroundTag.LinearGradient, GradientAngleOrPatternHeight = angle };
        background.Colors[0] = from;
        background.Colors[1] = to;
        return background;
    }

    public static Background PatternSlash(Hsla color, float width, float interval)
    {
        uint widthScaled = (uint)(width * 255f);
        uint intervalScaled = (uint)(interval * 255f);
        return new()
        {
            Tag = BackgroundTag.PatternSlash,
            SolidColor = color,
            GradientAngleOrPatternHeight = (widthScaled * 0xFFFF) + intervalScaled,
        };
    }

    public static Background Checkerboard(Hsla color, float size) =>
        new() { Tag = BackgroundTag.Checkerboard, SolidColor = color, GradientAngleOrPatternHeight = size };

    public static implicit operator Background(Hsla color) => Solid(color);

    public static implicit operator Background(Rgba color) => Solid(color);

    public readonly Hsla? AsSolid => Tag == BackgroundTag.Solid ? SolidColor : null;

    public readonly Background WithColorSpace(ColorSpace space)
    {
        Background copy = this;
        copy.ColorSpace = space;
        return copy;
    }

    public readonly Background Opacity(float factor)
    {
        Background copy = this;
        copy.SolidColor = SolidColor.Opacity(factor);
        copy.Colors[0] = Colors[0].Opacity(factor);
        copy.Colors[1] = Colors[1].Opacity(factor);
        if (_gradient is not null)
        {
            copy._gradientFade = 1f - ((1f - _gradientFade) * factor);
        }
        return copy;
    }

    private readonly bool GradientIsTransparent()
    {
        if (_gradient is null)
        {
            return Colors[0].Color.IsTransparent && Colors[1].Color.IsTransparent;
        }
        if (GradientOpacity <= 0f)
        {
            return true;
        }
        foreach (LinearColorStop stop in _gradient.Stops)
        {
            if (!stop.Color.IsTransparent)
            {
                return false;
            }
        }
        return true;
    }

    public readonly bool IsTransparent => Tag switch
    {
        BackgroundTag.Solid => SolidColor.IsTransparent,
        BackgroundTag.LinearGradient => GradientIsTransparent(),
        BackgroundTag.PatternSlash => SolidColor.IsTransparent,
        BackgroundTag.Checkerboard => SolidColor.IsTransparent,
        BackgroundTag.RadialGradient or BackgroundTag.ConicGradient => GradientIsTransparent(),
    };

    public readonly bool Equals(Background other) =>
        Tag == other.Tag
        && ColorSpace == other.ColorSpace
        && SolidColor == other.SolidColor
        && GradientAngleOrPatternHeight.Equals(other.GradientAngleOrPatternHeight)
        && Colors[0] == other.Colors[0]
        && Colors[1] == other.Colors[1]
        && _gradientFade.Equals(other._gradientFade)
        && _deviceScale.Equals(other._deviceScale)
        && Equals(_gradient, other._gradient);

    public override readonly bool Equals(object? obj) => obj is Background other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(HashCode.Combine(Tag, ColorSpace, SolidColor, GradientAngleOrPatternHeight, Colors[0], Colors[1], _gradientFade, _gradient), _deviceScale);

    public static bool operator ==(Background left, Background right) => left.Equals(right);

    public static bool operator !=(Background left, Background right) => !left.Equals(right);

    public override readonly string ToString() => Tag switch
    {
        BackgroundTag.Solid => $"Solid({SolidColor})",
        BackgroundTag.LinearGradient => $"LinearGradient({GradientAngleOrPatternHeight}, {Colors[0]}, {Colors[1]})",
        BackgroundTag.PatternSlash => $"PatternSlash({SolidColor}, {GradientAngleOrPatternHeight})",
        BackgroundTag.Checkerboard => $"Checkerboard({SolidColor}, {GradientAngleOrPatternHeight})",
        BackgroundTag.RadialGradient => $"RadialGradient({_gradient?.Shape}, {_gradient?.Extent}, {_gradient?.Stops.Length} stops)",
        BackgroundTag.ConicGradient => $"ConicGradient(from {GradientAngleOrPatternHeight}, {_gradient?.Stops.Length} stops)",
    };
}
