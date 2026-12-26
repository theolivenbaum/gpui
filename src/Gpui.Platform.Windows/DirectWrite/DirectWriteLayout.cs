using System.Runtime.InteropServices;

namespace Gpui.Platform.Windows.DirectWrite;

/// <summary>A glyph's offset from its nominal position, as DirectWrite reports it (<c>DWRITE_GLYPH_OFFSET</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DWriteGlyphOffset(float advanceOffset, float ascenderOffset)
{
    public float AdvanceOffset = advanceOffset;
    public float AscenderOffset = ascenderOffset;
}

/// <summary>A range of code points a font maps (<c>DWRITE_UNICODE_RANGE</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DWriteUnicodeRange(uint first, uint last)
{
    public uint First = first;
    public uint Last = last;
}

/// <summary>
/// The pure part of the DirectWrite text system: turning the glyph runs <c>IDWriteTextLayout::Draw</c> reports into a
/// <see cref="LineLayout"/>, and the small tables and conversions the COM calls need. None of it calls Windows, so it is
/// tested on every OS.
/// </summary>
internal static class DirectWriteLayout
{
    /// <summary>
    /// Writes, for each glyph, the UTF-16 offset (relative to the run) of the cluster it belongs to (Rust's
    /// <c>glyph_utf16_start_indices</c>). Unlike walking the cluster map forwards, this also handles right-to-left
    /// runs, where cluster glyph indices descend. A glyph that starts no cluster belongs to the preceding glyph's.
    /// </summary>
    public static void GlyphClusterStarts(ReadOnlySpan<ushort> clusterMap, Span<int> starts)
    {
        starts.Fill(int.MaxValue);
        for (int i = 0; i < clusterMap.Length; i++)
        {
            int glyph = clusterMap[i];
            if ((uint)glyph < (uint)starts.Length && i < starts[glyph])
            {
                starts[glyph] = i;
            }
        }
        int previous = 0;
        for (int g = 0; g < starts.Length; g++)
        {
            if (starts[g] == int.MaxValue)
            {
                starts[g] = previous;
            }
            else
            {
                previous = starts[g];
            }
        }
    }

    /// <summary>Sorts <paramref name="ranges"/> and merges the ones that overlap or touch (Rust's <c>merge_unicode_ranges</c>).</summary>
    public static int MergeUnicodeRanges(Span<DWriteUnicodeRange> ranges)
    {
        if (ranges.IsEmpty)
        {
            return 0;
        }
        ranges.Sort(static (a, b) => a.First.CompareTo(b.First));
        int count = 1;
        for (int i = 1; i < ranges.Length; i++)
        {
            ref DWriteUnicodeRange last = ref ranges[count - 1];
            DWriteUnicodeRange range = ranges[i];
            if (range.First <= (last.Last == uint.MaxValue ? uint.MaxValue : last.Last + 1))
            {
                last.Last = Math.Max(last.Last, range.Last);
            }
            else
            {
                ranges[count++] = range;
            }
        }
        return count;
    }

    /// <summary>
    /// Features that apply unless a font's features turn them off. A layout given an <c>IDWriteTypography</c> applies
    /// only the features it lists, besides the ones DirectWrite always applies, so these are listed explicitly: they
    /// match the features CoreText and HarfBuzz apply to every script.
    /// </summary>
    public static ReadOnlySpan<string> DefaultFeatures => s_defaultFeatures;

    private static readonly string[] s_defaultFeatures = ["liga", "clig", "calt", "kern", "curs", "abvm", "blwm"];

    /// <summary>A <c>DWRITE_FONT_FEATURE_TAG</c>: the tag's four characters, first one in the low byte.</summary>
    public static uint FeatureTag(string tag)
    {
        if (tag.Length != 4)
        {
            throw new ArgumentException($"Feature tag '{tag}' is not four characters.", nameof(tag));
        }
        return (byte)tag[0] | ((uint)(byte)tag[1] << 8) | ((uint)(byte)tag[2] << 16) | ((uint)(byte)tag[3] << 24);
    }

