using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Gpui.Renderer.Vulkan;

// C# mirrors of the instance structs in Shaders/common.glsl. They contain only 16-byte vectors,
// so std430 and C# sequential layout agree with no implicit padding; GpuStructTests checks the
// sizes. Colors are converted from HSLA to straight-alpha sRGB on the CPU, exactly as the software
// renderer does, so both renderers shade from identical inputs.

[StructLayout(LayoutKind.Sequential)]
internal struct GpuQuad
{
    public const int Size = 14 * 16;
    public Vector4 Bounds;
    public Vector4 Clip;
    public Vector4 Color0;
    public Vector4 Color1;
    public Vector4 BorderColor;
    public Vector4 CornerRadii;
    public Vector4 BorderWidths;
    public Vector4 BackgroundParams;
    public UInt4 Flags;
    // Port-only: per-side border colors (BorderColor is the top side's when Extra.X is 1).
    public Vector4 BorderColorRight;
    public Vector4 BorderColorBottom;
    public Vector4 BorderColorLeft;
    /// <summary>Per-side border colors (0/1), first gradient stop, gradient stop count (0: two-stop GPUI gradient), transformed (0/1).</summary>
    public UInt4 Extra;
    /// <summary>Port-only rigid transform: cos, sin, tx, ty.</summary>
    public Vector4 Transform;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuShadow
{
    public const int Size = 9 * 16;
    public Vector4 Bounds;
    public Vector4 Clip;
    public Vector4 Color;
    public Vector4 ShapeBounds;
    public Vector4 ShapeRadii;
    public Vector4 Radii;
    /// <summary>Blur radius, inset (0/1), transformed (0/1), port-only excludes box (0/1).</summary>
    public Vector4 Params;
    public Vector4 Transform;
    /// <summary>Port-only: the box cut out of an outer shadow when <c>Params.W</c> is 1 (rounded by <see cref="Radii"/>).</summary>
    public Vector4 ExcludedBounds;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuUnderline
{
    public const int Size = 5 * 16;
    public Vector4 Bounds;
    public Vector4 Clip;
    public Vector4 Color;
    public Vector4 Params;
    public Vector4 Transform;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuMonoSprite
{
    public const int Size = 6 * 16;
    public Vector4 Bounds;
    public Vector4 Clip;
    public Vector4 Color;
    public Vector4 Tile;
    public Vector4 Transform;
    public Vector4 Translation;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuPolySprite
{
    public const int Size = 8 * 16;
    public Vector4 Bounds;
    public Vector4 Clip;
    public Vector4 Tile;
    public Vector4 Radii;
    public Vector4 Params;
    public Vector4 Transform;
    /// <summary>Port-only background tiling: origin.xy, tile size.zw (tile width 0: none).</summary>
    public Vector4 Tiling;
    /// <summary>Port-only background tiling: step.xy, repeat x (0/1), repeat y (0/1).</summary>
    public Vector4 TilingStep;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuPath
{
    public const int Size = 8 * 16;
    public Vector4 Bounds;
    public Vector4 Clip;
    public Vector4 Color0;
    public Vector4 Color1;
    public Vector4 BackgroundParams;
    public UInt4 Flags;
    public UInt4 Bands;
    /// <summary>Port-only: unused, first gradient stop, gradient stop count, unused.</summary>
    public UInt4 Extra;
}

[StructLayout(LayoutKind.Sequential)]
internal record struct UInt4(uint X, uint Y, uint Z, uint W);

/// <summary>Scene primitive → GPU instance conversions.</summary>
internal static class GpuConvert
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Rect(in Bounds<ScaledPixels> b) => new(b.Origin.X.Value, b.Origin.Y.Value, b.Size.Width.Value, b.Size.Height.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Rect(in Bounds<DevicePixels> b) => new(b.Origin.X.Value, b.Origin.Y.Value, b.Size.Width.Value, b.Size.Height.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Radii(in Corners<ScaledPixels> c) => new(c.TopLeft.Value, c.TopRight.Value, c.BottomRight.Value, c.BottomLeft.Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    /// <summary>A port-only rigid transform as the shaders read it: cos, sin, tx, ty.</summary>
    public static Vector4 Rigid(in RigidTransform t)
    {
        (float sin, float cos) = MathF.SinCos(t.Angle);
        return new(cos, sin, t.Tx, t.Ty);
    }

    public static Vector4 Color(Hsla color)
    {
        Rgba rgba = color.ToRgba();
        return new(rgba.R, rgba.G, rgba.B, rgba.A);
    }

    /// <summary>The two prepared background colors (Oklab for Oklab gradients), as the shaders' <c>prepare_background</c>.</summary>
    public static (Vector4 Color0, Vector4 Color1) PrepareBackground(in Background background)
    {
        switch (background.Tag)
        {
            case BackgroundTag.LinearGradient:
            {
                Vector4 c0 = Color(background.Colors[0].Color);
                Vector4 c1 = Color(background.Colors[1].Color);
                switch (background.ColorSpace)
                {
                    case ColorSpace.Oklab:
                        c0 = LinearToOklab(SrgbToLinear(c0));
                        c1 = LinearToOklab(SrgbToLinear(c1));
                        break;
                    case ColorSpace.Srgb:
                        break;
                }
                return (c0, c1);
            }
            case BackgroundTag.Solid:
            case BackgroundTag.PatternSlash:
            case BackgroundTag.Checkerboard:
            case BackgroundTag.RadialGradient:
            case BackgroundTag.ConicGradient:
                return (Color(background.SolidColor), default);
        }
        return (Color(background.SolidColor), default);
    }

    /// <summary>
    /// The background's shader parameters: angle and stop percentages for gradients, the cell size
    /// for checkerboards. The slash pattern's packed width/gap float is decoded here, with the
    /// software renderer's exact float math, into (period, threshold, stripe x, stripe y): the
    /// shader's <c>fmod</c> on the packed value (≈2²⁴) lost the gap's fractional bits.
    /// </summary>
    public static Vector4 BackgroundParams(in Background background, in Bounds<ScaledPixels> bounds)
    {
        switch (background.Tag)
        {
            case BackgroundTag.RadialGradient when background.Gradient is { } gradient:
            {
                // A tiled gradient's geometry is its first tile's.
                Bounds<ScaledPixels> area = gradient.Tile is { } tile ? tile.Resolve(bounds, background.DeviceScale) : bounds;
                float w = area.Size.Width.Value, h = area.Size.Height.Value;
                float cx = gradient.CenterX * w, cy = gradient.CenterY * h;
                (float rx, float ry) = gradient.Radii(w, h, cx, cy);
                return new(area.Origin.X.Value + cx, area.Origin.Y.Value + cy, rx, ry);
            }
            case BackgroundTag.ConicGradient when background.Gradient is { } conic:
            {
                // Port-only: the center in device pixels and the start angle.
                Bounds<ScaledPixels> area = conic.Tile is { } tile ? tile.Resolve(bounds, background.DeviceScale) : bounds;
                return new(area.Origin.X.Value + (conic.CenterX * area.Size.Width.Value), area.Origin.Y.Value + (conic.CenterY * area.Size.Height.Value),
                    background.GradientAngleOrPatternHeight, 0);
            }
            case BackgroundTag.PatternSlash:
            {
                float encoded = background.GradientAngleOrPatternHeight;
                float patternWidth = encoded / 65535f / 255f;
                float patternInterval = encoded % 65535f / 255f;
                float patternHeight = patternWidth + patternInterval;
                float angle = MathF.PI / 4f;
                float period = patternHeight * MathF.Sin(angle);
                float threshold = period * (patternWidth / patternHeight) / 2f;
                return new(period, threshold, MathF.Cos(angle), MathF.Sin(angle));
            }
            case BackgroundTag.Solid:
            case BackgroundTag.LinearGradient:
            case BackgroundTag.Checkerboard:
            case BackgroundTag.RadialGradient:
            case BackgroundTag.ConicGradient:
                return new(background.GradientAngleOrPatternHeight, background.Colors[0].Percentage, background.Colors[1].Percentage, 0);
        }
        return new(background.GradientAngleOrPatternHeight, background.Colors[0].Percentage, background.Colors[1].Percentage, 0);
    }

    /// <summary>
    /// Port-only: appends a stop-table gradient's stops (prepared color, position) to <paramref name="stops"/> and
    /// returns (first stop, stop count), or (0, 0) for GPUI's own backgrounds.
    /// </summary>
    /// The second vector of the first two stops carries the port-only repetition, units and tile:
    /// stop 0 (position, <see cref="GradientStops.ShaderFlags"/>, device scale, tile x), stop 1 (position, tile y, tile
    /// width, tile height), the tile in device pixels.
    public static (uint First, uint Count) AppendGradientStops(in Background background, in Bounds<ScaledPixels> bounds, Gpui.Util.Pooling.PooledList<Vector4>? stops)
    {
        if (background.Gradient is not { } gradient || stops is null)
        {
            return (0, 0);
        }
        uint first = (uint)(stops.Count / 2);
        float opacity = background.GradientOpacity;
        float scale = background.DeviceScale;
        Bounds<ScaledPixels> tile = gradient.Tile is { } t ? t.Resolve(bounds, scale) : bounds;
        int index = 0;
        foreach (LinearColorStop stop in gradient.Stops)
        {
            Vector4 c = Color(stop.Color);
            c.W *= opacity;
            if (background.ColorSpace == ColorSpace.Oklab)
            {
                c = LinearToOklab(SrgbToLinear(c));
            }
            stops.Add(c);
            stops.Add(index switch
            {
                0 => new Vector4(stop.Percentage, gradient.ShaderFlags, scale, tile.Origin.X.Value),
                1 => new Vector4(stop.Percentage, tile.Origin.Y.Value, tile.Size.Width.Value, tile.Size.Height.Value),
                _ => new Vector4(stop.Percentage, 0, 0, 0),
            });
            index++;
        }
        return (first, (uint)gradient.Stops.Length);
    }

    /// <summary>The number of stop-table entries (two vectors each) a background needs.</summary>
    public static int GradientStopCount(in Background background) => background.Gradient?.Stops.Length ?? 0;

    public static void Write(in Quad quad, ref GpuQuad gpu) => Write(quad, ref gpu, null);

    public static void Write(in Quad quad, ref GpuQuad gpu, Gpui.Util.Pooling.PooledList<Vector4>? gradientStops)
    {
        (Vector4 c0, Vector4 c1) = PrepareBackground(quad.Background);
        gpu.Bounds = Rect(quad.Bounds);
        gpu.Clip = Rect(quad.ContentMask.Bounds);
        gpu.Color0 = c0;
        gpu.Color1 = c1;
        gpu.BorderColor = Color(quad.BorderColor);
        gpu.CornerRadii = Radii(quad.CornerRadii);
        Edges<ScaledPixels> w = quad.BorderWidths;
        gpu.BorderWidths = new(w.Top.Value, w.Right.Value, w.Bottom.Value, w.Left.Value);
        gpu.BackgroundParams = BackgroundParams(quad.Background, quad.Bounds);
        gpu.Flags = new((uint)quad.Background.Tag, (uint)quad.Background.ColorSpace, (uint)quad.BorderStyle, 0);
        (uint firstStop, uint stopCount) = AppendGradientStops(quad.Background, quad.Bounds, gradientStops);
        gpu.Extra = new(0, firstStop, stopCount, quad.Transform.IsIdentity ? 0u : 1u);
        gpu.Transform = Rigid(quad.Transform);
        if (quad.BorderColors is { } sides)
        {
            gpu.BorderColor = Color(sides.Top);
            gpu.BorderColorRight = Color(sides.Right);
            gpu.BorderColorBottom = Color(sides.Bottom);
            gpu.BorderColorLeft = Color(sides.Left);
            gpu.Extra = gpu.Extra with { X = 1 };
        }
    }

    public static void Write(in Shadow shadow, ref GpuShadow gpu)
    {
        gpu.Bounds = Rect(shadow.Bounds);
        gpu.Clip = Rect(shadow.ContentMask.Bounds);
        gpu.Color = Color(shadow.Color);
        gpu.ShapeBounds = Rect(shadow.ShapeBounds);
        gpu.ShapeRadii = Radii(shadow.ShapeCornerRadii);
        gpu.Radii = Radii(shadow.CornerRadii);
        gpu.Params = new(shadow.BlurRadius.Value, shadow.Inset ? 1 : 0, shadow.Transform.IsIdentity ? 0 : 1, shadow.ExcludesBox ? 1 : 0);
        gpu.Transform = Rigid(shadow.Transform);
        gpu.ExcludedBounds = Rect(shadow.ExcludedBounds);
    }

    public static void Write(in Underline underline, ref GpuUnderline gpu)
    {
        gpu.Bounds = Rect(underline.Bounds);
        gpu.Clip = Rect(underline.ContentMask.Bounds);
        gpu.Color = Color(underline.Color);
        gpu.Params = new(underline.Thickness.Value, underline.Wavy ? 1 : 0, underline.WaveThickness.Value, underline.Transform.IsIdentity ? 0 : 1);
        gpu.Transform = Rigid(underline.Transform);
    }

    /// <summary>The vectors a sprite fill record takes in the gradient stop buffer (see <see cref="AppendSpriteFill"/>).</summary>
    public static int SpriteFillVectors(SpriteFill fill) => 6 + (2 * GradientStopCount(fill.Background));

    /// <summary>
    /// Port-only: appends a <see cref="SpriteFill"/> to the gradient stop buffer as six vectors (bounds, prepared colors,
    /// background params, (tag, color space, first stop, stop count), unused) followed by its stop table, and returns
    /// the record's vector index + 1 for <c>GpuMonoSprite.Translation.W</c>.
    /// </summary>
    public static float AppendSpriteFill(SpriteFill fill, Gpui.Util.Pooling.PooledList<Vector4> stops)
    {
        int record = stops.Count;
        (Vector4 c0, Vector4 c1) = PrepareBackground(fill.Background);
        uint count = (uint)GradientStopCount(fill.Background);
        stops.Add(Rect(fill.Bounds));
        stops.Add(c0);
        stops.Add(c1);
        stops.Add(BackgroundParams(fill.Background, fill.Bounds));
        stops.Add(new Vector4((uint)fill.Background.Tag, (uint)fill.Background.ColorSpace, count > 0 ? (record + 6) / 2 : 0, count));
        stops.Add(default);
        AppendGradientStops(fill.Background, fill.Bounds, stops);
        return record + 1;
    }

    public static void Write(in Bounds<ScaledPixels> bounds, in ContentMask<ScaledPixels> mask, Hsla color, in AtlasTile tile, in TransformationMatrix t, ref GpuMonoSprite gpu)
    {
        gpu.Bounds = Rect(bounds);
        gpu.Clip = Rect(mask.Bounds);
        gpu.Color = Color(color);
        gpu.Tile = Rect(tile.Bounds);
        gpu.Transform = new(t.M00, t.M01, t.M10, t.M11);
        // Texels map 1:1 to pixels only for an untransformed tile of the sprite's own size; a tile
        // rasterized at another size (2× SVG masks) is sampled through its UVs, like a transform.
        bool oneToOne = t.IsUnit
            && MathF.Abs(bounds.Size.Width.Value - tile.Bounds.Size.Width.Value) <= 0.5f
            && MathF.Abs(bounds.Size.Height.Value - tile.Bounds.Size.Height.Value) <= 0.5f;
        gpu.Translation = new(t.Tx, t.Ty, oneToOne ? 1 : 0, 0);
    }

    public static void Write(in PolychromeSprite sprite, ref GpuPolySprite gpu)
    {
        gpu.Bounds = Rect(sprite.Bounds);
        gpu.Clip = Rect(sprite.ContentMask.Bounds);
        gpu.Tile = Rect(sprite.Tile.Bounds);
        gpu.Radii = Radii(sprite.CornerRadii);
        gpu.Params = new(sprite.Opacity, sprite.Grayscale ? 1 : 0, sprite.CornerRadii != default ? 1 : 0, sprite.Transform.IsIdentity ? 0 : 1);
        gpu.Transform = Rigid(sprite.Transform);
        SpriteTiling t = sprite.Tiling;
        if (t.IsNone)
        {
            gpu.Tiling = default;
            gpu.TilingStep = default;
        }
        else
        {
            gpu.Tiling = new(t.OriginX, t.OriginY, t.TileWidth, t.TileHeight);
            gpu.TilingStep = new(t.StepX, t.StepY, (t.Flags & SpriteTilingFlags.RepeatX) != 0 ? 1 : 0, (t.Flags & SpriteTilingFlags.RepeatY) != 0 ? 1 : 0);
        }
    }

    /// <summary>Writes a path whose row bands are (first band, band count, first pixel row, rows per band).</summary>
    public static void Write(in PaintedPath path, UInt4 bands, ref GpuPath gpu, Gpui.Util.Pooling.PooledList<Vector4>? gradientStops = null)
    {
        (Vector4 c0, Vector4 c1) = PrepareBackground(path.Color);
        gpu.Bounds = Rect(path.Bounds);
        gpu.Clip = Rect(path.ContentMask.Bounds);
        gpu.Color0 = c0;
        gpu.Color1 = c1;
        gpu.BackgroundParams = BackgroundParams(path.Color, path.Bounds);
        gpu.Flags = new((uint)path.Color.Tag, (uint)path.Color.ColorSpace, (uint)path.FillRule, 0);
        gpu.Bands = bands;
        (uint firstStop, uint stopCount) = AppendGradientStops(path.Color, path.Bounds, gradientStops);
        gpu.Extra = new(0, firstStop, stopCount, 0);
    }

    private static float SrgbToLinear(float a) => a < 0.04045f ? a / 12.92f : MathF.Pow((a + 0.055f) / 1.055f, 2.4f);

    private static Vector4 SrgbToLinear(Vector4 c) => new(SrgbToLinear(c.X), SrgbToLinear(c.Y), SrgbToLinear(c.Z), c.W);

    private static Vector4 LinearToOklab(Vector4 c)
    {
        float l = MathF.Cbrt((0.4122214708f * c.X) + (0.5363325363f * c.Y) + (0.0514459929f * c.Z));
        float m = MathF.Cbrt((0.2119034982f * c.X) + (0.6806995451f * c.Y) + (0.1073969566f * c.Z));
        float s = MathF.Cbrt((0.0883024619f * c.X) + (0.2817188376f * c.Y) + (0.6299787005f * c.Z));
        return new(
            (0.2104542553f * l) + (0.7936177850f * m) - (0.0040720468f * s),
            (1.9779984951f * l) - (2.4285922050f * m) + (0.4505937099f * s),
            (0.0259040371f * l) + (0.7827717662f * m) - (0.8086757660f * s),
            c.W);
    }
}
