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

    public uint ToRgbaHex() =>
        ((uint)MathF.Round(R * 255f) << 24) | ((uint)MathF.Round(G * 255f) << 16) | ((uint)MathF.Round(B * 255f) << 8) | (uint)MathF.Round(A * 255f);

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
/// A fill for quads and paths. Layout is shared with the shaders (72 bytes, no implicit padding).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct Background : IEquatable<Background>
{
    public BackgroundTag Tag;
    public ColorSpace ColorSpace;
    public Hsla SolidColor;
    public float GradientAngleOrPatternHeight;
    public ColorStops2 Colors;
    private readonly uint _pad;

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
        return copy;
    }

    public readonly bool IsTransparent => Tag switch
    {
        BackgroundTag.Solid => SolidColor.IsTransparent,
        BackgroundTag.LinearGradient => Colors[0].Color.IsTransparent && Colors[1].Color.IsTransparent,
        BackgroundTag.PatternSlash => SolidColor.IsTransparent,
        BackgroundTag.Checkerboard => SolidColor.IsTransparent,
    };

    public readonly bool Equals(Background other) =>
        Tag == other.Tag
        && ColorSpace == other.ColorSpace
        && SolidColor == other.SolidColor
        && GradientAngleOrPatternHeight.Equals(other.GradientAngleOrPatternHeight)
        && Colors[0] == other.Colors[0]
        && Colors[1] == other.Colors[1];

    public override readonly bool Equals(object? obj) => obj is Background other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(Tag, ColorSpace, SolidColor, GradientAngleOrPatternHeight, Colors[0], Colors[1]);

    public static bool operator ==(Background left, Background right) => left.Equals(right);

    public static bool operator !=(Background left, Background right) => !left.Equals(right);

    public override readonly string ToString() => Tag switch
    {
        BackgroundTag.Solid => $"Solid({SolidColor})",
        BackgroundTag.LinearGradient => $"LinearGradient({GradientAngleOrPatternHeight}, {Colors[0]}, {Colors[1]})",
        BackgroundTag.PatternSlash => $"PatternSlash({SolidColor}, {GradientAngleOrPatternHeight})",
        BackgroundTag.Checkerboard => $"Checkerboard({SolidColor}, {GradientAngleOrPatternHeight})",
    };
}