    /// <summary>
    /// The <c>DWRITE_FONT_FEATURE</c>s for a font's features (Rust's <c>apply_font_features</c>): the requested
    /// features in order, then the <see cref="DefaultFeatures"/> they don't mention, turned on.
    /// </summary>
    public static (uint Tag, uint Value)[] Features(FontFeatures features)
    {
        var result = new List<(uint, uint)>(features.Settings.Count + s_defaultFeatures.Length);
        foreach ((string tag, uint value) in features.Settings)
        {
            result.Add((FeatureTag(tag), value));
        }
        foreach (string tag in s_defaultFeatures)
        {
            bool mentioned = false;
            foreach ((string requested, _) in features.Settings)
            {
                mentioned |= requested == tag;
            }
            if (!mentioned)
            {
                result.Add((FeatureTag(tag), 1));
            }
        }
        return [.. result];
    }

    /// <summary>
    /// Splits a line after each line separator (DirectWrite honors mandatory breaks even without wrapping), so that each
    /// segment is laid out on its own and no text moves to a new baseline. Each segment is (start, length).
    /// </summary>
    public static void SplitAtLineSeparators(ReadOnlySpan<char> text, List<(int Start, int Length)> segments)
    {
        segments.Clear();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (NativeTextSupport.IsLineSeparator(text[i]))
            {
                segments.Add((start, i + 1 - start));
                start = i + 1;
            }
        }
        if (start < text.Length || segments.Count == 0)
        {
            segments.Add((start, text.Length - start));
        }
    }

    /// <summary>The font runs covering [<paramref name="start"/>, start + length) of a line, clipped to it.</summary>
    public static void SliceRuns(ReadOnlySpan<FontRun> runs, int start, int length, List<FontRun> result)
    {
        result.Clear();
        int offset = 0;
        int end = start + length;
        foreach (FontRun run in runs)
        {
            int runStart = offset, runEnd = offset + run.Length;
            offset = runEnd;
            int clippedStart = Math.Max(runStart, start), clippedEnd = Math.Min(runEnd, end);
            if (clippedEnd > clippedStart)
            {
                result.Add(run with { Length = clippedEnd - clippedStart });
            }
        }
    }

    /// <summary>
    /// Appends a segment's layout to a line's (Rust's separator loop in <c>layout_line</c>): glyphs move right by the
    /// line's width so far, their indices by the segment's start, and a run continues the line's last one when both
    /// have the same font and bidi level.
    /// </summary>
    public static void AppendSegment(List<ShapedRun> runs, ref float width, LineLayout segment, int textOffset)
    {
        foreach (ShapedRun run in segment.Runs)
        {
            var glyphs = new ShapedGlyph[run.Glyphs.Length];
            for (int i = 0; i < glyphs.Length; i++)
            {
                ShapedGlyph g = run.Glyphs[i];
                glyphs[i] = g with { Position = new Point<Pixels>(new Pixels(g.Position.X.Value + width), g.Position.Y), Index = g.Index + textOffset };
            }
            if (runs.Count > 0 && runs[^1].FontId == run.FontId && runs[^1].BidiLevel == run.BidiLevel)
            {
                ShapedRun last = runs[^1];
                runs[^1] = new ShapedRun(last.FontId, [.. last.Glyphs, .. glyphs], last.Direction, last.BidiLevel);
            }
            else
            {
                runs.Add(new ShapedRun(run.FontId, glyphs, run.Direction, run.BidiLevel));
            }
        }
        width += segment.Width.Value;
    }

    /// <summary>A layout with no glyphs, for text DirectWrite couldn't lay out (Rust's <c>glyphless_layout</c>).</summary>
    public static LineLayout Glyphless(ReadOnlySpan<char> text, Pixels fontSize) =>
        new() { FontSize = fontSize, Length = text.Length, ParagraphDirection = NativeTextSupport.ParagraphDirection(text) };

    /// <summary>The size DirectWrite lays every other font run out at, so it doesn't merge them and ligate across them.</summary>
    public static float LigatureBreakingSize(float fontSize) => MathF.BitIncrement(fontSize);

    /// <summary>
    /// Expands a ClearType 3×1 alpha texture (R, G, B coverage per pixel) in place into the port's subpixel tiles:
    /// B, G, R and an unused 0 per pixel. The first <c>pixels × 3</c> bytes hold the texture.
    /// </summary>
    public static void ExpandClearType(Span<byte> bytes, int pixels)
    {
        for (int i = pixels - 1; i >= 0; i--)
        {
            byte r = bytes[i * 3], g = bytes[(i * 3) + 1], b = bytes[(i * 3) + 2];
            bytes[i * 4] = b;
            bytes[(i * 4) + 1] = g;
            bytes[(i * 4) + 2] = r;
            bytes[(i * 4) + 3] = 0;
        }
    }

    /// <summary>
    /// DirectWrite's gamma correction ratios for a gamma (Rust's <c>get_gamma_correction_ratios</c>, shared with the
    /// D3D11 renderer's shaders).
    /// </summary>
    public static (float R0, float R1, float R2, float R3) GammaCorrectionRatios(float gamma)
    {
        ReadOnlySpan<float> table =
        [
            0.0000f, 0.0000f, 0.0000f, 0.0000f, // gamma = 1.0
            0.0166f, -0.0807f, 0.2227f, -0.0751f, // 1.1
            0.0350f, -0.1760f, 0.4325f, -0.1370f, // 1.2
            0.0543f, -0.2821f, 0.6302f, -0.1876f, // 1.3
            0.0739f, -0.3963f, 0.8167f, -0.2287f, // 1.4
            0.0933f, -0.5161f, 0.9926f, -0.2616f, // 1.5
            0.1121f, -0.6395f, 1.1588f, -0.2877f, // 1.6
            0.1300f, -0.7649f, 1.3159f, -0.3080f, // 1.7
            0.1469f, -0.8911f, 1.4644f, -0.3234f, // 1.8
            0.1627f, -1.0170f, 1.6051f, -0.3347f, // 1.9
            0.1773f, -1.1420f, 1.7385f, -0.3426f, // 2.0
            0.1908f, -1.2652f, 1.8650f, -0.3476f, // 2.1
            0.2031f, -1.3864f, 1.9851f, -0.3501f, // 2.2
        ];
        const float Norm13 = (float)(0x10000 / (255.0 * 255.0) * 4.0);
        const float Norm24 = (float)(0x100 / 255.0 * 4.0);
        int index = Math.Clamp((int)MathF.Round(gamma * 10f, MidpointRounding.AwayFromZero), 10, 22) - 10;
        ReadOnlySpan<float> r = table.Slice(index * 4, 4);
        return (r[0] / 4f * Norm13, r[1] / 4f * Norm24, r[2] / 4f * Norm13, r[3] / 4f * Norm24);
    }
}

