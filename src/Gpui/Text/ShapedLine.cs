namespace Gpui;

/// <summary>A single shaped line with decorations, ready to paint.</summary>
public sealed class ShapedLine(string text, LineLayout layout, DecorationRun[] decorations)
{
    public string Text { get; } = text;

    public LineLayout Layout { get; } = layout;

    public DecorationRun[] Decorations { get; } = decorations;

    public Pixels Width => Layout.Width;

    public int Length => Layout.Length;

    /// <summary>Paints the line with its top-left at <paramref name="origin"/>, centered in <paramref name="lineHeight"/>.</summary>
    /// <remarks>
    /// As Rust's <c>paint_background</c> then <c>paint</c>: run backgrounds (if any) in one layer, then
    /// glyphs and decorations in another, so the line is one bounds-tree entry per pass.
    /// </remarks>
    public void Paint(Point<Pixels> origin, Pixels lineHeight, Window window)
    {
        foreach (TextPaintPass pass in TextPainter.Passes(Decorations))
        {
            window.BeginPaintLayer();
            try
            {
                TextPainter.PaintRange(window, Layout, Decorations, origin, lineHeight, 0, Layout.Length, pass);
            }
            finally
            {
                window.EndPaintLayer();
            }
        }
    }
}

/// <summary>Selects a caret position at a soft wrap (Rust's <c>WrapAffinity</c>).</summary>
public enum WrapAffinity : byte
{
    /// <summary>Place the caret at the end of the preceding row.</summary>
    Upstream,

    /// <summary>Place the caret at the start of the following row.</summary>
    Downstream,
}

/// <summary>
/// A paragraph line (no hard newlines) that may wrap into several visual lines. Wraps are
/// logical offsets; each visual row covers a contiguous logical range and is re-ordered for
/// display on its own (UAX #9 L1–L2), see <see cref="Rows"/>.
/// </summary>
public sealed class WrappedLine(string text, LineLayout layout, int[] wrapIndices, DecorationRun[] decorations)
{
    public string Text { get; } = text;

    public LineLayout Layout { get; } = layout;

    /// <summary>UTF-16 indices where each visual line after the first starts.</summary>
    public int[] WrapIndices { get; } = wrapIndices;

    public DecorationRun[] Decorations { get; } = decorations;

    public int WrapCount => WrapIndices.Length;

    public int Length => Layout.Length;

    private LineLayout[]? _rows;
    private Pixels? _width;

    /// <summary>
    /// The visual rows: one layout per row with glyph x positions starting at 0, covering the
    /// logical range [<see cref="LineLayout.Start"/>, <see cref="LineLayout.Length"/>). An
    /// unwrapped line has the line's own layout as its single row.
    /// </summary>
    public LineLayout[] Rows => _rows ??= BuildRows();

    /// <summary>Width of the widest visual line.</summary>
    public Pixels Width => _width ??= ComputeWidth();

    private Pixels ComputeWidth()
    {
        Pixels max = Pixels.Zero;
        foreach (LineLayout row in Rows)
        {
            max = Pixels.Max(max, row.Width);
        }
        return max;
    }

    /// <summary>
    /// Port-only: the widest visual row without its trailing white space, which hangs in CSS and so doesn't count in a
    /// min-content width (<see cref="TextMinContent.Css"/>).
    /// </summary>
    internal Pixels WidthWithoutTrailingSpaces()
    {
        Pixels max = Pixels.Zero;
        int start = 0;
        LineLayout[] rows = Rows;
        for (int i = 0; i < rows.Length; i++)
        {
            int end = i < WrapIndices.Length ? WrapIndices[i] : Layout.Length;
            int trailing = end;
            while (trailing > start && trailing <= Text.Length && char.IsWhiteSpace(Text[trailing - 1])
                && Text[trailing - 1] is not ('\u00A0' or '\u2007' or '\u202F'))
            {
                trailing--;
            }
            LineLayout row = rows[i];
            float hanging = 0;
            if (trailing < end)
            {
                ShapedRun[] runs = row.Runs;
                for (int r = 0; r < runs.Length; r++)
                {
                    ShapedGlyph[] glyphs = runs[r].Glyphs;
                    for (int g = 0; g < glyphs.Length; g++)
                    {
                        if (glyphs[g].Index < trailing || glyphs[g].Index >= end)
                        {
                            continue;
                        }
                        float next = row.Width.Value;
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
                        hanging += next - glyphs[g].Position.X.Value;
                    }
                }
            }
            max = Pixels.Max(max, row.Width - new Pixels(hanging));
            start = end;
        }
        return max;
    }

