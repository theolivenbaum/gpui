using System.Numerics;
using System.Runtime.CompilerServices;

namespace Gpui.Renderer.Software;

/// <summary>
/// C# ports of the per-pixel functions in GPUI's WGSL shaders
/// (<c>.references/gpui/crates/gpui_renderer_wgpu/src/shaders.wgsl</c>), evaluated at pixel centers.
/// </summary>
internal static class Shaders
{
    public const float AntialiasThreshold = 0.5f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Saturate(float v) => Math.Clamp(v, 0f, 1f);

    /// <summary>
    /// GPUI's text gamma ratios for its default gamma 1.8 (<c>get_gamma_correction_ratios(1.8)</c>,
    /// adapted from Windows Terminal's DirectWrite renderer).
    /// </summary>
    public static readonly Vector4 TextGammaRatios = new(
        0.1469f / 4 * Norm13, -0.8911f / 4 * Norm24, 1.4644f / 4 * Norm13, -0.3234f / 4 * Norm24);

    private const float Norm13 = (float)(0x10000 / (255.0 * 255.0) * 4.0);
    private const float Norm24 = (float)(0x100 / 255.0 * 4.0);

    /// <summary>GPUI's default grayscale enhanced contrast (<c>GPUI_FONTS_GRAYSCALE_ENHANCED_CONTRAST</c>).</summary>
    public const float TextEnhancedContrast = 1f;

    /// <summary>
    /// Fills <paramref name="lut"/> with GPUI's contrast and gamma correction of a monochrome sprite's
    /// coverage for <paramref name="color"/> (<c>apply_contrast_and_gamma_correction</c> in its
    /// shaders): dark text is thickened, light text left as is.
    /// </summary>
    public static void TextCoverageCorrection(Span<byte> lut, float r, float g, float b)
    {
        float brightness = (0.30f * r) + (0.59f * g) + (0.11f * b);
        float k = TextEnhancedContrast * Saturate(4f * (0.75f - brightness));
        Vector4 ratios = TextGammaRatios;
        for (int i = 0; i < 256; i++)
        {
            float a = i / 255f;
            float contrasted = a * (k + 1f) / ((a * k) + 1f);
            float correction = (((ratios.X * brightness) + ratios.Y) * contrasted) + ((ratios.Z * brightness) + ratios.W);
            float corrected = contrasted + (contrasted * (1f - contrasted) * correction);
            lut[i] = (byte)Math.Clamp((int)MathF.Round(corrected * 255f), 0, 255);
        }
    }

    /// <summary>GPUI's default subpixel enhanced contrast (<c>GPUI_FONTS_SUBPIXEL_ENHANCED_CONTRAST</c>).</summary>
    public const float SubpixelEnhancedContrast = 0.5f;

    /// <summary>
    /// Fills <paramref name="lut"/> (3 × 256 entries: red, green, blue) with GPUI's per-channel correction of subpixel
    /// coverage for a color (<c>apply_contrast_and_gamma_correction3</c> in <c>fs_subpixel_sprite</c>): the contrast
    /// comes from the color's brightness, the gamma correction from each channel's own value.
    /// </summary>
    public static void SubpixelCoverageCorrection(Span<byte> lut, float r, float g, float b)
    {
        float brightness = (0.30f * r) + (0.59f * g) + (0.11f * b);
        float k = SubpixelEnhancedContrast * Saturate(4f * (0.75f - brightness));
        Vector4 ratios = TextGammaRatios;
        ReadOnlySpan<float> channels = [r, g, b];
        for (int c = 0; c < 3; c++)
        {
            float value = channels[c];
            for (int i = 0; i < 256; i++)
            {
                float a = i / 255f;
                float contrasted = a * (k + 1f) / ((a * k) + 1f);
                float correction = (((ratios.X * value) + ratios.Y) * contrasted) + ((ratios.Z * value) + ratios.W);
                float corrected = contrasted + (contrasted * (1f - contrasted) * correction);
                lut[(c * 256) + i] = (byte)Math.Clamp((int)MathF.Round(corrected * 255f), 0, 255);
            }
        }
    }

