using System.Runtime.InteropServices;

namespace Gpui;

/// <summary>Paint order assigned when a primitive is inserted into a <see cref="Scene"/>.</summary>
public readonly record struct DrawOrder(uint Value) : IComparable<DrawOrder>
{
    public int CompareTo(DrawOrder other) => Value.CompareTo(other.Value);
}

/// <summary>A primitive with a draw order, so the scene can assign it generically.</summary>
internal interface IOrderedPrimitive
{
    DrawOrder Order { get; set; }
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

/// <summary>
/// Port-only: a rotation about the origin followed by a translation, mapping a primitive's own (axis-aligned) device
/// coordinates to the window's. The default is the identity. Painting inside a transformed element
/// (<see cref="Window.PushPaintTransform"/>) bakes the transform's scale into the primitive's geometry and keeps the
/// rest here, so renderers shade in the primitive's own space with exact antialiasing.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct RigidTransform(float Angle, float Tx, float Ty)
{
    public bool IsIdentity => Angle == 0f && Tx == 0f && Ty == 0f;

    /// <summary>Maps a point of the primitive's space to the window's.</summary>
    public System.Numerics.Vector2 Apply(System.Numerics.Vector2 p)
    {
        (float sin, float cos) = MathF.SinCos(Angle);
        return new((cos * p.X) - (sin * p.Y) + Tx, (sin * p.X) + (cos * p.Y) + Ty);
    }

    /// <summary>The window's bounding box of <paramref name="bounds"/> mapped by this transform.</summary>
    public Bounds<ScaledPixels> TransformBounds(in Bounds<ScaledPixels> bounds)
    {
        if (IsIdentity)
        {
            return bounds;
        }
        (float sin, float cos) = MathF.SinCos(Angle);
        return new TransformationMatrix(cos, -sin, sin, cos, Tx, Ty).TransformBounds(bounds);
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct Quad : IOrderedPrimitive
{
    public DrawOrder Order;

    DrawOrder IOrderedPrimitive.Order { readonly get => Order; set => Order = value; }

    public BorderStyle BorderStyle;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Background Background;
    public Hsla BorderColor;
    public Corners<ScaledPixels> CornerRadii;
    public Edges<ScaledPixels> BorderWidths;
    /// <summary>
    /// Port-only: per-side border colors (top, right, bottom, left) replacing <see cref="BorderColor"/> when set.
    /// Adjacent sides split along the line from the outer corner to the inner corner, as Chromium paints them.
    /// </summary>
    public Edges<Hsla>? BorderColors;
    /// <summary>Port-only: where the quad is placed when painted inside a rotated element (identity otherwise).</summary>
    public RigidTransform Transform;

    /// <summary>True when some side's border has a visible color.</summary>
    public readonly bool HasVisibleBorderColor => BorderColors is { } sides
        ? !(sides.Top.IsTransparent && sides.Right.IsTransparent && sides.Bottom.IsTransparent && sides.Left.IsTransparent)
        : !BorderColor.IsTransparent;
}

[StructLayout(LayoutKind.Sequential)]
public struct Shadow : IOrderedPrimitive
{
    public DrawOrder Order;

    DrawOrder IOrderedPrimitive.Order { readonly get => Order; set => Order = value; }

    public ScaledPixels BlurRadius;
    public Bounds<ScaledPixels> Bounds;
    public Corners<ScaledPixels> CornerRadii;
    public ContentMask<ScaledPixels> ContentMask;
    public Hsla Color;
    /// <summary>The casting shape; inset shadows are clipped to it.</summary>
    public Bounds<ScaledPixels> ShapeBounds;
    public Corners<ScaledPixels> ShapeCornerRadii;
    public PaddedBool32 Inset;
    /// <summary>
    /// Port-only: an outer shadow that is clipped to outside <see cref="ExcludedBounds"/> rounded by
    /// <see cref="CornerRadii"/> (CSS: outer box shadows don't show through a translucent box). False: Rust's shadows.
    /// </summary>
    public PaddedBool32 ExcludesBox;
    /// <summary>Port-only: where the shadow is placed when painted inside a rotated element (identity otherwise).</summary>
    public RigidTransform Transform;
    /// <summary>Port-only: the casting element's border box, cut out of the shadow when <see cref="ExcludesBox"/> is set.</summary>
    public Bounds<ScaledPixels> ExcludedBounds;
}

[StructLayout(LayoutKind.Sequential)]
public struct Underline : IOrderedPrimitive
{
    public DrawOrder Order;

    DrawOrder IOrderedPrimitive.Order { readonly get => Order; set => Order = value; }

    public ScaledPixels WaveThickness;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Hsla Color;
    public ScaledPixels Thickness;
    public PaddedBool32 Wavy;
    /// <summary>Port-only: where the underline is placed when painted inside a rotated element (identity otherwise).</summary>
    public RigidTransform Transform;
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

    /// <summary>The axis-aligned bounds of the transformed rectangle (GPUI's <c>transform_bounds</c>).</summary>
    public Bounds<ScaledPixels> TransformBounds(Bounds<ScaledPixels> bounds)
    {
        if (IsUnit)
        {
            return bounds;
        }
        Point<ScaledPixels> first = Transform(bounds.Origin);
        Point<ScaledPixels> topRight = Transform(bounds.TopRight);
        Point<ScaledPixels> bottomLeft = Transform(bounds.BottomLeft);
        Point<ScaledPixels> bottomRight = Transform(bounds.BottomRight);
        Point<ScaledPixels> topLeft = first.Min(topRight).Min(bottomLeft).Min(bottomRight);
        Point<ScaledPixels> lowerRight = first.Max(topRight).Max(bottomLeft).Max(bottomRight);
        return Bounds<ScaledPixels>.FromCorners(topLeft, lowerRight);
    }

    private Point<ScaledPixels> Transform(Point<ScaledPixels> corner)
    {
        (float x, float y) = Apply(corner.X.Value, corner.Y.Value);
        return new(new(x), new(y));
    }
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
public struct MonochromeSprite : IOrderedPrimitive
{
    public DrawOrder Order;

    DrawOrder IOrderedPrimitive.Order { readonly get => Order; set => Order = value; }

    private readonly uint _pad;
    public AtlasTile Tile;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Hsla Color;
    public TransformationMatrix Transformation;
    /// <summary>
    /// Port-only: paints the mask with a background instead of <see cref="Color"/> (CSS <c>background-clip: text</c>);
    /// <see cref="Color"/> then only steers the coverage correction. <see cref="Scene.SpriteFillOf"/> resolves it (from
    /// <see cref="Scene.AddSpriteFill"/>); the default, none, is Rust's solid sprite. An id rather than a reference keeps
    /// sprites free of object references, which every copy into the scene's lists would pay a write barrier for.
    /// </summary>
    public SpriteFillId Fill;
}

/// <summary>Port-only: a <see cref="SpriteFill"/> registered with a scene (<see cref="Scene.AddSpriteFill"/>); 0 is none.</summary>
public readonly record struct SpriteFillId(int Value)
{
    public bool IsNone => Value == 0;
}

/// <summary>
/// Port-only: a background evaluated over <see cref="Bounds"/> (device pixels) that fills monochrome sprites, so a
/// gradient spans a whole text element rather than each glyph. Shared by the sprites of one text element.
/// </summary>
public sealed class SpriteFill(Background background, Bounds<ScaledPixels> bounds)
{
    public Background Background { get; } = background;

    public Bounds<ScaledPixels> Bounds { get; } = bounds;
}

[StructLayout(LayoutKind.Sequential)]
public struct SubpixelSprite : IOrderedPrimitive
{
    public DrawOrder Order;

    DrawOrder IOrderedPrimitive.Order { readonly get => Order; set => Order = value; }

    private readonly uint _pad;
    public AtlasTile Tile;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Hsla Color;
    public TransformationMatrix Transformation;
}

[StructLayout(LayoutKind.Sequential)]
public struct PolychromeSprite : IOrderedPrimitive
{
    public DrawOrder Order;

    DrawOrder IOrderedPrimitive.Order { readonly get => Order; set => Order = value; }

    private readonly uint _pad;
    public AtlasTile Tile;
    public PaddedBool32 Grayscale;
    public float Opacity;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Corners<ScaledPixels> CornerRadii;
    /// <summary>Port-only: where the image is placed when painted inside a rotated element (identity otherwise).</summary>
    public RigidTransform Transform;
    /// <summary>
    /// Port-only: repeats the tile over <see cref="Bounds"/> as CSS backgrounds do (default: none, the tile stretched over
    /// the bounds as in Rust).
    /// </summary>
    public SpriteTiling Tiling;
}

/// <summary>Port-only: which axes a <see cref="SpriteTiling"/> repeats along.</summary>
[Flags]
public enum SpriteTilingFlags : uint
{
    None = 0,
    RepeatX = 1,
    RepeatY = 2,
}

/// <summary>
/// Port-only: CSS background tiling for a <see cref="PolychromeSprite"/> (device pixels, in the sprite's own space). The
/// atlas tile is drawn as a copy of <see cref="TileWidth"/> × <see cref="TileHeight"/> whose top left corner is at
/// (<see cref="OriginX"/>, <see cref="OriginY"/>); along a repeated axis copies follow every <see cref="StepX"/> /
/// <see cref="StepY"/> (more than the tile size for <c>background-repeat: space</c>, leaving gaps). Only the parts
/// inside the sprite's (rounded) bounds show. <see cref="TileWidth"/> 0 (the default) means no tiling.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct SpriteTiling(float OriginX, float OriginY, float TileWidth, float TileHeight, float StepX, float StepY, SpriteTilingFlags Flags)
{
    public bool IsNone => !(TileWidth > 0f && TileHeight > 0f);

    /// <summary>
    /// How much of the pixel spanning <paramref name="p"/> ± 0.5 copies cover along one axis (0-1; copies are
    /// antialiased at their ends, as Chromium draws each copy), and where to sample: the pixel center in the copy it
    /// falls in, or the nearest copy edge in a gap. The shaders compute the same.
    /// </summary>
    public static float Cover(float p, float origin, float tile, float step, bool repeat, out float local)
    {
        local = p - origin;
        if (repeat)
        {
            local -= MathF.Floor(local / step) * step;
            if (step == tile)
            {
                return 1f;
            }
        }
        float coverage = Math.Clamp(MathF.Min(local + 0.5f, tile) - MathF.Max(local - 0.5f, 0f), 0f, 1f);
        if (repeat)
        {
            // The neighbouring copies, a step before and after.
            coverage += Math.Clamp(MathF.Min(local + 0.5f, tile - step) - (local - 0.5f), 0f, 1f);
            coverage += Math.Clamp((local + 0.5f) - MathF.Max(local - 0.5f, step), 0f, 1f);
            if (local >= tile)
            {
                // In a gap: sample the nearer copy's edge.
                local = local - tile < step - local ? tile - 1e-3f : 0f;
            }
        }
        else
        {
            local = Math.Clamp(local, 0f, tile - 1e-3f);
        }
        return MathF.Min(coverage, 1f);
    }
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
public struct PaintedPath : IOrderedPrimitive
{
    public DrawOrder Order;

    DrawOrder IOrderedPrimitive.Order { readonly get => Order; set => Order = value; }

    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
    public Background Color;
    public FillRule FillRule;
    public int VertexStart;
    public int VertexCount;
    public int ContourStart;
    public int ContourCount;
}

/// <summary>
/// Discriminates primitive kinds; the order is the paint order within one draw order.
/// </summary>
/// <remarks>
/// GPUI also has <c>Surface</c> and <c>NativeView</c> after <see cref="PolychromeSprite"/>; the
/// port has neither primitive yet.
/// </remarks>
public enum PrimitiveKind : byte
{
    Shadow,
    Quad,
    Path,
    Underline,
    MonochromeSprite,
    SubpixelSprite,
    PolychromeSprite,
    /// <summary>Port-only: an effect layer's filtered content composited into its parent (<see cref="EffectComposite"/>).</summary>
    Effect,
    /// <summary>Port-only: a filter applied to what's already drawn behind a box (<see cref="BackdropFilter"/>).</summary>
    Backdrop,
}

/// <summary>
/// Port-only: draws effect layer <see cref="Layer"/> (an index into the root scene's <see cref="Scene.EffectLayers"/>):
/// its content scene rendered offscreen, filtered and composited over what's below within <see cref="Bounds"/> (the
/// layer's output bounds, whole device pixels) and <see cref="ContentMask"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct EffectComposite : IOrderedPrimitive
{
    public DrawOrder Order;

    DrawOrder IOrderedPrimitive.Order { readonly get => Order; set => Order = value; }

    public int Layer;
    public Bounds<ScaledPixels> Bounds;
    public ContentMask<ScaledPixels> ContentMask;
}

/// <summary>
/// Port-only: CSS <c>backdrop-filter</c>. When drawn, the pixels already drawn inside <see cref="Bounds"/> are filtered
/// by <see cref="Filter"/> (lengths × <see cref="Scale"/>; blurs mirror at the bounds' edges) and drawn back over
/// themselves inside <see cref="Bounds"/> rounded by <see cref="CornerRadii"/> and <see cref="ContentMask"/>.
/// </summary>
public struct BackdropFilter : IOrderedPrimitive
{
    public DrawOrder Order;

    DrawOrder IOrderedPrimitive.Order { readonly get => Order; set => Order = value; }

    public Bounds<ScaledPixels> Bounds;
    public Corners<ScaledPixels> CornerRadii;
    public ContentMask<ScaledPixels> ContentMask;
    public ElementFilter Filter;
    public float Scale;
}

/// <summary>Port-only: what <see cref="Scene.PushEffect"/> opens: the filter and the clip of the layer's output.</summary>
public readonly record struct EffectParams(ElementFilter? Filter, float Scale, ContentMask<ScaledPixels> ContentMask);

/// <summary>
/// Port-only: an offscreen layer of a scene (CSS <c>filter</c>): primitives painted while it is open go to
/// <see cref="Content"/>; renderers draw that offscreen, apply <see cref="Filter"/> and composite the result where the
/// parent scene's <see cref="EffectComposite"/> says. Reused from frame to frame.
/// </summary>
public sealed class EffectLayer
{
    internal EffectLayer(Scene root) => Content = new Scene(root);

    /// <summary>The layer's primitives (sorted by <see cref="Scene.Finish"/> like any scene).</summary>
    public Scene Content { get; }

    public ElementFilter? Filter { get; internal set; }

    /// <summary>Device pixels per logical pixel for the filter's lengths.</summary>
    public float Scale { get; internal set; }

    /// <summary>The filtered output's bounds (whole device pixels, clipped to the layer's mask); empty when nothing shows.</summary>
    public Bounds<ScaledPixels> Bounds { get; internal set; }

    /// <summary>The clip the layer was opened under, which its output is drawn within.</summary>
    public ContentMask<ScaledPixels> ContentMask { get; internal set; }

    /// <summary>
    /// Port-only CSS <c>mask-image</c>: when <see cref="HasMask"/>, the filtered content is multiplied by the alpha of this
    /// scene (drawn over the layer's bounds, not filtered); outside what it draws the layer is hidden.
    /// </summary>
    public Scene? Mask { get; internal set; }

    /// <summary>Whether <see cref="Mask"/> was painted for this frame's layer.</summary>
    public bool HasMask { get; internal set; }

    internal bool MaskOpen { get; set; }
}
