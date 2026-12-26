using Gpui.Util.Collections;

namespace Gpui;

/// <summary>
/// The app-wide text system: caches font ids, metrics and shaped lines on top of the platform
/// implementation. Shaped lines are cached for the current and previous frame.
/// </summary>
public sealed class TextSystem(IPlatformTextSystem platform)
{
    /// <summary>Horizontal subpixel positions glyphs are rasterized at.</summary>
    public const int SubpixelVariantsX = 4;

    /// <summary>Vertical subpixel positions glyphs are rasterized at.</summary>
    public const int SubpixelVariantsY = 1;

    private readonly Dictionary<Font, FontId> _fontIds = [];
    private readonly Dictionary<FontId, FontMetrics> _metrics = [];
    private readonly Dictionary<RenderGlyphParams, Bounds<DevicePixels>> _rasterBounds = [];
    // Line and paragraph layouts of this and the previous frame. Each window has its own (GPUI's
    // per-window `WindowTextSystem`), active while it draws; text shaped outside a draw uses the app's.
    private readonly LayoutCache _appCache = new();
    private LayoutCache? _windowCache;

    private LayoutCache Cache => _windowCache ?? _appCache;


    public IPlatformTextSystem Platform { get; } = platform;

    public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts)
    {
        Platform.AddFonts(fonts);
        _fontIds.Clear();
        FontGeneration++;
    }

    /// <summary>Counts font additions: text measured before one may measure differently after it (Rust's <c>font_generation</c>).</summary>
    public ulong FontGeneration { get; private set; }

    public FontId ResolveFont(Font font)
    {
        if (!_fontIds.TryGetValue(font, out FontId id))
        {
            id = Platform.FontId(font);
            _fontIds.Add(font, id);
        }
        return id;
    }

    /// <summary>
    /// The face for <paramref name="font"/> at <paramref name="fontSize"/>: port-only <see cref="FontOpticalSizing.Auto"/>
    /// fonts get <c>opsz</c> = the font size (<see cref="Font.OpticalSize"/>); other fonts are <see cref="ResolveFont(Font)"/>.
    /// </summary>
    public FontId ResolveFont(Font font, Pixels fontSize) => font.OpticalSizing switch
    {
        FontOpticalSizing.None => ResolveFont(font),
        FontOpticalSizing.Auto => ResolveFont(font with { OpticalSize = fontSize.Value }),
    };

    public FontMetrics Metrics(FontId fontId)
    {
        if (!_metrics.TryGetValue(fontId, out FontMetrics metrics))
        {
            metrics = Platform.FontMetrics(fontId);
            _metrics.Add(fontId, metrics);
        }
        return metrics;
    }

    /// <summary>
    /// Port-only: a font's vertical metrics as Chromium uses them on Linux (Blink's <c>FontMetrics</c>): ascent and descent
    /// rounded to whole pixels (the font's typo metrics when it sets USE_TYPO_METRICS, else hhea, like Skia), and the line
    /// spacing of CSS <c>line-height: normal</c>, their sum plus the rounded line gap. In CSS (logical) pixels, as Chromium
    /// lays out at any device scale factor.
    /// </summary>
    public CssFontMetrics CssFontMetrics(FontId fontId, Pixels fontSize)
    {
        FontMetrics m = Metrics(fontId);
        float size = fontSize.Value;
        float ascent = MathF.Floor((size * m.Ascent / m.UnitsPerEm) + 0.5f);
        float descent = MathF.Floor((size * -m.Descent / m.UnitsPerEm) + 0.5f);
        float lineGap = MathF.Floor((size * m.LineGap / m.UnitsPerEm) + 0.5f);
        return new CssFontMetrics(new Pixels(ascent), new Pixels(descent), new Pixels(lineGap), new Pixels(ascent + descent + lineGap));
    }

    /// <summary>
    /// Port-only: the baseline's offset from the top of a line box of <paramref name="lineHeight"/> (a multiple of 1/64
    /// px) holding text of <paramref name="metrics"/>, as Blink's <c>CalculateLeadingSpace</c>: the half-leading above the
    /// text, <c>(lineHeight - (ascent + descent)) / 2</c> in layout units, floored to a whole pixel (plus 1/1024 px, so the
    /// painted glyphs round halves up as Skia does).
    /// </summary>
    internal static Pixels CssBaselineOffset(Pixels lineHeight, CssFontMetrics metrics)
    {
        int lineHeight64 = (int)MathF.Round(lineHeight.Value * 64);
        int ascent = (int)metrics.Ascent.Value;
        int descent = (int)metrics.Descent.Value;
        int halfLeading64 = (lineHeight64 - ((ascent + descent) * 64)) / 2;
        int halfLeading = (int)MathF.Floor(halfLeading64 / 64f);
        // Skia rounds glyph positions half up; GPUI rounds halves toward zero. A baseline at a half pixel (after a
        // 17.5 px line) goes down a pixel in Chromium, so it is nudged by much less than a layout unit.
        return new Pixels(halfLeading + ascent + BaselineHalfUpNudge);
    }

    /// <summary>
    /// Port-only: a CSS line height in Chromium's layout units (1/64 px): a multiple of the font size (its own layout
    /// units) truncated, an absolute length rounded.
    /// </summary>
    internal static Pixels CssLineHeight(DefiniteLength lineHeight, Pixels fontSize, Pixels remSize)
    {
        int raw;
        if (lineHeight.Kind == DefiniteLengthKind.Fraction)
        {
            float fontSizeUnits = MathF.Round(fontSize.Value * 64) / 64;
            raw = (int)(fontSizeUnits * (lineHeight.FractionValue * 100f) / 100f * 64);
        }
        else
        {
            raw = (int)MathF.Round(lineHeight.ToPixels(fontSize, remSize).Value * 64);
        }
        return new Pixels(raw / 64f);
    }

    /// <summary>1/1024 px: rounds a baseline at a half pixel up without moving any other layout unit.</summary>
    private const float BaselineHalfUpNudge = 1f / 1024;

    /// <summary>
    /// The glyph's raster bounds, cached: computing them decodes the outline, and every painted
    /// glyph needs them every frame (Rust caches them in the window's glyph cache).
    /// </summary>
    public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph)
    {
        if (!_rasterBounds.TryGetValue(glyph, out Bounds<DevicePixels> bounds))
        {
            if (glyph.BlurRadius > 0)
            {
                Bounds<DevicePixels> sharp = GlyphRasterBounds(glyph with { BlurRadius = 0 });
                int pad = BlurPadding(glyph.BlurRadius);
                bounds = sharp.Size.Width.Value <= 0 || sharp.Size.Height.Value <= 0 ? sharp
                    : new Bounds<DevicePixels>(new(sharp.Origin.X.Value - pad, sharp.Origin.Y.Value - pad), new(sharp.Size.Width.Value + (2 * pad), sharp.Size.Height.Value + (2 * pad)));
            }
            else
            {
                bounds = Platform.GlyphRasterBounds(glyph);
            }
            _rasterBounds.Add(glyph, bounds);
        }
        return bounds;
    }

    /// <summary>The margin a blurred glyph mask needs: three standard deviations (σ = radius / 2), rounded up.</summary>
    private static int BlurPadding(byte blurRadius) => (int)MathF.Ceiling(blurRadius * 1.5f);

    /// <summary>
    /// Rasterizes a glyph into its <see cref="GlyphRasterBounds"/>. Port-only: a glyph with a
    /// <see cref="RenderGlyphParams.BlurRadius"/> (text shadows) is rasterized sharp, then blurred with a separable
    /// Gaussian of σ = radius / 2 (CSS's shadow blur).
    /// </summary>
    public RasterizedTile? RasterizeGlyph(in RenderGlyphParams glyph)
    {
        if (glyph.BlurRadius == 0 || glyph.IsEmoji || glyph.SubpixelRendering)
        {
            return Platform.RasterizeGlyph(glyph, GlyphRasterBounds(glyph));
        }
        RenderGlyphParams sharpGlyph = glyph with { BlurRadius = 0 };
        Bounds<DevicePixels> sharpBounds = GlyphRasterBounds(sharpGlyph);
        if (Platform.RasterizeGlyph(sharpGlyph, sharpBounds) is not { } sharp)
        {
            return null;
        }
        int pad = BlurPadding(glyph.BlurRadius);
        int sw = sharpBounds.Size.Width.Value, sh = sharpBounds.Size.Height.Value;
        int w = sw + (2 * pad), h = sh + (2 * pad);
        float[] plane = new float[w * h];
        for (int y = 0; y < sh; y++)
        {
            for (int x = 0; x < sw; x++)
            {
                plane[((y + pad) * w) + x + pad] = sharp.Bytes[(y * sw) + x] / 255f;
            }
        }
        GaussianBlur(plane, w, h, glyph.BlurRadius / 2f);
        byte[] bytes = new byte[w * h];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)Math.Clamp((int)((plane[i] * 255f) + 0.5f), 0, 255);
        }
        return new RasterizedTile(new Size<DevicePixels>(w, h), bytes);
    }

    /// <summary>A separable Gaussian blur of a coverage plane in place (rasterization time only, not per frame).</summary>
    internal static void GaussianBlur(float[] plane, int width, int height, float sigma)
    {
        int radius = (int)MathF.Ceiling(sigma * 3f);
        if (radius <= 0)
        {
            return;
        }
        float[] kernel = new float[(2 * radius) + 1];
        float sum = 0;
        for (int i = -radius; i <= radius; i++)
        {
            kernel[i + radius] = MathF.Exp(-(i * i) / (2f * sigma * sigma));
            sum += kernel[i + radius];
        }
        for (int i = 0; i < kernel.Length; i++)
        {
            kernel[i] /= sum;
        }
        float[] line = new float[Math.Max(width, height)];
        for (int y = 0; y < height; y++)
        {
            Span<float> row = plane.AsSpan(y * width, width);
            row.CopyTo(line);
            for (int x = 0; x < width; x++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = x + k;
                    if ((uint)sx < (uint)width)
                    {
                        acc += line[sx] * kernel[k + radius];
                    }
                }
                row[x] = acc;
            }
        }
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                line[y] = plane[(y * width) + x];
            }
            for (int y = 0; y < height; y++)
            {
                float acc = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sy = y + k;
                    if ((uint)sy < (uint)height)
                    {
                        acc += line[sy] * kernel[k + radius];
                    }
                }
                plane[(y * width) + x] = acc;
            }
        }
    }

    public Pixels Ascent(FontId fontId, Pixels fontSize) => Metrics(fontId).AscentFor(fontSize);

    public Pixels Descent(FontId fontId, Pixels fontSize) => Metrics(fontId).DescentFor(fontSize);

    /// <summary>The y offset that vertically centers the font's ascent+descent in a line box.</summary>
    public Pixels BaselineOffset(FontId fontId, Pixels fontSize, Pixels lineHeight)
    {
        Pixels ascent = Ascent(fontId, fontSize);
        Pixels descent = Descent(fontId, fontSize);
        Pixels padding = (lineHeight - ascent - descent) / 2f;
        return padding + ascent;
    }

    public Pixels AdvanceWidth(FontId fontId, Pixels fontSize, int codepoint)
    {
        GlyphId? glyph = Platform.GlyphForChar(fontId, codepoint);
        if (glyph is null)
        {
            return Pixels.Zero;
        }
        FontMetrics metrics = Metrics(fontId);
        return fontSize * (Platform.Advance(fontId, glyph.Value).Width.Value / metrics.UnitsPerEm);
    }

    /// <summary>Shapes a line, reusing the cached layout from this or the previous frame.</summary>
    public LineLayout LayoutLine(string text, Pixels fontSize, ReadOnlySpan<FontRun> runs)
    {
        var key = new LineKey(text, fontSize, HashRuns(runs));
        LayoutCache cache = Cache;
        if (cache.CurrentFrame.TryGetValue(key, out LineLayout? layout))
        {
            return layout;
        }
        if (cache.PreviousFrame.Remove(key, out layout))
        {
            cache.CurrentFrame.Add(key, layout);
            cache.CurrentLineKeys.Add(key);
            return layout;
        }
        layout = text.Contains('\t') ? LayoutLineWithTabs(text, fontSize, runs) : Platform.LayoutLine(text, fontSize, runs);
        if (HasLetterSpacing(runs))
        {
            layout = ApplyLetterSpacing(layout, runs);
        }
        cache.CurrentFrame.Add(key, layout);
        cache.CurrentLineKeys.Add(key);
        return layout;
    }

    /// <summary>The number of spaces between tab stops (the tab width GPUI passes to cosmic-text).</summary>
    public const int TabWidth = 4;

    /// <summary>
    /// Shapes tabs as spaces and widens each to the next tab stop, every <see cref="TabWidth"/>
    /// space advances from the line's start, as cosmic-text (GPUI's Linux shaper) does.
    /// </summary>
    private LineLayout LayoutLineWithTabs(string text, Pixels fontSize, ReadOnlySpan<FontRun> runs)
    {
        LineLayout spaced = Platform.LayoutLine(text.Replace('\t', ' '), fontSize, runs);
        var runsOut = new ShapedRun[spaced.Runs.Length];
        float shift = 0;
        for (int r = 0; r < spaced.Runs.Length; r++)
        {
            ShapedRun run = spaced.Runs[r];
            var glyphs = new ShapedGlyph[run.Glyphs.Length];
            for (int g = 0; g < glyphs.Length; g++)
            {
                ShapedGlyph glyph = run.Glyphs[g];
                float x = glyph.Position.X.Value + shift;
                glyphs[g] = glyph with { Position = glyph.Position with { X = new Pixels(x) } };
                if (glyph.Index < text.Length && text[glyph.Index] == '\t')
                {
                    float advance = NextGlyphX(spaced, r, g) - glyph.Position.X.Value;
                    float tabAdvance = TabWidth * advance;
                    if (tabAdvance > 0)
                    {
                        float stop = (MathF.Floor(x / tabAdvance) + 1) * tabAdvance;
                        shift += stop - x - advance;
                    }
                }
            }
            runsOut[r] = new ShapedRun(run.FontId, glyphs, run.Direction, run.BidiLevel);
        }
        return new LineLayout
        {
            FontSize = spaced.FontSize,
            Width = new Pixels(spaced.Width.Value + shift),
            Ascent = spaced.Ascent,
            Descent = spaced.Descent,
            Runs = runsOut,
            Length = spaced.Length,
            Start = spaced.Start,
            ParagraphDirection = spaced.ParagraphDirection,
        };
    }

    private static bool HasLetterSpacing(ReadOnlySpan<FontRun> runs)
    {
        foreach (FontRun run in runs)
        {
            if (run.LetterSpacing != Pixels.Zero)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Port-only CSS <c>letter-spacing</c>: every cluster is followed by its run's spacing (the last one too, as
    /// Chromium does), so glyphs after it move right in visual order and the line widens.
    /// </summary>
    private static LineLayout ApplyLetterSpacing(LineLayout layout, ReadOnlySpan<FontRun> runs)
    {
        int lineStart = layout.Start;
        var runsOut = new ShapedRun[layout.Runs.Length];
        float shift = 0;
        for (int r = 0; r < layout.Runs.Length; r++)
        {
            ShapedRun run = layout.Runs[r];
            var glyphs = new ShapedGlyph[run.Glyphs.Length];
            for (int g = 0; g < glyphs.Length; g++)
            {
                ShapedGlyph glyph = run.Glyphs[g];
                glyphs[g] = glyph with { Position = glyph.Position with { X = new Pixels(glyph.Position.X.Value + shift) } };
                bool clusterEnds = g + 1 >= run.Glyphs.Length || run.Glyphs[g + 1].Index != glyph.Index;
                if (clusterEnds)
                {
                    shift += SpacingAt(runs, glyph.Index - lineStart).Value;
                }
            }
            runsOut[r] = new ShapedRun(run.FontId, glyphs, run.Direction, run.BidiLevel);
        }
        return new LineLayout
        {
            FontSize = layout.FontSize,
            Width = new Pixels(layout.Width.Value + shift),
            Ascent = layout.Ascent,
            Descent = layout.Descent,
            Runs = runsOut,
            Length = layout.Length,
            Start = layout.Start,
            ParagraphDirection = layout.ParagraphDirection,
        };
    }

    private static Pixels SpacingAt(ReadOnlySpan<FontRun> runs, int index)
    {
        int offset = 0;
        foreach (FontRun run in runs)
        {
            offset += run.Length;
            if (index < offset)
            {
                return run.LetterSpacing;
            }
        }
        return runs.IsEmpty ? Pixels.Zero : runs[^1].LetterSpacing;
    }

    private static float NextGlyphX(LineLayout layout, int run, int glyph)
    {
        if (glyph + 1 < layout.Runs[run].Glyphs.Length)
        {
            return layout.Runs[run].Glyphs[glyph + 1].Position.X.Value;
        }
        for (int r = run + 1; r < layout.Runs.Length; r++)
        {
            if (layout.Runs[r].Glyphs.Length > 0)
            {
                return layout.Runs[r].Glyphs[0].Position.X.Value;
            }
        }
        return layout.Width.Value;
    }

    /// <summary>Called once per frame: layouts not used during the last frame are dropped.</summary>
    public void FinishFrame()
    {
        Cache.FinishFrame();
        if (_windowCache is not null)
        {
            // Text shaped outside draws ages with the frames of whichever windows draw.
            _appCache.FinishFrame();
        }
    }

    /// <summary>The position in this frame's layout caches (GPUI's <c>layout_index</c>).</summary>
    public LineLayoutIndex LayoutIndex() => Cache.LayoutIndex();

    /// <summary>
    /// Keeps the layouts used between <paramref name="start"/> and <paramref name="end"/> of the
    /// previous frame cached for this one, because the output that used them was reused
    /// (GPUI's <c>reuse_layouts</c>). Ranges from older frames are ignored.
    /// </summary>
    public void ReuseLayouts(LineLayoutIndex start, LineLayoutIndex end) => Cache.ReuseLayouts(start, end);

    /// <summary>Makes <paramref name="cache"/> the layout cache until <see cref="ExitWindowCache"/> (while a window draws).</summary>
    internal LayoutCache? EnterWindowCache(LayoutCache cache)
    {
        LayoutCache? previous = _windowCache;
        _windowCache = cache;
        return previous;
    }

    internal void ExitWindowCache(LayoutCache? previous) => _windowCache = previous;

    /// <summary>One window's line and paragraph layouts for the current and previous frame.</summary>
    internal sealed class LayoutCache
    {
        public Dictionary<LineKey, LineLayout> CurrentFrame = [];
        public Dictionary<LineKey, LineLayout> PreviousFrame = [];
        public Dictionary<TextKey, (TextRun[] Runs, WrappedLine[] Lines)> CurrentText = [];
        public Dictionary<TextKey, (TextRun[] Runs, WrappedLine[] Lines)> PreviousText = [];

        // The keys put into the current frame's caches, in order (GPUI's `LineLayoutIndex`), so a
        // cached view that reuses last frame's output can carry its layouts into this frame.
        public List<LineKey> CurrentLineKeys = [];
        public List<LineKey> PreviousLineKeys = [];
        public List<TextKey> CurrentTextKeys = [];
        public List<TextKey> PreviousTextKeys = [];
        public ulong Generation;

        public void FinishFrame()
        {
            (PreviousFrame, CurrentFrame) = (CurrentFrame, PreviousFrame);
            CurrentFrame.Clear();
            (PreviousText, CurrentText) = (CurrentText, PreviousText);
            CurrentText.Clear();
            (PreviousLineKeys, CurrentLineKeys) = (CurrentLineKeys, PreviousLineKeys);
            CurrentLineKeys.Clear();
            (PreviousTextKeys, CurrentTextKeys) = (CurrentTextKeys, PreviousTextKeys);
            CurrentTextKeys.Clear();
            Generation++;
        }

        public LineLayoutIndex LayoutIndex() => new(Generation, CurrentLineKeys.Count, CurrentTextKeys.Count);

        public void ReuseLayouts(LineLayoutIndex start, LineLayoutIndex end)
        {
            if (start.Generation + 1 != Generation || end.Generation != start.Generation)
            {
                return;
            }
            // Every key is listed again (even one already carried over), so the positions of
            // ranges nested in this one move by the same offset.
            for (int i = Math.Max(start.Lines, 0); i < end.Lines && i < PreviousLineKeys.Count; i++)
            {
                LineKey key = PreviousLineKeys[i];
                if (PreviousFrame.Remove(key, out LineLayout? layout))
                {
                    CurrentFrame.Add(key, layout);
                }
                CurrentLineKeys.Add(key);
            }
            for (int i = Math.Max(start.Texts, 0); i < end.Texts && i < PreviousTextKeys.Count; i++)
            {
                TextKey key = PreviousTextKeys[i];
                if (PreviousText.Remove(key, out var text))
                {
                    CurrentText[key] = text;
                }
                CurrentTextKeys.Add(key);
            }
        }
    }

    private static ulong HashRuns(ReadOnlySpan<FontRun> runs)
    {
        FxHasher hasher = default;
        foreach (FontRun run in runs)
        {
            hasher.Add(run.Length);
            hasher.Add(run.FontId.Value);
            hasher.Add(run.LetterSpacing.Value);
        }
        return hasher.Finish();
    }

    /// <summary>A position in the text system's per-frame layout caches.</summary>
    public readonly record struct LineLayoutIndex(ulong Generation, int Lines, int Texts);

    internal readonly record struct LineKey(string Text, Pixels FontSize, ulong RunsHash);

    internal readonly record struct TextKey(string Text, Pixels FontSize, int RunsHash, Pixels? WrapWidth, int? LineClamp, OverflowWrap OverflowWrap, SoftHyphens SoftHyphens, LineBreakRules LineBreakRules, TextWidthRounding WidthRounding);

    private static int HashTextRuns(ReadOnlySpan<TextRun> runs)
    {
        var hash = new HashCode();
        foreach (TextRun run in runs)
        {
            hash.Add(run);
        }
        return hash.ToHashCode();
    }

    /// <summary>
    /// Shapes <paramref name="text"/> into lines split at newlines and, when
    /// <paramref name="wrapWidth"/> is set, wrapped at UAX #14 line break opportunities (see <see cref="ComputeWraps"/>).
    /// Port-only <paramref name="overflowWrap"/>: whether a word wider than the line breaks (GPUI) or overflows (CSS's default);
    /// <paramref name="softHyphens"/>: whether rows broken at a soft hyphen show a hyphen (CSS) or not (GPUI);
    /// <paramref name="lineBreakRules"/>: where rows may break (UAX #14, GPUI, or as Chromium); <paramref name="widthRounding"/>:
    /// with <see cref="TextWidthRounding.Fractional"/> widths a row may overflow the wrap width by up to 1/128 px
    /// (see <see cref="ComputeWraps"/>).
    /// </summary>
    public WrappedLine[] ShapeText(string text, Pixels fontSize, ReadOnlySpan<TextRun> runs, Pixels? wrapWidth, int? lineClamp = null,
        OverflowWrap overflowWrap = OverflowWrap.Anywhere, SoftHyphens softHyphens = SoftHyphens.Invisible,
        LineBreakRules lineBreakRules = LineBreakRules.Unicode, TextWidthRounding widthRounding = TextWidthRounding.Snapped)
    {
        // Layout measures text at several widths per frame and every frame rebuilds its elements,
        // so shaped paragraphs are cached for this and the previous frame.
        var key = new TextKey(text, fontSize, HashTextRuns(runs), wrapWidth, lineClamp, overflowWrap, softHyphens, lineBreakRules, widthRounding);
        LayoutCache cache = Cache;
        if (cache.CurrentText.TryGetValue(key, out var hit) && runs.SequenceEqual(hit.Runs))
        {
            return hit.Lines;
        }
        if (cache.PreviousText.Remove(key, out hit) && runs.SequenceEqual(hit.Runs))
        {
            cache.CurrentText[key] = hit;
            cache.CurrentTextKeys.Add(key);
            return hit.Lines;
        }
        WrappedLine[] lines = ShapeTextUncached(text, fontSize, runs, wrapWidth, lineClamp, overflowWrap, softHyphens, lineBreakRules, widthRounding);
        if (!cache.CurrentText.ContainsKey(key))
        {
            cache.CurrentTextKeys.Add(key);
        }
        cache.CurrentText[key] = (runs.ToArray(), lines);
        return lines;
    }

    private const char SoftHyphen = '\u00AD';

    private static bool BreaksAtSoftHyphen(string text, int[] wraps)
    {
        foreach (int wrap in wraps)
        {
            if (wrap > 0 && text[wrap - 1] == SoftHyphen)
            {
                return true;
            }
        }
        return false;
    }

    private WrappedLine[] ShapeTextUncached(string text, Pixels fontSize, ReadOnlySpan<TextRun> runs, Pixels? wrapWidth, int? lineClamp, OverflowWrap overflowWrap, SoftHyphens softHyphens,
        LineBreakRules lineBreakRules, TextWidthRounding widthRounding)
    {
        var lines = new List<WrappedLine>();
        if (lineClamp == 0)
        {
            return [];
        }
        int? remaining = lineClamp;
        int lineStart = 0;
        var fontRuns = new List<FontRun>(runs.Length);
        var decorationRuns = new List<DecorationRun>(runs.Length);
        while (lineStart <= text.Length)
        {
            int newline = text.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? text.Length : newline;
            string lineText = text[lineStart..lineEnd];
            SliceRuns(runs, lineStart, lineEnd, fontSize, fontRuns, decorationRuns);
            LineLayout layout = LayoutLine(lineText, fontSize, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fontRuns));
            int[] wraps = wrapWidth is { } width ? ComputeWraps(lineText, layout, width, overflowWrap, lineBreakRules, widthRounding) : [];
            if (remaining is { } rows && wraps.Length >= rows)
            {
                // Like Rust's `layout_wrapped_line` with a row limit: the last allowed row keeps the
                // rest of the line and overflows horizontally.
                wraps = wraps[..(rows - 1)];
            }
            if (softHyphens == SoftHyphens.ShownAtBreaks && BreaksAtSoftHyphen(lineText, wraps))
            {
                // Port-only: rows broken at a soft hyphen end with a hyphen (CSS `hyphens: manual`). The line is
                // reshaped with those soft hyphens as hyphen-minus (same length, so indices and runs still match).
                char[] shown = lineText.ToCharArray();
                foreach (int wrap in wraps)
                {
                    if (shown[wrap - 1] == SoftHyphen)
                    {
                        shown[wrap - 1] = '-';
                    }
                }
                layout = LayoutLine(new string(shown), fontSize, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fontRuns));
            }
            lines.Add(new WrappedLine(lineText, layout, wraps, [.. decorationRuns]));
            remaining -= wraps.Length + 1;
            if (remaining == 0)
            {
                break;
            }
            if (newline < 0)
            {
                break;
            }
            lineStart = newline + 1;
        }
        return [.. lines];
    }

    /// <summary>Shapes a single line, ignoring newlines and wrapping.</summary>
    public ShapedLine ShapeLine(string text, Pixels fontSize, ReadOnlySpan<TextRun> runs)
    {
        var fontRuns = new List<FontRun>(runs.Length);
        var decorationRuns = new List<DecorationRun>(runs.Length);
        SliceRuns(runs, 0, text.Length, fontSize, fontRuns, decorationRuns);
        LineLayout layout = LayoutLine(text, fontSize, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fontRuns));
        return new ShapedLine(text, layout, [.. decorationRuns]);
    }

    private void SliceRuns(ReadOnlySpan<TextRun> runs, int start, int end, Pixels fontSize, List<FontRun> fontRuns, List<DecorationRun> decorationRuns)
    {
        fontRuns.Clear();
        decorationRuns.Clear();
        int offset = 0;
        foreach (TextRun run in runs)
        {
            int runStart = offset;
            int runEnd = offset + run.Length;
            offset = runEnd;
            int s = Math.Max(runStart, start);
            int e = Math.Min(runEnd, end);
            if (e <= s)
            {
                continue;
            }
            FontId fontId = ResolveFont(run.Font, fontSize);
            if (fontRuns.Count > 0 && fontRuns[^1].FontId == fontId && fontRuns[^1].LetterSpacing == run.LetterSpacing)
            {
                fontRuns[^1] = fontRuns[^1] with { Length = fontRuns[^1].Length + (e - s) };
            }
            else
            {
                fontRuns.Add(new FontRun(e - s, fontId, run.LetterSpacing));
            }
            decorationRuns.Add(new DecorationRun(e - s, run.Color, run.BackgroundColor, run.Underline, run.Strikethrough, run.Shadows is { Length: > 0 } ? run.Shadows : null));
        }
        if (fontRuns.Count == 0)
        {
            fontRuns.Add(new FontRun(end - start, ResolveFont(TextStyle.Default.Font)));
        }
    }

    /// <summary>
    /// Greedy wrap in logical order: returns UTF-16 indices where new visual lines start. Like Rust's
    /// <c>wrap_plan</c>/<c>wrap</c>, a row may end at a UAX #14 line break opportunity (<see cref="Gpui.Text.LineBreaks"/>:
    /// after spaces and hyphens, between ideographs, never before closing punctuation) that starts a cluster, and a
    /// word wider than the line breaks at the last cluster that fits, unless <paramref name="overflowWrap"/> is the
    /// port-only <see cref="OverflowWrap.Normal"/>, which lets it overflow. Each cluster's width is the advance its
    /// glyphs have in the shaped line, so the result does not depend on the visual order of mixed-direction text; the
    /// rows are re-ordered for display by <see cref="WrappedLine.Rows"/>. Trailing whitespace may hang past the edge.
    /// Port-only <paramref name="lineBreakRules"/> <see cref="LineBreakRules.Css"/> takes Chromium's opportunities instead
    /// (<see cref="Gpui.Text.CssLineBreaks"/>). With port-only <see cref="TextWidthRounding.Fractional"/> widths a row fits
    /// when it overflows <paramref name="width"/> by at most half of a 64th of a pixel (Blink's layout unit): such a width enters
    /// layout unrounded, and the float arithmetic of the layout engine (a box's inner width is its outer width less its
    /// padding and borders) can hand the text a width a few ulps under the one it measured, which must not wrap it. Snapped
    /// widths are whole device pixels, so GPUI (and Rust) compare exactly.
    /// </summary>
    internal static int[] ComputeWraps(string text, LineLayout layout, Pixels width, OverflowWrap overflowWrap = OverflowWrap.Anywhere,
        LineBreakRules lineBreakRules = LineBreakRules.Unicode, TextWidthRounding widthRounding = TextWidthRounding.Snapped)
    {
        width += widthRounding switch
        {
            TextWidthRounding.Snapped => Pixels.Zero,
            TextWidthRounding.Fractional => new Pixels(FractionalWrapSlack),
        };
        if (layout.Width <= width || text.Length == 0)
        {
            return [];
        }
        // advances[i] is the advance of the cluster starting at i, or NaN if no cluster starts there.
        using var owner = new Gpui.Util.Pooling.SpanOwner<float>(text.Length);
        Span<float> advances = owner.Span;
        advances.Fill(float.NaN);
        ShapedRun[] runs = layout.Runs;
        for (int r = 0; r < runs.Length; r++)
        {
            ShapedGlyph[] glyphs = runs[r].Glyphs;
            for (int g = 0; g < glyphs.Length; g++)
            {
                int index = glyphs[g].Index;
                if ((uint)index >= (uint)text.Length)
                {
                    continue;
                }
                float next = layout.Width.Value;
                if (g + 1 < glyphs.Length)
                {
                    next = glyphs[g + 1].Position.X.Value;
                }
                else
                {
                    for (int n = r + 1; n < runs.Length; n++)
                    {
                        if (runs[n].Glyphs.Length > 0)
                        {
                            next = runs[n].Glyphs[0].Position.X.Value;
                            break;
                        }
                    }
                }
                float advance = next - glyphs[g].Position.X.Value;
                advances[index] = float.IsNaN(advances[index]) ? advance : advances[index] + advance;
            }
        }

        var wraps = new List<int>();
        using var breaks = new BreakCursor(text, lineBreakRules);
        int nextBreak = breaks.MoveNext() ? breaks.Current : int.MaxValue;
        // Whether a break opportunity (at a cluster start) lies between the previous non-space cluster and this one.
        bool pendingBreak = false;
        int lineStart = 0;
        int lastBreak = -1;
        float lineWidth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            float advance = advances[i];
            if (float.IsNaN(advance))
            {
                continue;
            }
            while (nextBreak <= i)
            {
                // Rust ignores opportunities inside shaped clusters.
                if (nextBreak == i && i > 0)
                {
                    pendingBreak = true;
                }
                nextBreak = breaks.MoveNext() ? breaks.Current : int.MaxValue;
            }
            // White space hangs, except no-break spaces, which glue words together.
            bool isSpace = char.IsWhiteSpace(text[i]) && text[i] is not ('\u00A0' or '\u2007' or '\u202F');
            if (isSpace)
            {
                lineWidth += advance;
                continue;
            }
            if (pendingBreak && i > lineStart)
            {
                lastBreak = i;
            }
            pendingBreak = false;
            if (i > lineStart && lineWidth + advance > width.Value)
            {
                int wrap = lastBreak > lineStart ? lastBreak
                    : overflowWrap switch
                    {
                        OverflowWrap.Anywhere => i,
                        // Port-only: the word overflows; the next break opportunity wraps.
                        OverflowWrap.Normal => -1,
                    };
                if (wrap >= 0)
                {
                    wraps.Add(wrap);
                    lineWidth = 0;
                    for (int k = wrap; k < i; k++)
                    {
                        if (!float.IsNaN(advances[k]))
                        {
                            lineWidth += advances[k];
                        }
                    }
                    lineStart = wrap;
                    lastBreak = -1;
                }
            }
            lineWidth += advance;
        }
        return [.. wraps];
    }

    /// <summary>How far a row of fractional-width text may overflow its wrap width and still fit: half of a 64th of a pixel.</summary>
    private const float FractionalWrapSlack = 1f / 128;

    /// <summary>The break opportunities of either set of rules.</summary>
    private ref struct BreakCursor
    {
        private Gpui.Text.LineBreaks.Enumerator _unicode;
        private readonly byte[]? _css;
        private readonly int _length;
        private int _position;

        public BreakCursor(string text, LineBreakRules rules)
        {
            _length = text.Length;
            switch (rules)
            {
                case LineBreakRules.Unicode:
                    _unicode = Gpui.Text.LineBreaks.Opportunities(text);
                    break;
                case LineBreakRules.Css:
                    _css = System.Buffers.ArrayPool<byte>.Shared.Rent(text.Length + 1);
                    Gpui.Text.CssLineBreaks.Compute(text, _css);
                    break;
            }
        }

        public int Current { get; private set; }

        public bool MoveNext()
        {
            if (_css is null)
            {
                bool more = _unicode.MoveNext();
                Current = _unicode.Current;
                return more;
            }
            while (_position < _length)
            {
                int i = ++_position;
                if (_css[i] != Gpui.Text.CssLineBreaks.NoBreak)
                {
                    Current = i;
                    return true;
                }
            }
            return false;
        }

        public readonly void Dispose()
        {
            if (_css is not null)
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(_css);
            }
        }
    }
}

/// <summary>
/// Port-only: a font's vertical metrics as Chromium rounds them (<see cref="TextSystem.CssFontMetrics"/>), in logical pixels.
/// </summary>
/// <param name="LineSpacing">The line height of CSS <c>line-height: normal</c>.</param>
public readonly record struct CssFontMetrics(Pixels Ascent, Pixels Descent, Pixels LineGap, Pixels LineSpacing);

/// <summary>Decoration (color, background, underline) for a span of a shaped line.</summary>
/// <param name="Shadows">Port-only: the run's CSS text shadows, or null.</param>
public readonly record struct DecorationRun(int Length, Hsla Color, Hsla? BackgroundColor, UnderlineStyle? Underline, StrikethroughStyle? Strikethrough, TextShadow[]? Shadows = null);