    public static float PickCornerRadius(Vector2 centerToPoint, in Corners<ScaledPixels> radii) =>
        centerToPoint.X < 0
            ? (centerToPoint.Y < 0 ? radii.TopLeft.Value : radii.BottomLeft.Value)
            : (centerToPoint.Y < 0 ? radii.TopRight.Value : radii.BottomRight.Value);

    public static float QuadSdfImpl(Vector2 cornerCenterToPoint, float cornerRadius)
    {
        if (cornerRadius == 0f)
        {
            return MathF.Max(cornerCenterToPoint.X, cornerCenterToPoint.Y);
        }
        float toInset = Vector2.Max(Vector2.Zero, cornerCenterToPoint).Length()
            + MathF.Min(0f, MathF.Max(cornerCenterToPoint.X, cornerCenterToPoint.Y));
        return toInset - cornerRadius;
    }

    public static float QuadSdf(Vector2 point, in Bounds<ScaledPixels> bounds, in Corners<ScaledPixels> radii)
    {
        var halfSize = new Vector2(bounds.Size.Width.Value, bounds.Size.Height.Value) / 2f;
        Vector2 center = new Vector2(bounds.Origin.X.Value, bounds.Origin.Y.Value) + halfSize;
        Vector2 centerToPoint = point - center;
        float radius = PickCornerRadius(centerToPoint, radii);
        Vector2 cornerToPoint = Vector2.Abs(centerToPoint) - halfSize;
        return QuadSdfImpl(cornerToPoint + new Vector2(radius), radius);
    }

    public static float QuarterEllipseSdf(Vector2 point, Vector2 radii)
    {
        Vector2 circle = point / radii;
        return (circle.Length() - 1f) * (radii.X + radii.Y) * -0.5f;
    }

    private static float Fmod(float a, float b) => a - (b * MathF.Truncate(a / b));

    private static float DashAlpha(float t, float period, float length, float dashVelocity)
    {
        float halfPeriod = period / 2f;
        float halfLength = length / 2f;
        float centered = Fmod(t + halfPeriod - halfLength, period) - halfPeriod;
        float signedDistance = MathF.Abs(centered) - halfLength;
        return Saturate(AntialiasThreshold - (signedDistance / dashVelocity));
    }

    private static float CornerDashVelocity(float dv1, float dv2) => dv1 == 0f ? dv2 : dv2 == 0f ? dv1 : MathF.Min(dv1, dv2);

    /// <summary>Straight-alpha "over" in float, as the shader's <c>over()</c>.</summary>
    public static ColorF Over(ColorF below, ColorF above)
    {
        float alpha = above.A + (below.A * (1f - above.A));
        if (alpha == 0f)
        {
            return default;
        }
        float k = below.A * (1f - above.A);
        return new(((above.R * above.A) + (below.R * k)) / alpha, ((above.G * above.A) + (below.G * k)) / alpha, ((above.B * above.A) + (below.B * k)) / alpha, alpha);
    }

    // ---- Backgrounds -----------------------------------------------------------------------

    /// <summary>
    /// A background's colors converted once per primitive. For port-only stop-table gradients, <see cref="Stops"/> is
    /// rented from the shared pool (return it with <see cref="Release"/>) and <see cref="Radial"/> holds a radial
    /// gradient's center and radii in device pixels.
    /// </summary>
    internal readonly record struct PreparedBackground(ColorF Color0, ColorF Color1, ColorF[]? Stops = null, Vector4 Radial = default);

