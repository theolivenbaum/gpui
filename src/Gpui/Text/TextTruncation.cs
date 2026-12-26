using System.Globalization;

namespace Gpui;

/// <summary>
/// Shortens text to a width with an ellipsis, as GPUI's <c>LineWrapper::truncate_line</c> and
/// <c>truncate_wrapped_line</c> do: widths are the sums of each character's advance in the
/// primary font, and cuts fall on grapheme boundaries.
/// </summary>
internal sealed class TextTruncation(TextSystem textSystem, FontId fontId, Pixels fontSize)
{
    private readonly Dictionary<int, float> _widths = [];

    private float WidthForChar(int codepoint)
    {
        if (!_widths.TryGetValue(codepoint, out float width))
        {
            string text = char.ConvertFromUtf32(codepoint);
            width = textSystem.LayoutLine(text, fontSize, [new FontRun(text.Length, fontId)]).Width.Value;
            _widths[codepoint] = width;
        }
        return width;
    }

    private float WidthForText(ReadOnlySpan<char> text)
    {
        float width = 0;
        for (int i = 0; i < text.Length; i++)
        {
            int codepoint = char.IsSurrogatePair(text[i], i + 1 < text.Length ? text[i + 1] : '\0') ? char.ConvertToUtf32(text[i], text[++i]) : text[i];
            width += WidthForChar(codepoint);
        }
        return width;
    }

    private static List<(int Start, int Length)> Graphemes(string text)
    {
        var graphemes = new List<(int, int)>();
        for (int i = 0; i < text.Length;)
        {
            int length = StringInfo.GetNextTextElementLength(text, i);
            graphemes.Add((i, length));
            i += length;
        }
        return graphemes;
    }

    /// <summary>The range to replace with the affix, or null if the line fits (Rust's <c>truncation_range</c>).</summary>
    public Range? TruncationRange(string line, float truncateWidth, string affix, TextOverflowSide side)
    {
        float width = 0;
        float suffixWidth = WidthForText(affix);
        List<(int Start, int Length)> graphemes = Graphemes(line);
        switch (side)
        {
            case TextOverflowSide.Start:
            {
                int truncateIx = line.Length;
                for (int g = graphemes.Count - 1; g >= 0; g--)
                {
                    (int ix, int length) = graphemes[g];
                    if (width + suffixWidth < truncateWidth)
                    {
                        truncateIx = ix + length;
                    }
                    width += WidthForText(line.AsSpan(ix, length));
                    if (MathF.Floor(width) > truncateWidth)
                    {
                        return 0..truncateIx;
                    }
                }
                return null;
            }
            case TextOverflowSide.End:
            {
                int truncateIx = 0;
                foreach ((int ix, int length) in graphemes)
                {
                    if (width + suffixWidth < truncateWidth)
                    {
                        truncateIx = ix;
                    }
                    width += WidthForText(line.AsSpan(ix, length));
                    if (MathF.Floor(width) > truncateWidth)
                    {
                        return TrimTruncationEnd(line, truncateIx)..line.Length;
                    }
                }
                return null;
            }
            case TextOverflowSide.Middle:
            {
                if (WidthForText(line) <= truncateWidth)
                {
                    return null;
                }
                float budget = truncateWidth - suffixWidth;
                if (budget <= 0)
                {
                    return 0..line.Length;
                }
                float frontBudget = budget * (2f / 3f);
                float backBudget = budget - frontBudget;
                float front = 0;
                int frontEnd = 0;
                foreach ((int ix, int length) in graphemes)
                {
                    float w = WidthForText(line.AsSpan(ix, length));
                    if (front + w > frontBudget)
                    {
                        break;
                    }
                    front += w;
                    frontEnd = ix + length;
                }
                float back = 0;
                int backStart = line.Length;
                for (int g = graphemes.Count - 1; g >= 0; g--)
                {
                    (int ix, int length) = graphemes[g];
                    float w = WidthForText(line.AsSpan(ix, length));
                    if (back + w > backBudget)
                    {
                        break;
                    }
                    back += w;
                    backStart = ix;
                }
                return frontEnd >= backStart ? 0..line.Length : frontEnd..backStart;
            }
        }
        return null;
    }

    /// <summary>Replaces the part of <paramref name="line"/> that doesn't fit with the affix (Rust's <c>truncate_line</c>).</summary>
    public (string Text, TextRun[] Runs) TruncateLine(string line, float truncateWidth, string affix, TextRun[] runs, TextOverflowSide side)
    {
        if (TruncationRange(line, truncateWidth, affix, side) is not { } removed)
        {
            return (line, runs);
        }
        (int start, int length) = removed.GetOffsetAndLength(line.Length);
        return (string.Concat(line.AsSpan(0, start), affix, line.AsSpan(start + length)), TruncateRuns(runs, start, start + length, affix, side));
    }