    private LineLayout[] BuildRows()
    {
        if (WrapIndices.Length == 0)
        {
            return [Layout];
        }
        var rows = new LineLayout[WrapIndices.Length + 1];
        int start = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            int end = i < WrapIndices.Length ? WrapIndices[i] : Layout.Length;
            rows[i] = BidiRows.Row(Text, Layout, start, end);
            start = end;
        }
        return rows;
    }

    public Size<Pixels> Size(Pixels lineHeight) => new(Width, lineHeight * (WrapCount + 1));

    private static Pixels AlignOffset(LineLayout row, TextAlign align, Pixels? alignWidth) => align switch
    {
        TextAlign.Left => Pixels.Zero,
        TextAlign.Center => alignWidth is { } w ? (w - row.Width) / 2f : Pixels.Zero,
        TextAlign.Right => alignWidth is { } w ? w - row.Width : Pixels.Zero,
    };

    /// <summary>
    /// Paints the rows from <paramref name="origin"/> down, one per <paramref name="lineHeight"/>. Port-only
    /// <paramref name="baseline"/>: the baseline's offset from each row's top (<see cref="BaselineMetrics.Css"/>), instead
    /// of the shaped ascent and descent centred in the line height.
    /// </summary>
    public void Paint(Point<Pixels> origin, Pixels lineHeight, TextAlign align, Pixels? alignWidth, Window window, Pixels? baseline = null)
    {
        // Rust's `paint_line_background` and `paint_line`: each pass paints every row in one layer.
        LineLayout[] rows = Rows;
        foreach (TextPaintPass pass in TextPainter.Passes(Decorations))
        {
            window.BeginPaintLayer();
            try
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    LineLayout row = rows[i];
                    var rowOrigin = new Point<Pixels>(origin.X + AlignOffset(row, align, alignWidth), origin.Y + (lineHeight * i));
                    if (baseline is { } offset)
                    {
                        TextPainter.PaintRangeAt(window, row, Decorations, rowOrigin, lineHeight, rowOrigin.Y + offset, row.Start, row.Length, pass);
                    }
                    else
                    {
                        TextPainter.PaintRange(window, row, Decorations, rowOrigin, lineHeight, row.Start, row.Length, pass);
                    }
                }
            }
            finally
            {
                window.EndPaintLayer();
            }
        }
    }

    /// <summary>
    /// The caret position (top of its row, relative to the line's origin) before UTF-16
    /// <paramref name="index"/>, or null past the end. At a wrap, <paramref name="affinity"/>
    /// chooses between the end of the preceding row and the start of the following one.
    /// </summary>
    public Point<Pixels>? PositionForIndex(int index, Pixels lineHeight, WrapAffinity affinity = WrapAffinity.Upstream,
        TextAlign align = TextAlign.Left, Pixels? alignWidth = null)
    {
        if (index < 0 || index > Length)
        {
            return null;
        }
        LineLayout[] rows = Rows;
        int r = 0;
        while (r + 1 < rows.Length && (affinity switch
        {
            WrapAffinity.Upstream => index > rows[r].Length,
            WrapAffinity.Downstream => index >= rows[r].Length,
        }))
        {
            r++;
        }
        LineLayout row = rows[r];
        return new Point<Pixels>(AlignOffset(row, align, alignWidth) + row.XForIndex(index), lineHeight * r);
    }

    /// <summary>The caret index closest to <paramref name="position"/> (relative to the line's origin).</summary>
    public int ClosestIndexForPosition(Point<Pixels> position, Pixels lineHeight, TextAlign align = TextAlign.Left, Pixels? alignWidth = null)
    {
        if (position.Y < Pixels.Zero)
        {
            return 0;
        }
        LineLayout[] rows = Rows;
        int r = (int)MathF.Floor(position.Y.Value / lineHeight.Value);
        if (r >= rows.Length)
        {
            return Length;
        }
        LineLayout row = rows[r];
        return row.ClosestIndexForX(position.X - AlignOffset(row, align, alignWidth));
    }
}

/// <summary>Builds the visual rows of a wrapped mixed-direction line.</summary>
internal static class BidiRows
{
    private readonly record struct Piece(int Run, int First, int Last, byte Level, int LogicalStart);