    public static PreparedBackground Prepare(in Background background, in Bounds<ScaledPixels> bounds)
    {
        if (background.Gradient is { } gradient)
        {
            ReadOnlySpan<LinearColorStop> stops = gradient.Stops;
            ColorF[] colors = System.Buffers.ArrayPool<ColorF>.Shared.Rent(stops.Length);
            float opacity = background.GradientOpacity;
            for (int i = 0; i < stops.Length; i++)
            {
                ColorF c = ColorF.From(stops[i].Color);
                c = c with { A = c.A * opacity };
                colors[i] = background.ColorSpace == ColorSpace.Oklab ? LinearToOklab(SrgbToLinear(c)) : c;
            }
            Vector4 radial = default;
            if (background.Tag == BackgroundTag.ConicGradient)
            {
                // Port-only conic gradients: the center in device pixels.
                Bounds<ScaledPixels> area = gradient.Tile is { } tile ? tile.Resolve(bounds, background.DeviceScale) : bounds;
                radial = new Vector4(area.Origin.X.Value + (gradient.CenterX * area.Size.Width.Value), area.Origin.Y.Value + (gradient.CenterY * area.Size.Height.Value), 0, 0);
            }
            else if (background.Tag == BackgroundTag.RadialGradient)
            {
                // A tiled gradient's geometry is its first tile's.
                Bounds<ScaledPixels> area = gradient.Tile is { } tile ? tile.Resolve(bounds, background.DeviceScale) : bounds;
                float w = area.Size.Width.Value, h = area.Size.Height.Value;
                float cx = gradient.CenterX * w, cy = gradient.CenterY * h;
                (float rx, float ry) = gradient.Radii(w, h, cx, cy);
                radial = new Vector4(area.Origin.X.Value + cx, area.Origin.Y.Value + cy, rx, ry);
            }
            return new(colors[0], colors[stops.Length - 1], colors, radial);
        }
        if (background.Tag == BackgroundTag.LinearGradient)
        {
            ColorF c0 = ColorF.From(background.Colors[0].Color);
            ColorF c1 = ColorF.From(background.Colors[1].Color);
            if (background.ColorSpace == ColorSpace.Oklab)
            {
                c0 = LinearToOklab(SrgbToLinear(c0));
                c1 = LinearToOklab(SrgbToLinear(c1));
            }
            return new(c0, c1);
        }
        return new(ColorF.From(background.SolidColor), default);
    }

    /// <summary>Returns a prepared background's rented stop colors.</summary>
    public static void Release(in PreparedBackground prepared)
    {
        if (prepared.Stops is { } stops)
        {
            System.Buffers.ArrayPool<ColorF>.Shared.Return(stops);
        }
    }

    /// <summary>
    /// Port-only: the color of a stop table at <paramref name="progress"/> along the gradient: the end colors beyond
    /// the first and last stops, premultiplied interpolation between stops, and a hard switch between stops at the
    /// same position (CSS).
    /// </summary>
    public static ColorF StopTableColor(ReadOnlySpan<LinearColorStop> stops, ReadOnlySpan<ColorF> colors, float progress)
    {
        if (progress <= stops[0].Percentage)
        {
            return colors[0];
        }
        int last = stops.Length - 1;
        if (progress >= stops[last].Percentage)
        {
            return colors[last];
        }
        int i = 1;
        while (i < last && progress >= stops[i].Percentage)
        {
            i++;
        }
        float start = stops[i - 1].Percentage, end = stops[i].Percentage;
        float t = end > start ? (progress - start) / (end - start) : 1f;
        return ColorF.LerpPremultiplied(colors[i - 1], colors[i], t);
    }

    /// <summary>A point's progress along a linear gradient's line (0 at its start, 1 at its end), as GPUI computes it.</summary>
    private static float LinearProgress(float angle, in Bounds<ScaledPixels> bounds, Vector2 position) => LinearProgress(angle, bounds, position, out _);

    private static float LinearProgress(float angle, in Bounds<ScaledPixels> bounds, Vector2 position, out float extent)
    {
        float radians = ((angle % 360f) - 90f) * (MathF.PI / 180f);
        var direction = new Vector2(MathF.Cos(radians), MathF.Sin(radians));
        var size = new Vector2(bounds.Size.Width.Value, bounds.Size.Height.Value);
        extent = Vector2.Dot(Vector2.Abs(direction), size);
        if (extent <= 0f)
        {
            return 0f;
        }
        Vector2 center = new Vector2(bounds.Origin.X.Value, bounds.Origin.Y.Value) + (size * 0.5f);
        return 0.5f + (Vector2.Dot(position - center, direction) / extent);
    }

    private static ColorF Dithered(ColorF color, ColorSpace space, Vector2 position)
    {
        if (space == ColorSpace.Oklab)
        {
            color = LinearToSrgb(OklabToLinear(color));
        }
        float dither = DitherOffset(position);
        return color with { R = color.R + (dither / 255f), G = color.G + (dither / 255f), B = color.B + (dither / 255f), A = color.A + (dither * 1.5f / 255f) };
    }

