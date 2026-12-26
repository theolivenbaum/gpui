namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// An <see cref="IPlatformInputHandler"/> over a plain string with marked text, recording every call
/// as text (e.g. <c>mark "かな" sel 2..2</c>), like a minimal editor.
/// </summary>
internal sealed class RecordingInputHandler : IPlatformInputHandler
{
    public readonly List<string> Calls = [];
    public string Text = "";
    public Range? Marked;
    public int Caret;

    /// <summary>What <see cref="BoundsForRange"/> reports for every offset.</summary>
    public Bounds<Pixels> CaretBounds = new(new Point<Pixels>(40, 20), new Size<Pixels>(2, 16));

    public void ReplaceTextInRange(Range? range, string text)
    {
        Calls.Add($"replace {Describe(range)} \"{text}\"");
        Replace(range ?? Marked, text);
        Marked = null;
    }

    public void ReplaceAndMarkTextInRange(Range? range, string text, Range? newSelectedRange)
    {
        Calls.Add($"mark \"{text}\" sel {Describe(newSelectedRange)}");
        int start = Replace(range ?? Marked, text);
        Marked = text.Length == 0 ? null : new Range(start, start + text.Length);
    }

    public void UnmarkText()
    {
        Calls.Add("unmark");
        Marked = null;
    }

    private int Replace(Range? range, string text)
    {
        (int start, int end) = range is { } r ? (r.Start.Value, r.End.Value) : (Caret, Caret);
        Text = Text[..start] + text + Text[end..];
        Caret = start + text.Length;
        return start;
    }

    private static string Describe(Range? range) => range is { } r ? $"{r.Start.Value}..{r.End.Value}" : "none";

    public Bounds<Pixels>? BoundsForRange(Range range) => CaretBounds;

    public Utf16Selection? SelectedTextRange() => new(new Range(Caret, Caret), false);

    public Range? MarkedTextRange() => Marked;

    public string? TextForRange(Range range) => Text[range];

    public string? TextForRange(Range range, out Range adjustedRange)
    {
        int start = Math.Clamp(range.Start.Value, 0, Text.Length), end = Math.Clamp(range.End.Value, start, Text.Length);
        adjustedRange = new Range(start, end);
        return Text[start..end];
    }

    public int? CharacterIndexForPoint(Point<Pixels> point) => null;
}