/// <summary>The system's text contrast and gamma, which color glyph layers are blended with (Rust's <c>FontRenderingParams</c>).</summary>
internal readonly record struct DirectWriteRenderingParams(float Gamma, float GrayscaleEnhancedContrast)
{
    /// <summary>DirectWrite's defaults (gamma 1.8, grayscale contrast 1.0), for when the system's can't be read.</summary>
    public static DirectWriteRenderingParams Default => new(1.8f, 1f);
}

/// <summary>
/// Accumulates the glyph runs <c>IDWriteTextLayout::Draw</c> reports for one line (Rust's <c>RendererContext</c> and
/// <c>DrawGlyphRun</c>) and orders them visually. Reused across lines; not thread-safe.
/// </summary>
internal sealed class DirectWriteRunCollector
{
    private readonly List<ShapedRun> _runs = [];
    private readonly List<(float Left, int Source)> _order = [];
    private int[] _starts = new int[64];
    private bool _inVisualOrder = true;

    /// <summary>The right edge of the rightmost run.</summary>
    public float Width { get; private set; }

    public void Reset()
    {
        _runs.Clear();
        _order.Clear();
        _inVisualOrder = true;
        Width = 0;
    }

    /// <summary>
    /// Adds one glyph run. <paramref name="baselineOriginX"/> is the run's origin: its left edge at even bidi levels;
    /// at odd levels its right edge, from which glyphs (in logical order) extend leftwards. Each glyph's index is the
    /// UTF-16 offset of its cluster in the line: <paramref name="textPosition"/> plus its start in
    /// <paramref name="clusterMap"/>.
    /// </summary>
    public void AddGlyphRun(FontId font, float baselineOriginX, uint bidiLevel, ReadOnlySpan<ushort> glyphIds, ReadOnlySpan<float> advances,
        ReadOnlySpan<DWriteGlyphOffset> offsets, ReadOnlySpan<ushort> clusterMap, int textPosition, FontFaceInfo faceInfo)
    {
        int count = glyphIds.Length;
        if (count == 0)
        {
            return;
        }
        if (_starts.Length < count)
        {
            _starts = new int[Math.Max(count, _starts.Length * 2)];
        }
        Span<int> starts = _starts.AsSpan(0, count);
        DirectWriteLayout.GlyphClusterStarts(clusterMap, starts);
        bool rtl = (bidiLevel & 1) != 0;
        var glyphs = new ShapedGlyph[count];
        float advance = 0;
        for (int i = 0; i < count; i++)
        {
            float glyphAdvance = i < advances.Length ? advances[i] : 0;
            DWriteGlyphOffset offset = i < offsets.Length ? offsets[i] : default;
            float x = rtl ? baselineOriginX - advance - glyphAdvance - offset.AdvanceOffset : baselineOriginX + advance + offset.AdvanceOffset;
            advance += glyphAdvance;
            var id = new GlyphId(glyphIds[i]);
            glyphs[i] = new ShapedGlyph(id, new Point<Pixels>(new Pixels(x), new Pixels(-offset.AscenderOffset)), textPosition + starts[i], faceInfo.IsColorGlyph(id));
        }
        if (rtl)
        {
            // Logical order runs right to left: reverse it, then sort by x for glyphs that offsets move past their
            // neighbors. Glyphs at one x keep the reversed order, as HarfBuzz.Net lays them out (Rust sorts the logical
            // order stably, which keeps a mark after its base; either draws the same).
            Array.Reverse(glyphs);
            var keys = new (float X, int Order)[count];
            for (int i = 0; i < count; i++)
            {
                keys[i] = (glyphs[i].Position.X.Value, i);
            }
            Array.Sort(keys, glyphs);
        }
        float left = rtl ? baselineOriginX - advance : baselineOriginX;
        float right = rtl ? baselineOriginX : baselineOriginX + advance;
        Width = MathF.Max(Width, right);
        var direction = rtl ? TextDirection.RightToLeft : TextDirection.LeftToRight;
        if (_order.Count > 0 && _order[^1].Left > left)
        {
            _inVisualOrder = false;
        }
        _order.Add((left, _runs.Count));
        _runs.Add(new ShapedRun(font, glyphs, direction, (byte)Math.Min(bidiLevel, 125)));
    }

