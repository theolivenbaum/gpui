using System.Runtime.InteropServices;

namespace Gpui;

/// <summary>Paint order assigned when a primitive is inserted into a <see cref="Scene"/>.</summary>
public readonly record struct DrawOrder(uint Value) : IComparable<DrawOrder>
{
    public int CompareTo(DrawOrder other) => Value.CompareTo(other.Value);
}

/// <summary>A 32-bit boolean, matching shader layouts where <c>bool</c> is four bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct PaddedBool32(uint Value)
{
    public static implicit operator PaddedBool32(bool value) => new(value ? 1u : 0u);

    public static implicit operator bool(PaddedBool32 value) => value.Value != 0;
}

/// <summary>The clip rectangle a primitive is painted within.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct ContentMask<T>(Bounds<T> Bounds) where T : struct, IUnit<T>
{
    public ContentMask<T> Intersect(ContentMask<T> other) => new(Bounds.Intersect(other.Bounds));
}

public static class ContentMaskExtensions
{
    public static ContentMask<ScaledPixels> Scale(this ContentMask<Pixels> mask, float factor) => new(mask.Bounds.Scale(factor));
}

public enum BorderStyle : uint
{
    Solid = 0,
    Dashed = 1,
}

[StructLayout(LayoutKind.Sequential)]
public struct Quad
{
    public DrawOrder Order;
    public BorderStyle BorderStyle;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Background Background;
    public Hsla BorderColor;
    public Corners<ScaledPixels> CornerRadii;
    public Edges<ScaledPixels> BorderWidths;
}

[StructLayout(LayoutKind.Sequential)]
public struct Shadow
{
    public DrawOrder Order;
    public ScaledPixels BlurRadius;
    public Bounds<ScaledPixels> Bounds;
    public Corners<ScaledPixels> CornerRadii;
    public ContentMask<ScaledPixels> ContentMask;
    public Hsla Color;
    /// <summary>The casting shape; inset shadows are clipped to it.</summary>
    public Bounds<ScaledPixels> ShapeBounds;
    public Corners<ScaledPixels> ShapeCornerRadii;
    public PaddedBool32 Inset;
    private readonly uint _pad;
}

[StructLayout(LayoutKind.Sequential)]
public struct Underline
{
    public DrawOrder Order;
    public ScaledPixels WaveThickness;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Hsla Color;
    public ScaledPixels Thickness;
    public PaddedBool32 Wavy;
}

/// <summary>A 2D affine transform: row-major 2×2 rotation/scale plus translation.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct TransformationMatrix(float M00, float M01, float M10, float M11, float Tx, float Ty)
{
    public static TransformationMatrix Unit => new(1, 0, 0, 1, 0, 0);

    public bool IsUnit => this == Unit;

    public static TransformationMatrix Translation(float x, float y) => new(1, 0, 0, 1, x, y);

    public static TransformationMatrix Rotation(Radians angle)
    {
        (float sin, float cos) = MathF.SinCos(angle.Value);
        return new(cos, -sin, sin, cos, 0, 0);
    }

    public static TransformationMatrix Scaling(float sx, float sy) => new(sx, 0, 0, sy, 0, 0);

    /// <summary>Returns <c>this * other</c>: applies <paramref name="other"/> first.</summary>
    public TransformationMatrix Compose(TransformationMatrix other) => new(
        (M00 * other.M00) + (M01 * other.M10),
        (M00 * other.M01) + (M01 * other.M11),
        (M10 * other.M00) + (M11 * other.M10),
        (M10 * other.M01) + (M11 * other.M11),
        (M00 * other.Tx) + (M01 * other.Ty) + Tx,
        (M10 * other.Tx) + (M11 * other.Ty) + Ty);

    public (float X, float Y) Apply(float x, float y) => ((M00 * x) + (M01 * y) + Tx, (M10 * x) + (M11 * y) + Ty);
}

public enum AtlasTextureKind : uint
{
    Monochrome = 0,
    Polychrome = 1,
    Subpixel = 2,
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct AtlasTextureId(uint Index, AtlasTextureKind Kind);

public readonly record struct TileId(uint Value);

/// <summary>A rectangle of an atlas texture holding a rasterized glyph, image or SVG.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct AtlasTile(AtlasTextureId TextureId, TileId TileId, uint Padding, Bounds<DevicePixels> Bounds);

[StructLayout(LayoutKind.Sequential)]
public struct MonochromeSprite
{
    public DrawOrder Order;
    private readonly uint _pad;
    public AtlasTile Tile;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Hsla Color;
    public TransformationMatrix Transformation;
}

[StructLayout(LayoutKind.Sequential)]
public struct SubpixelSprite
{
    public DrawOrder Order;
    private readonly uint _pad;
    public AtlasTile Tile;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Hsla Color;
    public TransformationMatrix Transformation;
}

[StructLayout(LayoutKind.Sequential)]
public struct PolychromeSprite
{
    public DrawOrder Order;
    private readonly uint _pad;
    public AtlasTile Tile;
    public PaddedBool32 Grayscale;
    public float Opacity;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Corners<ScaledPixels> CornerRadii;
}

/// <summary>Fill rule for paths.</summary>
public enum FillRule : uint
{
    NonZero = 0,
    EvenOdd = 1,
}

/// <summary>
/// A filled vector path. Its flattened outline (closed polylines, scaled pixels) lives in the
/// scene's shared vertex buffer at <see cref="VertexStart"/>..+<see cref="VertexCount"/>;
/// <see cref="ContourEnds"/> records where each contour ends (exclusive, relative to start).
/// </summary>
public struct PaintedPath
{
    public DrawOrder Order;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Background Color;
    public FillRule FillRule;
    public int VertexStart;
    public int VertexCount;
    public int ContourStart;
    public int ContourCount;
}

/// <summary>Discriminates primitive kinds; the order is the paint order within one draw order.</summary>
public enum PrimitiveKind : byte
{
    Shadow,
    Quad,
    Path,
    Underline,
    MonochromeSprite,
    SubpixelSprite,
    PolychromeSprite,
}