    /// <summary>
    /// Fits text into <paramref name="maxLines"/> rows wrapped at <paramref name="wrapWidth"/>, ending
    /// the last row with the affix (Rust's <c>truncate_wrapped_line</c>): start truncation uses the rows'
    /// whole width, middle truncation one row, and end truncation cuts the last row where the text
    /// and the affix still fit.
    /// </summary>
    public (string Text, TextRun[] Runs) TruncateWrappedLine(string text, float wrapWidth, int maxLines, string affix, TextRun[] runs, TextOverflowSide side, Func<string, WrappedLine[]> shape)
    {
        if (maxLines == 0)
        {
            return (string.Empty, []);
        }
        switch (side)
        {
            case TextOverflowSide.Start:
                return TruncateLine(text, wrapWidth * maxLines, affix, runs, side);
            case TextOverflowSide.Middle:
                return TruncateLine(text, wrapWidth, affix, runs, side);
            case TextOverflowSide.End:
                break;
        }
        // Find where the last allowed row starts from the unclamped wrapping.
        WrappedLine[] lines = shape(text);
        int rows = 0, offset = 0, lastRowStart = -1;
        foreach (WrappedLine line in lines)
        {
            int lineRows = line.WrapCount + 1;
            if (rows + lineRows >= maxLines)
            {
                int row = maxLines - 1 - rows;
                lastRowStart = offset + (row == 0 ? 0 : line.WrapIndices[row - 1]);
                bool more = rows + lineRows > maxLines || line != lines[^1];
                if (!more)
                {
                    return (text, runs);
                }
                int rowEnd = rows + lineRows > maxLines ? offset + line.WrapIndices[row] : offset + line.Text.Length;
                if (rowEnd == offset + line.Text.Length && line != lines[^1] && text.AsSpan(rowEnd + 1).Trim().IsEmpty)
                {
                    return (text[..rowEnd], TruncateRuns(runs, rowEnd, text.Length, string.Empty, TextOverflowSide.End));
                }
                break;
            }
            rows += lineRows;
            offset += line.Text.Length + 1;
        }
        if (lastRowStart < 0)
        {
            return (text, runs);
        }
        float affixWidth = WidthForText(affix);
        float width = 0;
        int truncateIx = lastRowStart;
        int rowLimit = text.IndexOf('\n', lastRowStart) is >= 0 and var newline ? newline : text.Length;
        foreach ((int ix, int length) in Graphemes(text[lastRowStart..rowLimit]))
        {
            width += WidthForText(text.AsSpan(lastRowStart + ix, length));
            if (width + affixWidth > wrapWidth)
            {
                break;
            }
            truncateIx = lastRowStart + ix + length;
        }
        int end = TrimTruncationEnd(text, truncateIx);
        return (string.Concat(text.AsSpan(0, end), affix), TruncateRuns(runs, end, text.Length, affix, TextOverflowSide.End));
    }

    /// <summary>Drops trailing whitespace and ASCII punctuation before an end ellipsis (Rust's <c>trim_truncation_end</c>).</summary>
    private static int TrimTruncationEnd(string text, int end)
    {
        List<(int Start, int Length)> graphemes = Graphemes(text[..end]);
        for (int g = graphemes.Count - 1; g >= 0; g--)
        {
            (int ix, int length) = graphemes[g];
            foreach (char c in text.AsSpan(ix, length))
            {
                if (!char.IsWhiteSpace(c) && !(char.IsAscii(c) && char.IsPunctuation(c) || char.IsAscii(c) && char.IsSymbol(c)))
                {
                    return ix + length;
                }
            }
        }
        return 0;
    }

    /// <summary>The runs after replacing [<paramref name="start"/>, <paramref name="end"/>) with the affix (Rust's <c>truncate_runs</c>).</summary>
    private static TextRun[] TruncateRuns(TextRun[] runs, int start, int end, string affix, TextOverflowSide side)
    {
        int affixIndex = side == TextOverflowSide.Start ? Math.Max(end - 1, 0) : start;
        var result = new List<TextRun>(runs.Length + 1);
        int runStart = 0;
        foreach (TextRun run in runs)
        {
            int runEnd = runStart + run.Length;
            int prefix = Math.Min(Math.Max(start - runStart, 0), run.Length);
            int suffix = Math.Min(Math.Max(runEnd - end, 0), run.Length);
            if (affixIndex >= runStart && affixIndex < runEnd)
            {
                if (side == TextOverflowSide.Start)
                {
                    suffix += affix.Length;
                }
                else
                {
                    prefix += affix.Length;
                }
            }
            foreach (int length in (ReadOnlySpan<int>)[prefix, suffix])
            {
                if (length > 0)
                {
                    result.Add(run with { Length = length });
                }
            }
            runStart = runEnd;
        }
        return [.. result];
    }
}
