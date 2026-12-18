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
    public void Paint(Point<Pixels> origin, Pixels lineHeight, Window window) =>
        TextPainter.PaintRange(window, Layout, Decorations, origin, lineHeight, 0, Layout.Length, Pixels.Zero);
}

/// <summary>A paragraph line (no hard newlines) that may wrap into several visual lines.</summary>
public sealed class WrappedLine(string text, LineLayout layout, int[] wrapIndices, DecorationRun[] decorations)
{
    public string Text { get; } = text;

    public LineLayout Layout { get; } = layout;

    /// <summary>UTF-16 indices where each visual line after the first starts.</summary>
    public int[] WrapIndices { get; } = wrapIndices;

    public DecorationRun[] Decorations { get; } = decorations;

    public int WrapCount => WrapIndices.Length;

    public int Length => Layout.Length;

    private Pixels? _width;

    /// <summary>Width of the widest visual line.</summary>
    public Pixels Width => _width ??= ComputeWidth();

    private Pixels ComputeWidth()
    {
        {
            if (WrapIndices.Length == 0)
            {
                return Layout.Width;
            }
            Pixels max = Pixels.Zero;
            Pixels start = Pixels.Zero;
            foreach (int wrap in WrapIndices)
            {
                Pixels x = Layout.XForIndex(wrap);
                max = Pixels.Max(max, x - start);
                start = x;
            }
            return Pixels.Max(max, Layout.Width - start);
        }
    }

    public Size<Pixels> Size(Pixels lineHeight) => new(Width, lineHeight * (WrapCount + 1));

    public void Paint(Point<Pixels> origin, Pixels lineHeight, TextAlign align, Pixels? alignWidth, Window window)
    {
        int start = 0;
        Pixels startX = Pixels.Zero;
        for (int line = 0; line <= WrapIndices.Length; line++)
        {
            int end = line < WrapIndices.Length ? WrapIndices[line] : Layout.Length;
            Pixels endX = line < WrapIndices.Length ? Layout.XForIndex(end) : Layout.Width;
            Pixels lineWidth = endX - startX;
            Pixels alignOffset = align switch
            {
                TextAlign.Left => Pixels.Zero,
                TextAlign.Center => alignWidth is { } w ? (w - lineWidth) / 2f : Pixels.Zero,
                TextAlign.Right => alignWidth is { } w ? w - lineWidth : Pixels.Zero,
            };
            var lineOrigin = new Point<Pixels>(origin.X + alignOffset - startX, origin.Y + (lineHeight * line));
            TextPainter.PaintRange(window, Layout, Decorations, lineOrigin, lineHeight, start, end, startX);
            start = end;
            startX = endX;
        }
    }
}

internal static class TextPainter
{
    /// <summary>
    /// Paints glyphs whose cluster index is in [start, end). <paramref name="origin"/> is where x = 0
    /// of the layout would be; <paramref name="clipStartX"/> is the layout x where this visual line starts.
    /// </summary>
    public static void PaintRange(Window window, LineLayout layout, DecorationRun[] decorations, Point<Pixels> origin, Pixels lineHeight, int start, int end, Pixels clipStartX)
    {
        Pixels padding = (lineHeight - layout.Ascent - layout.Descent) / 2f;
        Pixels baseline = origin.Y + padding + layout.Ascent;

        // Backgrounds and decorations per decoration run.
        int runStart = 0;
        foreach (DecorationRun run in decorations)
        {
            int runEnd = runStart + run.Length;
            int s = Math.Max(runStart, start);
            int e = Math.Min(runEnd, end);
            if (e > s)
            {
                Pixels x0 = origin.X + layout.XForIndex(s);
                Pixels x1 = origin.X + (e >= layout.Length ? layout.Width : layout.XForIndex(e));
                if (run.BackgroundColor is { } background)
                {
                    window.PaintQuad(PaintQuad.Fill(new Bounds<Pixels>(new(x0, origin.Y), new(x1 - x0, lineHeight)), background));
                }
                if (run.Underline is { } underline)
                {
                    window.PaintUnderline(new Point<Pixels>(x0, baseline + (layout.Descent * 0.5f)), x1 - x0, underline with { Color = underline.Color ?? run.Color });
                }
                if (run.Strikethrough is { } strike)
                {
                    Pixels y = baseline - (layout.Ascent * 0.35f);
                    window.PaintQuad(PaintQuad.Fill(new Bounds<Pixels>(new(x0, y), new(x1 - x0, strike.Thickness)), strike.Color ?? run.Color));
                }
            }
            runStart = runEnd;
        }

        int decorationIndex = 0;
        int decorationEnd = decorations.Length > 0 ? decorations[0].Length : int.MaxValue;
        Hsla color = decorations.Length > 0 ? decorations[0].Color : Hsla.Black;
        foreach (ShapedRun run in layout.Runs)
        {
            foreach (ShapedGlyph glyph in run.Glyphs)
            {
                while (glyph.Index >= decorationEnd && decorationIndex + 1 < decorations.Length)
                {
                    decorationIndex++;
                    decorationEnd += decorations[decorationIndex].Length;
                    color = decorations[decorationIndex].Color;
                }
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
                    window.PaintGlyph(glyphOrigin, run.FontId, glyph.Id, layout.FontSize, color);
                }
            }
        }
        _ = clipStartX;
    }
}