    public static ColorF BackgroundColor(in PreparedBackground prepared, in Background background, in Bounds<ScaledPixels> bounds, Vector2 position)
    {
        ColorF color = prepared.Color0;
        if (background.Gradient is { } gradient && prepared.Stops is { } stopColors)
        {
            float progress, length;
            // Port-only tiles: the gradient is evaluated in the tile, at the point's position within its tile.
            float x = position.X, y = position.Y;
            if (!gradient.MapToTile(bounds, background.DeviceScale, ref x, ref y, out Bounds<ScaledPixels> area))
            {
                return default;
            }
            var local = new Vector2(x, y);
            if (background.Tag == BackgroundTag.ConicGradient)
            {
                progress = Background.ConicProgress(local.X, local.Y, prepared.Radial.X, prepared.Radial.Y, background.GradientAngleOrPatternHeight);
                length = 1;
            }
            else if (background.Tag == BackgroundTag.RadialGradient)
            {
                Vector4 r = prepared.Radial;
                progress = ((local - new Vector2(r.X, r.Y)) / new Vector2(r.Z, r.W)).Length();
                length = r.Z;
            }
            else
            {
                progress = LinearProgress(background.GradientAngleOrPatternHeight, area, local, out length);
            }
            progress = gradient.StopProgress(progress, length, background.DeviceScale);
            return Dithered(StopTableColor(gradient.Stops, stopColors, progress), background.ColorSpace, position);
        }
        switch (background.Tag)
        {
            case BackgroundTag.Solid:
            case BackgroundTag.RadialGradient:
            case BackgroundTag.ConicGradient:
                return color;
            case BackgroundTag.LinearGradient:
            {
                float radians = ((background.GradientAngleOrPatternHeight % 360f) - 90f) * (MathF.PI / 180f);
                var direction = new Vector2(MathF.Cos(radians), MathF.Sin(radians));
                var size = new Vector2(bounds.Size.Width.Value, bounds.Size.Height.Value);
                float extent = Vector2.Dot(Vector2.Abs(direction), size);
                float t = 0f;
                if (extent > 0f)
                {
                    Vector2 center = new Vector2(bounds.Origin.X.Value, bounds.Origin.Y.Value) + (size * 0.5f);
                    float progress = 0.5f + (Vector2.Dot(position - center, direction) / extent);
                    float start = background.Colors[0].Percentage;
                    float end = background.Colors[1].Percentage;
                    t = end > start ? Saturate((progress - start) / (end - start)) : (progress >= start ? 1f : 0f);
                }
                color = ColorF.Lerp(prepared.Color0, prepared.Color1, t);
                return Dithered(color, background.ColorSpace, position);
            }
            case BackgroundTag.PatternSlash:
            {
                float encoded = background.GradientAngleOrPatternHeight;
                float patternWidth = encoded / 65535f / 255f;
                float patternInterval = encoded % 65535f / 255f;
                float patternHeight = patternWidth + patternInterval;
                float angle = MathF.PI / 4f;
                var stripe = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                float period = patternHeight * MathF.Sin(angle);
                float threshold = period * (patternWidth / patternHeight) / 2f;
                float pattern = Vector2.Dot(position - new Vector2(bounds.Origin.X.Value, bounds.Origin.Y.Value), stripe) % period;
                float distance = MathF.Min(pattern, period - pattern) - threshold;
                return color with { A = color.A * Saturate(0.5f - distance) };
            }
            case BackgroundTag.Checkerboard:
            {
                float cell = background.GradientAngleOrPatternHeight;
                float xi = MathF.Floor((position.X - bounds.Origin.X.Value) / cell);
                float yi = MathF.Floor((position.Y - bounds.Origin.Y.Value) / cell);
                return color with { A = color.A * Saturate((xi + yi) % 2f) };
            }
        }
        return color;
    }