    /// <summary>The runs in visual order: a style boundary can split a right-to-left span into callbacks delivered rightmost first.</summary>
    public ShapedRun[] Finish()
    {
        if (_inVisualOrder)
        {
            return [.. _runs];
        }
        _order.Sort(static (a, b) => a.Left != b.Left ? a.Left.CompareTo(b.Left) : a.Source.CompareTo(b.Source));
        var result = new ShapedRun[_runs.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = _runs[_order[i].Source];
        }
        return result;
    }
}

/// <summary>
/// Composites the solid-color layers of a COLR glyph into a premultiplied BGRA tile, blending each layer's coverage as
/// the D3D11 renderer blends text (Rust's <c>ColorGlyphBitmap</c>). Rust ends with straight alpha for its atlas; the
/// port's atlases hold premultiplied BGRA, so <see cref="ToPremultipliedBgra"/> skips the division.
/// </summary>
internal sealed class ColorGlyphBitmap
{
    private readonly int _width, _height;
    private readonly float[] _blue, _green, _red, _alpha;

    public ColorGlyphBitmap(int width, int height)
    {
        _width = Math.Max(width, 0);
        _height = Math.Max(height, 0);
        int length = _width * _height;
        _blue = new float[length];
        _green = new float[length];
        _red = new float[length];
        _alpha = new float[length];
    }