    /// <summary>
    /// The visual row for the logical range [<paramref name="start"/>, <paramref name="end"/>) of
    /// <paramref name="layout"/>: its glyphs are cut into pieces of one run and one level, trailing
    /// whitespace is reset to the paragraph level (UAX #9 L1), the pieces are re-ordered (L2) and
    /// laid out from x = 0, each glyph keeping the advance it had in the unwrapped line.
    /// </summary>
    public static LineLayout Row(string text, LineLayout layout, int start, int end)
    {
        byte paragraphLevel = layout.ParagraphDirection == TextDirection.RightToLeft ? (byte)1 : (byte)0;
        int trailing = end;
        while (trailing > start && trailing <= text.Length && char.IsWhiteSpace(text[trailing - 1]))
        {
            trailing--;
        }

        // Glyph right edges in the unwrapped line: the next glyph's x, or the width for the last.
        int glyphCount = 0;
        foreach (ShapedRun run in layout.Runs)
        {
            glyphCount += run.Glyphs.Length;
        }
        var pieces = new List<Piece>();
        int open = -1;
        for (int r = 0; r < layout.Runs.Length; r++)
        {
            ShapedGlyph[] glyphs = layout.Runs[r].Glyphs;
            for (int g = 0; g < glyphs.Length; g++)
            {
                int index = glyphs[g].Index;
                if (index < start || index >= end)
                {
                    open = -1;
                    continue;
                }
                byte level = index >= trailing ? paragraphLevel : layout.Runs[r].BidiLevel;
                if (open >= 0 && pieces[open].Run == r && pieces[open].Level == level && pieces[open].Last == g - 1)
                {
                    Piece p = pieces[open];
                    pieces[open] = p with { Last = g, LogicalStart = Math.Min(p.LogicalStart, index) };
                }
                else
                {
                    pieces.Add(new Piece(r, g, g, level, index));
                    open = pieces.Count - 1;
                }
            }
        }

        // Logical order, then rule L2.
        pieces.Sort(static (a, b) => a.LogicalStart.CompareTo(b.LogicalStart));
        Span<byte> levels = pieces.Count <= 256 ? stackalloc byte[pieces.Count] : new byte[pieces.Count];
        Span<int> order = pieces.Count <= 256 ? stackalloc int[pieces.Count] : new int[pieces.Count];
        for (int i = 0; i < pieces.Count; i++)
        {
            levels[i] = pieces[i].Level;
        }
        ReorderVisual(levels, order);

        var runs = new List<ShapedRun>(pieces.Count);
        var runGlyphs = new List<ShapedGlyph>(glyphCount);
        FontId font = default;
        byte runLevel = 0;
        float x = 0;
        foreach (int o in order)
        {
            Piece piece = pieces[o];
            ShapedRun source = layout.Runs[piece.Run];
            if (runGlyphs.Count > 0 && (source.FontId != font || piece.Level != runLevel))
            {
                runs.Add(new ShapedRun(font, [.. runGlyphs], Direction(runLevel), runLevel));
                runGlyphs.Clear();
            }
            font = source.FontId;
            runLevel = piece.Level;
            // A piece whose direction changed under L1 (trailing whitespace) is mirrored glyph by glyph.
            bool reverse = (piece.Level & 1) != (source.BidiLevel & 1);
            for (int k = 0; k <= piece.Last - piece.First; k++)
            {
                int g = reverse ? piece.Last - k : piece.First + k;
                ShapedGlyph glyph = source.Glyphs[g];
                float left = glyph.Position.X.Value;
                float right = RightEdge(layout, piece.Run, g);
                runGlyphs.Add(glyph with { Position = new Point<Pixels>(new Pixels(x), glyph.Position.Y) });
                x += right - left;
            }
        }
        if (runGlyphs.Count > 0)
        {
            runs.Add(new ShapedRun(font, [.. runGlyphs], Direction(runLevel), runLevel));
        }
        return new LineLayout
        {
            FontSize = layout.FontSize,
            Width = new Pixels(x),
            Ascent = layout.Ascent,
            Descent = layout.Descent,
            Runs = [.. runs],
            Start = start,
            Length = end,
            ParagraphDirection = layout.ParagraphDirection,
        };
    }

    private static TextDirection Direction(byte level) => (level & 1) != 0 ? TextDirection.RightToLeft : TextDirection.LeftToRight;

    private static float RightEdge(LineLayout layout, int run, int glyph)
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