    private static float DitherOffset(Vector2 position)
    {
        uint cx = (uint)position.X & 3u;
        uint cy = (uint)position.Y & 3u;
        uint z = cx ^ cy;
        uint threshold = ((z & 1u) << 3) | ((cy & 1u) << 2) | (z & 2u) | ((cy & 2u) >> 1);
        return ((threshold + 0.5f) * (1f / 8f)) - 1f;
    }

    private static float SrgbToLinear(float a) => a < 0.04045f ? a / 12.92f : MathF.Pow((a + 0.055f) / 1.055f, 2.4f);

    private static float LinearToSrgb(float a) => a < 0.0031308f ? a * 12.92f : (1.055f * MathF.Pow(a, 1f / 2.4f)) - 0.055f;

    private static ColorF SrgbToLinear(ColorF c) => new(SrgbToLinear(c.R), SrgbToLinear(c.G), SrgbToLinear(c.B), c.A);

    private static ColorF LinearToSrgb(ColorF c) => new(LinearToSrgb(c.R), LinearToSrgb(c.G), LinearToSrgb(c.B), c.A);

    private static ColorF LinearToOklab(ColorF c)
    {
        float l = MathF.Cbrt((0.4122214708f * c.R) + (0.5363325363f * c.G) + (0.0514459929f * c.B));
        float m = MathF.Cbrt((0.2119034982f * c.R) + (0.6806995451f * c.G) + (0.1073969566f * c.B));
        float s = MathF.Cbrt((0.0883024619f * c.R) + (0.2817188376f * c.G) + (0.6299787005f * c.B));
        return new(
            (0.2104542553f * l) + (0.7936177850f * m) - (0.0040720468f * s),
            (1.9779984951f * l) - (2.4285922050f * m) + (0.4505937099f * s),
            (0.0259040371f * l) + (0.7827717662f * m) - (0.8086757660f * s),
            c.A);
    }

    private static ColorF OklabToLinear(ColorF c)
    {
        float l = c.R + (0.3963377774f * c.G) + (0.2158037573f * c.B);
        float m = c.R - (0.1055613458f * c.G) - (0.0638541728f * c.B);
        float s = c.R - (0.0894841775f * c.G) - (1.2914855480f * c.B);
        l = l * l * l;
        m = m * m * m;
        s = s * s * s;
        return new(
            (4.0767416621f * l) - (3.3077115913f * m) + (0.2309699292f * s),
            (-1.2684380046f * l) + (2.6097574011f * m) - (0.3413193965f * s),
            (-0.0041960863f * l) - (0.7034186147f * m) + (1.7076147010f * s),
            c.A);
    }

    // ---- Quads -----------------------------------------------------------------------------

    /// <summary>Port-only: a quad's per-side border colors, converted once per quad.</summary>
    internal readonly record struct SideColors(ColorF Top, ColorF Right, ColorF Bottom, ColorF Left)
    {
        public static SideColors? From(Edges<Hsla>? colors) => colors is { } c
            ? new SideColors(ColorF.From(c.Top), ColorF.From(c.Right), ColorF.From(c.Bottom), ColorF.From(c.Left))
            : null;
    }

    /// <summary>
    /// Port-only: the border color at a point of a quad with per-side colors. In each quadrant the horizontal side
    /// (top/bottom) and the vertical side (left/right) meet on the line from the outer corner to the inner corner
    /// (Chromium's border side split), antialiased across one pixel.
    /// </summary>
    public static ColorF SideBorderColor(in SideColors sides, in Edges<ScaledPixels> widths, Vector2 centerToPoint, Vector2 halfSize)
    {
        bool left = centerToPoint.X < 0, top = centerToPoint.Y < 0;
        ColorF horizontal = top ? sides.Top : sides.Bottom;
        ColorF vertical = left ? sides.Left : sides.Right;
        float bx = left ? widths.Left.Value : widths.Right.Value;
        float by = top ? widths.Top.Value : widths.Bottom.Value;
        Vector2 fromEdges = halfSize - Vector2.Abs(centerToPoint);
        float length = MathF.Sqrt((bx * bx) + (by * by));
        float t = length == 0f ? 0.5f : Saturate(0.5f + (((fromEdges.X * by) - (fromEdges.Y * bx)) / length));
        return ColorF.LerpPremultiplied(vertical, horizontal, t);
    }