    /// <summary>Blends a layer of <paramref name="color"/> (straight RGBA) with <paramref name="coverage"/> covering the given rectangle.</summary>
    public void Composite((float R, float G, float B, float A) color, int left0, int top0, int width, int height, ReadOnlySpan<byte> coverage,
        DirectWriteRenderingParams rendering)
    {
        (float r0, float r1, float r2, float r3) = DirectWriteLayout.GammaCorrectionRatios(rendering.Gamma);
        float brightness = ColorBrightness(color.R, color.G, color.B);
        float contrast = LightOnDarkContrast(rendering.GrayscaleEnhancedContrast, brightness);
        int left = Math.Clamp(left0, 0, _width);
        int right = Math.Clamp(left0 + width, left, _width);
        int top = Math.Clamp(top0, 0, _height);
        int bottom = Math.Clamp(top0 + height, top, _height);
        int length = right - left;
        int skipped = left - left0;
        for (int y = top; y < bottom; y++)
        {
            int coverageStart = ((y - top0) * width) + skipped;
            int pixelStart = (y * _width) + left;
            if (coverageStart + length > coverage.Length)
            {
                return;
            }
            for (int i = 0; i < length; i++)
            {
                float corrected = ApplyAlphaCorrection(EnhanceContrast(coverage[coverageStart + i] / 255f, contrast), brightness, r0, r1, r2, r3);
                float alpha = Math.Clamp(corrected * color.A, 0f, 1f);
                float remaining = 1f - alpha;
                int p = pixelStart + i;
                _blue[p] = (color.B * alpha) + (_blue[p] * remaining);
                _green[p] = (color.G * alpha) + (_green[p] * remaining);
                _red[p] = (color.R * alpha) + (_red[p] * remaining);
                _alpha[p] = alpha + (_alpha[p] * remaining);
            }
        }
    }

    public byte[] ToPremultipliedBgra()
    {
        byte[] bytes = new byte[_alpha.Length * 4];
        for (int i = 0; i < _alpha.Length; i++)
        {
            bytes[i * 4] = ToUnorm8(_blue[i]);
            bytes[(i * 4) + 1] = ToUnorm8(_green[i]);
            bytes[(i * 4) + 2] = ToUnorm8(_red[i]);
            bytes[(i * 4) + 3] = ToUnorm8(_alpha[i]);
        }
        return bytes;
    }

    private static byte ToUnorm8(float value) => (byte)((Math.Clamp(value, 0f, 1f) * 255f) + 0.5f);

    // These mirror the functions of the same names in the D3D11 renderer's shaders.hlsl.
    internal static float ColorBrightness(float r, float g, float b) => (r * 0.30f) + (g * 0.59f) + (b * 0.11f);

    internal static float LightOnDarkContrast(float enhancedContrast, float brightness) => enhancedContrast * Math.Clamp(4f * (0.75f - brightness), 0f, 1f);

    internal static float EnhanceContrast(float alpha, float contrast) => alpha * (contrast + 1f) / ((alpha * contrast) + 1f);

    internal static float ApplyAlphaCorrection(float alpha, float brightness, float r0, float r1, float r2, float r3)
    {
        float brightnessAdjustment = (r0 * brightness) + r1;
        float correction = (brightnessAdjustment * alpha) + ((r2 * brightness) + r3);
        return alpha + (alpha * (1f - alpha) * correction);
    }
}