    /// <summary>UAX #9 rule L2: the visual order of items with the given levels (in logical order).</summary>
    public static void ReorderVisual(ReadOnlySpan<byte> levels, Span<int> order)
    {
        byte max = 0, minOdd = byte.MaxValue;
        for (int i = 0; i < levels.Length; i++)
        {
            order[i] = i;
            max = Math.Max(max, levels[i]);
            if ((levels[i] & 1) != 0)
            {
                minOdd = Math.Min(minOdd, levels[i]);
            }
        }
        for (int level = max; level >= minOdd && level > 0; level--)
        {
            int i = 0;
            while (i < levels.Length)
            {
                if (levels[order[i]] < level)
                {
                    i++;
                    continue;
                }
                int j = i;
                while (j < levels.Length && levels[order[j]] >= level)
                {
                    j++;
                }
                order[i..j].Reverse();
                i = j;
            }
        }
    }
}

/// <summary>What one painting pass over a line paints (Rust's <c>paint_background</c> / <c>paint</c>).</summary>
internal enum TextPaintPass : byte
{
    /// <summary>Run backgrounds.</summary>
    Background,

    /// <summary>Port-only: CSS text shadows (glyphs only), between backgrounds and glyphs.</summary>
    Shadow,

    /// <summary>Glyphs, underlines and strikethroughs.</summary>
    Foreground,
}

internal static class TextPainter
{
    private static readonly TextPaintPass[] s_foregroundOnly = [TextPaintPass.Foreground];
    private static readonly TextPaintPass[] s_bothPasses = [TextPaintPass.Background, TextPaintPass.Foreground];
    private static readonly TextPaintPass[] s_shadowPasses = [TextPaintPass.Shadow, TextPaintPass.Foreground];
    private static readonly TextPaintPass[] s_allPasses = [TextPaintPass.Background, TextPaintPass.Shadow, TextPaintPass.Foreground];

    /// <summary>
    /// The passes a line needs: Rust skips the background pass (and its layer) without run
    /// backgrounds (<c>has_background</c>).
    /// </summary>
    internal static TextPaintPass[] Passes(DecorationRun[] decorations)
    {
        bool background = false, shadow = false;
        foreach (DecorationRun run in decorations)
        {
            background |= run.BackgroundColor is not null;
            shadow |= run.Shadows is not null;
        }
        return (background, shadow) switch
        {
            (false, false) => s_foregroundOnly,
            (true, false) => s_bothPasses,
            (false, true) => s_shadowPasses,
            (true, true) => s_allPasses,
        };
    }

    /// <summary>Finds the decoration run of a UTF-16 offset; glyphs may come in any order.</summary>
    internal struct DecorationCursor(DecorationRun[] decorations)
    {
        private int _index = -1;
        private int _start;
        private int _end;

        /// <summary>The decoration run containing <paramref name="index"/> (the last one past the end), or -1 without decorations.</summary>
        public int IndexFor(int index)
        {
            if (_index >= 0 && index >= _start && index < _end)
            {
                return _index;
            }
            if (decorations.Length == 0)
            {
                return -1;
            }
            int start = 0;
            for (int d = 0; d < decorations.Length; d++)
            {
                int end = start + decorations[d].Length;
                if (index < end || d == decorations.Length - 1)
                {
                    (_index, _start, _end) = (d, start, d == decorations.Length - 1 ? int.MaxValue : end);
                    return d;
                }
                start = end;
            }
            return -1;
        }
    }

    internal interface IDecorationSpanVisitor
    {
        void Span(int decoration, Pixels x0, Pixels x1);
    }

    private readonly struct ActionVisitor(Action<int, Pixels, Pixels> action) : IDecorationSpanVisitor
    {
        public void Span(int decoration, Pixels x0, Pixels x1) => action(decoration, x0, x1);
    }

    internal static void ForEachDecorationSpan(LineLayout layout, DecorationRun[] decorations, int start, int end, Action<int, Pixels, Pixels> span)
    {
        var visitor = new ActionVisitor(span);
        ForEachDecorationSpan(layout, decorations, start, end, ref visitor);
    }