    /// <summary>
    /// Shades a quad at <paramref name="position"/>: returns the color and its coverage. <paramref name="sides"/>, when
    /// set, holds the port-only per-side border colors.
    /// </summary>
    public static (ColorF Color, float Coverage) Quad(in Quad quad, in PreparedBackground prepared, ColorF borderColorIn, in SideColors? sides, Vector2 position)
    {
        ColorF background = BackgroundColor(prepared, quad.Background, quad.Bounds, position);
        Corners<ScaledPixels> radii = quad.CornerRadii;
        Edges<ScaledPixels> widths = quad.BorderWidths;
        bool unrounded = radii.TopLeft.Value == 0 && radii.TopRight.Value == 0 && radii.BottomRight.Value == 0 && radii.BottomLeft.Value == 0;

        var size = new Vector2(quad.Bounds.Size.Width.Value, quad.Bounds.Size.Height.Value);
        Vector2 halfSize = size / 2f;
        Vector2 point = position - new Vector2(quad.Bounds.Origin.X.Value, quad.Bounds.Origin.Y.Value);
        Vector2 centerToPoint = point - halfSize;
        float cornerRadius = PickCornerRadius(centerToPoint, radii);
        var border = new Vector2(
            centerToPoint.X < 0 ? widths.Left.Value : widths.Right.Value,
            centerToPoint.Y < 0 ? widths.Top.Value : widths.Bottom.Value);
        var reducedBorder = new Vector2(border.X == 0 ? -AntialiasThreshold : border.X, border.Y == 0 ? -AntialiasThreshold : border.Y);
        Vector2 cornerToPoint = Vector2.Abs(centerToPoint) - halfSize;
        Vector2 cornerCenterToPoint = cornerToPoint + new Vector2(cornerRadius);
        bool nearRoundedCorner = cornerCenterToPoint.X >= 0 && cornerCenterToPoint.Y >= 0;
        Vector2 straightInner = cornerToPoint + reducedBorder;
        bool beyondInnerStraight = straightInner.X > 0 || straightInner.Y > 0;
        bool withinInnerStraight = straightInner.X < -AntialiasThreshold && straightInner.Y < -AntialiasThreshold;
        // GPUI's fast path covers pixels whose centers are inside fully, so edges antialias outward only; a rotated quad
        // (port-only) antialiases both ways instead.
        if (withinInnerStraight && !nearRoundedCorner && quad.Transform.IsIdentity)
        {
            return (background, 1f);
        }

        float outerSdf = QuadSdfImpl(cornerCenterToPoint, cornerRadius);
        float innerSdf;
        if (cornerCenterToPoint.X <= 0 || cornerCenterToPoint.Y <= 0)
        {
            innerSdf = -MathF.Max(straightInner.X, straightInner.Y);
        }
        else if (beyondInnerStraight)
        {
            innerSdf = -1f;
        }
        else if (reducedBorder.X == reducedBorder.Y)
        {
            innerSdf = -(outerSdf + reducedBorder.X);
        }
        else
        {
            Vector2 ellipseRadii = Vector2.Max(Vector2.Zero, new Vector2(cornerRadius) - reducedBorder);
            innerSdf = QuarterEllipseSdf(cornerCenterToPoint, ellipseRadii);
        }

        float borderSdf = MathF.Max(innerSdf, outerSdf);
        ColorF color = background;
        if (borderSdf < AntialiasThreshold)
        {
            ColorF borderColor = sides is { } sideColors ? SideBorderColor(sideColors, widths, centerToPoint, halfSize) : borderColorIn;
            if (quad.BorderStyle == BorderStyle.Dashed)
            {
                borderColor = borderColor with { A = borderColor.A * DashedAlpha(quad, unrounded, point, size, centerToPoint, cornerCenterToPoint, cornerRadius, nearRoundedCorner) };
            }
            borderColor = borderColor with { A = borderColor.A * Saturate(AntialiasThreshold - innerSdf) };
            color = Over(background, borderColor);
        }
        return (color, Saturate(AntialiasThreshold - outerSdf));
    }

