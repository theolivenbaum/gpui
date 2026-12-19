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
    private Dictionary<LineKey, LineLayout> _currentFrame = [];
    private Dictionary<LineKey, LineLayout> _previousFrame = [];
    private Dictionary<TextKey, (TextRun[] Runs, WrappedLine[] Lines)> _currentText = [];
    private Dictionary<TextKey, (TextRun[] Runs, WrappedLine[] Lines)> _previousText = [];

    // The keys put into the current frame's caches, in order (GPUI's `LineLayoutIndex`), so a
    // cached view that reuses last frame's output can carry its layouts into this frame.
    private List<LineKey> _currentLineKeys = [];
    private List<LineKey> _previousLineKeys = [];
    private List<TextKey> _currentTextKeys = [];
    private List<TextKey> _previousTextKeys = [];
    private ulong _generation;

    public IPlatformTextSystem Platform { get; } = platform;

    public void AddFonts(IEnumerable<ReadOnlyMemory<byte>> fonts)
    {
        Platform.AddFonts(fonts);
        _fontIds.Clear();
    }

    public FontId ResolveFont(Font font)
    {
        if (!_fontIds.TryGetValue(font, out FontId id))
        {
            id = Platform.FontId(font);
            _fontIds.Add(font, id);
        }
        return id;
    }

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
    /// The glyph's raster bounds, cached: computing them decodes the outline, and every painted
    /// glyph needs them every frame (Rust caches them in the window's glyph cache).
    /// </summary>
    public Bounds<DevicePixels> GlyphRasterBounds(in RenderGlyphParams glyph)
    {
        if (!_rasterBounds.TryGetValue(glyph, out Bounds<DevicePixels> bounds))
        {
            bounds = Platform.GlyphRasterBounds(glyph);
            _rasterBounds.Add(glyph, bounds);
        }
        return bounds;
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
        if (_currentFrame.TryGetValue(key, out LineLayout? layout))
        {
            return layout;
        }
        if (_previousFrame.Remove(key, out layout))
        {
            _currentFrame.Add(key, layout);
            _currentLineKeys.Add(key);
            return layout;
        }
        layout = Platform.LayoutLine(text, fontSize, runs);
        _currentFrame.Add(key, layout);
        _currentLineKeys.Add(key);
        return layout;
    }

    /// <summary>Called once per frame: layouts not used during the last frame are dropped.</summary>
    public void FinishFrame()
    {
        (_previousFrame, _currentFrame) = (_currentFrame, _previousFrame);
        _currentFrame.Clear();
        (_previousText, _currentText) = (_currentText, _previousText);
        _currentText.Clear();
        (_previousLineKeys, _currentLineKeys) = (_currentLineKeys, _previousLineKeys);
        _currentLineKeys.Clear();
        (_previousTextKeys, _currentTextKeys) = (_currentTextKeys, _previousTextKeys);
        _currentTextKeys.Clear();
        _generation++;
    }

    /// <summary>The position in this frame's layout caches (GPUI's <c>layout_index</c>).</summary>
    public LineLayoutIndex LayoutIndex() => new(_generation, _currentLineKeys.Count, _currentTextKeys.Count);

    /// <summary>
    /// Keeps the layouts used between <paramref name="start"/> and <paramref name="end"/> of the
    /// previous frame cached for this one, because the output that used them was reused
    /// (GPUI's <c>reuse_layouts</c>). Ranges from older frames are ignored.
    /// </summary>
    public void ReuseLayouts(LineLayoutIndex start, LineLayoutIndex end)
    {
        if (start.Generation + 1 != _generation || end.Generation != start.Generation)
        {
            return;
        }
        // Every key is listed again (even one already carried over), so the positions of
        // ranges nested in this one move by the same offset. Layouts only ever help: a range
        // that doesn't line up (another window drew in between) just reuses less.
        for (int i = Math.Max(start.Lines, 0); i < end.Lines && i < _previousLineKeys.Count; i++)
        {
            LineKey key = _previousLineKeys[i];
            if (_previousFrame.Remove(key, out LineLayout? layout))
            {
                _currentFrame.Add(key, layout);
            }
            _currentLineKeys.Add(key);
        }
        for (int i = Math.Max(start.Texts, 0); i < end.Texts && i < _previousTextKeys.Count; i++)
        {
            TextKey key = _previousTextKeys[i];
            if (_previousText.Remove(key, out var text))
            {
                _currentText[key] = text;
            }
            _currentTextKeys.Add(key);
        }
    }

    private static ulong HashRuns(ReadOnlySpan<FontRun> runs)
    {
        FxHasher hasher = default;
        foreach (FontRun run in runs)
        {
            hasher.Add(run.Length);
            hasher.Add(run.FontId.Value);
        }
        return hasher.Finish();
    }

    /// <summary>A position in the text system's per-frame layout caches.</summary>
    public readonly record struct LineLayoutIndex(ulong Generation, int Lines, int Texts);

    private readonly record struct LineKey(string Text, Pixels FontSize, ulong RunsHash);

    private readonly record struct TextKey(string Text, Pixels FontSize, int RunsHash, Pixels? WrapWidth, int? LineClamp);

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
    /// <paramref name="wrapWidth"/> is set, wrapped at word boundaries.
    /// </summary>
    public WrappedLine[] ShapeText(string text, Pixels fontSize, ReadOnlySpan<TextRun> runs, Pixels? wrapWidth, int? lineClamp = null)
    {
        // Layout measures text at several widths per frame and every frame rebuilds its elements,
        // so shaped paragraphs are cached for this and the previous frame.
        var key = new TextKey(text, fontSize, HashTextRuns(runs), wrapWidth, lineClamp);
        if (_currentText.TryGetValue(key, out var hit) && runs.SequenceEqual(hit.Runs))
        {
            return hit.Lines;
        }
        if (_previousText.Remove(key, out hit) && runs.SequenceEqual(hit.Runs))
        {
            _currentText[key] = hit;
            _currentTextKeys.Add(key);
            return hit.Lines;
        }
        WrappedLine[] lines = ShapeTextUncached(text, fontSize, runs, wrapWidth, lineClamp);
        if (!_currentText.ContainsKey(key))
        {
            _currentTextKeys.Add(key);
        }
        _currentText[key] = (runs.ToArray(), lines);
        return lines;
    }

    private WrappedLine[] ShapeTextUncached(string text, Pixels fontSize, ReadOnlySpan<TextRun> runs, Pixels? wrapWidth, int? lineClamp)
    {
        var lines = new List<WrappedLine>();
        int lineStart = 0;
        var fontRuns = new List<FontRun>(runs.Length);
        var decorationRuns = new List<DecorationRun>(runs.Length);
        while (lineStart <= text.Length)
        {
            int newline = text.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? text.Length : newline;
            string lineText = text[lineStart..lineEnd];
            SliceRuns(runs, lineStart, lineEnd, fontRuns, decorationRuns);
            LineLayout layout = LayoutLine(lineText, fontSize, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fontRuns));
            int[] wraps = wrapWidth is { } width ? ComputeWraps(lineText, layout, width) : [];
            lines.Add(new WrappedLine(lineText, layout, wraps, [.. decorationRuns]));
            if (lineClamp is { } clamp && lines.Sum(l => l.WrapCount + 1) >= clamp)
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
        SliceRuns(runs, 0, text.Length, fontRuns, decorationRuns);
        LineLayout layout = LayoutLine(text, fontSize, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fontRuns));
        return new ShapedLine(text, layout, [.. decorationRuns]);
    }

    private void SliceRuns(ReadOnlySpan<TextRun> runs, int start, int end, List<FontRun> fontRuns, List<DecorationRun> decorationRuns)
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
            FontId fontId = ResolveFont(run.Font);
            if (fontRuns.Count > 0 && fontRuns[^1].FontId == fontId)
            {
                fontRuns[^1] = fontRuns[^1] with { Length = fontRuns[^1].Length + (e - s) };
            }
            else
            {
                fontRuns.Add(new FontRun(e - s, fontId));
            }
            decorationRuns.Add(new DecorationRun(e - s, run.Color, run.BackgroundColor, run.Underline, run.Strikethrough));
        }
        if (fontRuns.Count == 0)
        {
            fontRuns.Add(new FontRun(end - start, ResolveFont(TextStyle.Default.Font)));
        }
    }

    /// <summary>
    /// Greedy word wrap in logical order: returns UTF-16 indices where new visual lines start.
    /// Each cluster's width is the advance its glyphs have in the shaped line, so the result does
    /// not depend on the visual order of mixed-direction text; the rows are re-ordered for display
    /// by <see cref="WrappedLine.Rows"/>. Trailing whitespace may hang past the edge.
    /// </summary>
    internal static int[] ComputeWraps(string text, LineLayout layout, Pixels width)
    {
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
            bool isSpace = char.IsWhiteSpace(text[i]);
            if (i > lineStart && !isSpace && char.IsWhiteSpace(text[i - 1]))
            {
                lastBreak = i;
            }
            if (!isSpace && i > lineStart && lineWidth + advance > width.Value)
            {
                int wrap = lastBreak > lineStart ? lastBreak : i;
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
            lineWidth += advance;
        }
        return [.. wraps];
    }
}

/// <summary>Decoration (color, background, underline) for a span of a shaped line.</summary>
public readonly record struct DecorationRun(int Length, Hsla Color, Hsla? BackgroundColor, UnderlineStyle? Underline, StrikethroughStyle? Strikethrough);