    /// <summary>
    /// Visits maximal visual spans of glyphs with cluster index in [start, end) that share a
    /// decoration run, left to right (a decoration of mixed-direction text can cover several spans).
    /// </summary>
    internal static void ForEachDecorationSpan<TVisitor>(LineLayout layout, DecorationRun[] decorations, int start, int end, ref TVisitor visitor)
        where TVisitor : struct, IDecorationSpanVisitor
    {
        var cursor = new DecorationCursor(decorations);
        int current = -1;
        float x0 = 0, x1 = 0;
        ShapedRun[] runs = layout.Runs;
        for (int r = 0; r < runs.Length; r++)
        {
            ShapedGlyph[] glyphs = runs[r].Glyphs;
            for (int g = 0; g < glyphs.Length; g++)
            {
                int index = glyphs[g].Index;
                int d = index >= start && index < end ? cursor.IndexFor(index) : -1;
                float left = glyphs[g].Position.X.Value;
                if (d != current)
                {
                    if (current >= 0)
                    {
                        visitor.Span(current, new Pixels(x0), new Pixels(x1));
                    }
                    current = d;
                    x0 = left;
                }
                x1 = NextX(runs, r, g, layout.Width.Value);
            }
        }
        if (current >= 0)
        {
            visitor.Span(current, new Pixels(x0), new Pixels(x1));
        }
    }

    private static float NextX(ShapedRun[] runs, int run, int glyph, float width)
    {
        if (glyph + 1 < runs[run].Glyphs.Length)
        {
            return runs[run].Glyphs[glyph + 1].Position.X.Value;
        }
        for (int r = run + 1; r < runs.Length; r++)
        {
            if (runs[r].Glyphs.Length > 0)
            {
                return runs[r].Glyphs[0].Position.X.Value;
            }
        }
        return width;
    }

    /// <summary>
    /// Paints backgrounds per span, and underlines and strikethroughs as Rust's <c>paint_line</c> does: one
    /// keeps going across adjacent decoration runs while its style is unchanged, so it is snapped to
    /// device pixels once. The style kept has its color resolved and the next run's style is compared
    /// unresolved, so a decoration without a color of its own starts again at every run, as in Rust.
    /// </summary>
    private struct DecorationPainter(Window window, DecorationRun[] decorations, Point<Pixels> origin, Pixels lineHeight, Pixels baseline, LineLayout layout, TextPaintPass pass)
        : IDecorationSpanVisitor
    {
        private (Pixels X0, Pixels X1, UnderlineStyle Style, int First, int Last)? _underline;
        private (Pixels X0, Pixels X1, StrikethroughStyle Style)? _strikethrough;

        public void Span(int decoration, Pixels x0, Pixels x1)
        {
            DecorationRun run = decorations[decoration];
            x0 += origin.X;
            x1 += origin.X;
            if (pass == TextPaintPass.Background)
            {
                if (run.BackgroundColor is { } background)
                {
                    window.PaintQuad(PaintQuad.Fill(new Bounds<Pixels>(new(x0, origin.Y), new(x1 - x0, lineHeight)), background));
                }
                return;
            }
            if (_underline is { } current)
            {
                if (run.Underline != current.Style || x0 != current.X1 || decoration < current.First - 1 || decoration > current.Last + 1)
                {
                    FinishUnderline();
                }
                else
                {
                    _underline = current with { X1 = x1, First = Math.Min(current.First, decoration), Last = Math.Max(current.Last, decoration) };
                }
            }
            if (run.Underline is { } underline && _underline is null)
            {
                _underline = (x0, x1, underline with { Color = underline.Color ?? run.Color }, decoration, decoration);
            }
            if (_strikethrough is { } strikethrough)
            {
                if (run.Strikethrough != strikethrough.Style || x0 != strikethrough.X1)
                {
                    FinishStrikethrough();
                }
                else
                {
                    _strikethrough = strikethrough with { X1 = x1 };
                }
            }
            if (run.Strikethrough is { } strike && _strikethrough is null)
            {
                _strikethrough = (x0, x1, strike with { Color = strike.Color ?? run.Color });
            }
        }

        /// <summary>Paints the underline and strikethrough still going at the end of the row.</summary>
        public void Finish()
        {
            FinishUnderline();
            FinishStrikethrough();
        }

        private void FinishUnderline()
        {
            if (_underline is { } underline)
            {
                // Rust's `underline_y_offset`: the baseline plus 0.618 of the descent.
                window.PaintUnderline(new Point<Pixels>(underline.X0, baseline + (layout.Descent * 0.618f)), underline.X1 - underline.X0, underline.Style);
                _underline = null;
            }
        }

        private void FinishStrikethrough()
        {
            if (_strikethrough is { } strike)
            {
                // Rust: halfway between the baseline and half the ascent above the line's top padding.
                Pixels y = origin.Y + (((layout.Ascent * 0.5f) + (baseline - origin.Y)) * 0.5f);
                window.PaintStrikethrough(new Point<Pixels>(strike.X0, y), strike.X1 - strike.X0, strike.Style);
                _strikethrough = null;
            }
        }
    }