    private static float DashedAlpha(in Quad quad, bool unrounded, Vector2 point, Vector2 size, Vector2 centerToPoint, Vector2 cornerCenterToPoint, float cornerRadius, bool nearRoundedCorner)
    {
        Edges<ScaledPixels> w = quad.BorderWidths;
        Corners<ScaledPixels> r = quad.CornerRadii;
        const float dashLengthPerWidth = 2f;
        const float dashGapPerWidth = 1f;
        const float dashPeriodPerWidth = dashLengthPerWidth + dashGapPerWidth;
        const float dvNumerator = 1f / dashPeriodPerWidth;
        float t;
        float maxT;
        float dashVelocity;
        if (unrounded)
        {
            bool isHorizontal = cornerCenterToPoint.X < cornerCenterToPoint.Y;
            float borderWidth = isHorizontal ? MathF.Max(w.Bottom.Value, w.Top.Value) : MathF.Max(w.Right.Value, w.Left.Value);
            dashVelocity = dvNumerator / borderWidth;
            t = (isHorizontal ? point.X : point.Y) * dashVelocity;
            maxT = (isHorizontal ? size.X : size.Y) * dashVelocity;
        }
        else
        {
            float rTr = r.TopRight.Value, rBr = r.BottomRight.Value, rBl = r.BottomLeft.Value, rTl = r.TopLeft.Value;
            float dvT = w.Top.Value <= 0 ? 0 : dvNumerator / w.Top.Value;
            float dvR = w.Right.Value <= 0 ? 0 : dvNumerator / w.Right.Value;
            float dvB = w.Bottom.Value <= 0 ? 0 : dvNumerator / w.Bottom.Value;
            float dvL = w.Left.Value <= 0 ? 0 : dvNumerator / w.Left.Value;
            float sT = (size.X - rTl - rTr) * dvT;
            float sR = (size.Y - rTr - rBr) * dvR;
            float sB = (size.X - rBr - rBl) * dvB;
            float sL = (size.Y - rBl - rTl) * dvL;
            float cvTr = CornerDashVelocity(dvT, dvR), cvBr = CornerDashVelocity(dvB, dvR), cvBl = CornerDashVelocity(dvB, dvL), cvTl = CornerDashVelocity(dvT, dvL);
            float cTr = rTr * (MathF.PI / 2f) * cvTr, cBr = rBr * (MathF.PI / 2f) * cvBr, cBl = rBl * (MathF.PI / 2f) * cvBl, cTl = rTl * (MathF.PI / 2f) * cvTl;
            float uptoTr = sT, uptoR = uptoTr + cTr, uptoBr = uptoR + sR, uptoB = uptoBr + cBr, uptoBl = uptoB + sB, uptoL = uptoBl + cBl, uptoTl = uptoL + sL;
            maxT = uptoTl + cTl;
            if (nearRoundedCorner)
            {
                float cornerT = MathF.Atan2(cornerCenterToPoint.Y, cornerCenterToPoint.X) * cornerRadius;
                if (centerToPoint.X >= 0)
                {
                    if (centerToPoint.Y < 0) { dashVelocity = cvTr; t = uptoR - (cornerT * dashVelocity); }
                    else { dashVelocity = cvBr; t = uptoBr + (cornerT * dashVelocity); }
                }
                else
                {
                    if (centerToPoint.Y >= 0) { dashVelocity = cvBl; t = uptoL - (cornerT * dashVelocity); }
                    else { dashVelocity = cvTl; t = uptoTl + (cornerT * dashVelocity); }
                }
            }
            else
            {
                bool isHorizontal = cornerCenterToPoint.X < cornerCenterToPoint.Y;
                if (isHorizontal)
                {
                    if (centerToPoint.Y < 0) { dashVelocity = dvT; t = (point.X - rTl) * dashVelocity; }
                    else { dashVelocity = dvB; t = uptoBl - ((point.X - rBl) * dashVelocity); }
                }
                else
                {
                    if (centerToPoint.X < 0) { dashVelocity = dvL; t = uptoTl - ((point.Y - rTl) * dashVelocity); }
                    else { dashVelocity = dvR; t = uptoR + ((point.Y - rTr) * dashVelocity); }
                }
            }
        }
        const float dashLength = dashLengthPerWidth / dashPeriodPerWidth;
        if (unrounded)
        {
            maxT -= dashLength;
        }
        if (maxT >= 1f)
        {
            float dashCount = MathF.Floor(maxT);
            return DashAlpha(t, maxT / dashCount, dashLength, dashVelocity);
        }
        if (unrounded)
        {
            float gap = maxT - dashLength;
            if (gap > 0)
            {
                return DashAlpha(t, dashLength + gap, dashLength, dashVelocity);
            }
        }
        return 1f;
    }

    // ---- Shadows ---------------------------------------------------------------------------

    private static float Erf7(float input)
    {
        float x = Math.Clamp(input, -10f, 10f) * (2f / MathF.Sqrt(MathF.PI));
        float xx = x * x;
        float y = x + ((0.24295f + ((0.03395f + (0.0104f * xx)) * xx)) * (x * xx));
        return y / MathF.Sqrt(1f + (y * y));
    }

    internal readonly record struct BlurredRect(Vector4 Shape, Vector4 R1, Vector4 Exponent, Vector4 Scale);

    public static BlurredRect PrepareBlurredRoundedRect(Vector2 size, in Corners<ScaledPixels> radiiIn, float sigma)
    {
        float s = MathF.Max(sigma * MathF.Sqrt(2f), 1e-6f);
        float sInv = 1f / s;
        float minEdge = MathF.Min(size.X, size.Y);
        float rMax = 0.5f * minEdge;
        var radii = new Vector4(radiiIn.TopLeft.Value, radiiIn.TopRight.Value, radiiIn.BottomRight.Value, radiiIn.BottomLeft.Value);
        Vector4 r0 = Vector4.Min(Vector4.SquareRoot((radii * radii) + new Vector4(1.15f * 1.15f * s * s)), new Vector4(rMax));
        Vector4 r1 = Vector4.Min(Vector4.SquareRoot((radii * radii) + new Vector4(4f * s * s)), new Vector4(rMax));
        Vector2 halfExtent = 0.5f * sInv * size;
        float delta = 1.25f * s * (MathF.Exp(-halfExtent.X * halfExtent.X) - MathF.Exp(-halfExtent.Y * halfExtent.Y));
        var adjusted = new Vector2(size.X + MathF.Min(delta, 0f), size.Y - MathF.Max(delta, 0f));
        Vector4 peak = sInv * 0.5f * (new Vector4(MathF.Max(adjusted.X, adjusted.Y)) - (0.5f * radii));
        return new BlurredRect(
            new Vector4(0.5f * adjusted.X, 0.5f * adjusted.Y, sInv, minEdge),
            r1,
            2f * r1 / r0,
            0.5f * new Vector4(Erf7(peak.X), Erf7(peak.Y), Erf7(peak.Z), Erf7(peak.W)));
    }

    private static float PickCorner(Vector2 centerToPoint, Vector4 v) =>
        centerToPoint.X < 0 ? (centerToPoint.Y < 0 ? v.X : v.W) : (centerToPoint.Y < 0 ? v.Y : v.Z);

    public static float BlurredRoundedRect(Vector2 centerToPoint, in BlurredRect prepared)
    {
        float r1 = PickCorner(centerToPoint, prepared.R1);
        float exponent = PickCorner(centerToPoint, prepared.Exponent);
        float scale = PickCorner(centerToPoint, prepared.Scale);
        float sInv = prepared.Shape.Z;
        float minEdge = prepared.Shape.W;
        Vector2 p0 = Vector2.Abs(centerToPoint) - (new Vector2(prepared.Shape.X, prepared.Shape.Y) - new Vector2(r1));
        Vector2 p1 = Vector2.Max(p0, Vector2.Zero);
        float dPos = p1.X > 0 && p1.Y > 0
            ? MathF.Pow(MathF.Pow(p1.X, exponent) + MathF.Pow(p1.Y, exponent), 1f / exponent)
            : p1.X + p1.Y;
        float dNeg = MathF.Min(MathF.Max(p0.X, p0.Y), 0f);
        float d = dPos + dNeg - r1;
        return scale * (Erf7(sInv * (minEdge + d)) - Erf7(sInv * d));
    }
}