    /// <summary>
    /// Paints glyphs whose cluster index is in [start, end). <paramref name="origin"/> is where x = 0
    /// of the layout is painted; the ascent and descent are centred in <paramref name="lineHeight"/>.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static void PaintRange(Window window, LineLayout layout, DecorationRun[] decorations, Point<Pixels> origin, Pixels lineHeight, int start, int end, TextPaintPass pass)
    {
        Pixels padding = (lineHeight - layout.Ascent - layout.Descent) / 2f;
        PaintRangeAt(window, layout, decorations, origin, lineHeight, origin.Y + padding + layout.Ascent, start, end, pass);
    }

    /// <summary>
    /// <see cref="PaintRange"/> on the given <paramref name="baseline"/> (port-only <see cref="BaselineMetrics.Css"/>
    /// places it itself).
    /// </summary>
    public static void PaintRangeAt(Window window, LineLayout layout, DecorationRun[] decorations, Point<Pixels> origin, Pixels lineHeight, Pixels baseline, int start, int end, TextPaintPass pass)
    {
        if (pass == TextPaintPass.Shadow)
        {
            PaintShadows(window, layout, decorations, origin, baseline, start, end);
            return;
        }

        // Backgrounds, or underlines and strikethroughs, per visual span of a decoration run. Without underlines or
        // strikethroughs the foreground pass would visit every span to paint nothing (passes only include the background
        // one when a run has a background).
        if (pass == TextPaintPass.Background || HasLineDecorations(decorations))
        {
            var painter = new DecorationPainter(window, decorations, origin, lineHeight, baseline, layout, pass);
            ForEachDecorationSpan(layout, decorations, start, end, ref painter);
            painter.Finish();
        }
        if (pass == TextPaintPass.Background)
        {
            return;
        }

        var cursor = new DecorationCursor(decorations);
        foreach (ShapedRun run in layout.Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                if (glyph.Index < start || glyph.Index >= end)
                {
                    continue;
                }
                var glyphOrigin = new Point<Pixels>(origin.X + glyph.Position.X, baseline + glyph.Position.Y);
                if (glyph.IsEmoji)
                {
                    window.PaintEmoji(glyphOrigin, run.FontId, glyph.Id, layout.FontSize);
                }
                else
                {
                    int d = cursor.IndexFor(glyph.Index);
                    window.PaintGlyph(glyphOrigin, run.FontId, glyph.Id, layout.FontSize, d >= 0 ? decorations[d].Color : Hsla.Black);
                }
            }
        }
    }

    private static bool HasLineDecorations(DecorationRun[] decorations)
    {
        foreach (DecorationRun run in decorations)
        {
            if (run.Underline is not null || run.Strikethrough is not null)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Port-only: CSS text shadows, one layer at a time over the whole range, the last shadow first so the first ends
    /// up on top.
    /// </summary>
    private static void PaintShadows(Window window, LineLayout layout, DecorationRun[] decorations, Point<Pixels> origin, Pixels baseline, int start, int end)
    {
        int layers = 0;
        foreach (DecorationRun run in decorations)
        {
            layers = Math.Max(layers, run.Shadows?.Length ?? 0);
        }
        for (int layer = layers - 1; layer >= 0; layer--)
        {
            var cursor = new DecorationCursor(decorations);
            foreach (ShapedRun run in layout.Runs)
            {
                foreach (ShapedGlyph glyph in run.Glyphs)
                {
                    if (glyph.Index < start || glyph.Index >= end || glyph.IsEmoji)
                    {
                        continue;
                    }
                    int d = cursor.IndexFor(glyph.Index);
                    if (d < 0 || decorations[d].Shadows is not { } shadows || layer >= shadows.Length)
                    {
                        continue;
                    }
                    TextShadow shadow = shadows[layer];
                    var glyphOrigin = new Point<Pixels>(origin.X + glyph.Position.X + shadow.Offset.X, baseline + glyph.Position.Y + shadow.Offset.Y);
                    window.PaintGlyphShadow(glyphOrigin, run.FontId, glyph.Id, layout.FontSize, shadow.Color, shadow.BlurRadius);
                }
            }
        }
    }
}
