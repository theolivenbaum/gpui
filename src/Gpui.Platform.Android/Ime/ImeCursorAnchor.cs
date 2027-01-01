namespace Gpui.Platform.Android.Ime;

/// <summary>A rectangle in the GPUI view's physical pixels (<c>RectF</c>).</summary>
public readonly record struct AndroidRectF(float Left, float Top, float Right, float Bottom)
{
    /// <summary>Logical window bounds in physical pixels at <paramref name="density"/>.</summary>
    public static AndroidRectF From(Bounds<Pixels> bounds, float density) => new(
        bounds.Left.Value * density, bounds.Top.Value * density,
        (bounds.Left.Value + bounds.Size.Width.Value) * density, (bounds.Top.Value + bounds.Size.Height.Value) * density);
}

/// <summary>The caret (<c>setInsertionMarkerLocation</c>): its x, top, baseline and bottom.</summary>
public readonly record struct ImeInsertionMarker(float X, float Top, float Baseline, float Bottom);

/// <summary>
/// What <c>InputMethodManager.updateCursorAnchorInfo</c> tells a floating keyboard, a handwriting or CJK input method
/// about where the text is (<c>CursorAnchorInfo</c>), in the GPUI view's physical pixels; the host adds the view's
/// place on the screen as the matrix. Made by <see cref="Compute"/> from the input handler's bounds queries.
/// </summary>
public sealed class ImeCursorAnchor
{
    /// <summary>At most this many composing characters get their bounds (long compositions are rare; each costs a query).</summary>
    public const int MaxCharacterBounds = 64;

    public int SelectionStart { get; init; }

    public int SelectionEnd { get; init; }

    /// <summary>The composing text's start, or -1.</summary>
    public int ComposingStart { get; init; } = -1;

    public string? ComposingText { get; init; }

    public ImeInsertionMarker? InsertionMarker { get; init; }

    /// <summary>The composing characters' bounds (<c>addCharacterBounds</c>), by document offset.</summary>
    public IReadOnlyList<(int Index, AndroidRectF Bounds)> Characters { get; init; } = [];

    /// <summary>One rectangle per visual line of the selection, or of the caret's line (<c>addVisibleLineBounds</c>, API 34).</summary>
    public IReadOnlyList<AndroidRectF> VisibleLines { get; init; } = [];

    /// <summary>The GPUI view's top-left corner on the screen (the <c>setMatrix</c> translation).</summary>
    public (int X, int Y) ViewOrigin { get; init; }

    /// <summary>
    /// The anchor for <paramref name="session"/>'s selection and composition, asking <paramref name="handler"/> for the
    /// caret's bounds (an empty range at the selection's end), each composing character's and the selection's lines
    /// (<see cref="IPlatformInputHandler.SelectionBoundsForRange"/>).
    /// </summary>
    public static ImeCursorAnchor Compute(ImeSession session, IPlatformInputHandler handler, float density, (int X, int Y) viewOrigin)
    {
        int start = session.SelectionStart, end = session.SelectionEnd;
        int caret = end;
        ImeInsertionMarker? marker = handler.BoundsForRange(new Range(caret, caret)) is { } caretBounds
            ? Marker(AndroidRectF.From(caretBounds, density))
            : null;
        var characters = new List<(int, AndroidRectF)>();
        string? composing = null;
        if (session.ComposingStart >= 0 && session.ComposingEnd > session.ComposingStart)
        {
            (string text, int offset) = session.Window;
            composing = text[Math.Clamp(session.ComposingStart - offset, 0, text.Length)..Math.Clamp(session.ComposingEnd - offset, 0, text.Length)];
            int last = Math.Min(session.ComposingEnd, session.ComposingStart + MaxCharacterBounds);
            for (int i = session.ComposingStart; i < last; i++)
            {
                if (handler.BoundsForRange(new Range(i, i + 1)) is { } bounds)
                {
                    characters.Add((i, AndroidRectF.From(bounds, density)));
                }
            }
        }
        var lines = new List<AndroidRectF>();
        foreach (Bounds<Pixels> line in handler.SelectionBoundsForRange(start == end ? new Range(caret, caret) : new Range(start, end)))
        {
            lines.Add(AndroidRectF.From(line, density));
        }
        if (lines.Count == 0 && marker is { } m)
        {
            lines.Add(new AndroidRectF(m.X, m.Top, m.X, m.Bottom));
        }
        return new ImeCursorAnchor
        {
            SelectionStart = start,
            SelectionEnd = end,
            ComposingStart = composing is null ? -1 : session.ComposingStart,
            ComposingText = composing,
            InsertionMarker = marker,
            Characters = characters,
            VisibleLines = lines,
            ViewOrigin = viewOrigin,
        };
    }

    private static ImeInsertionMarker Marker(AndroidRectF r) => new(r.Left, r.Top, r.Bottom, r.Bottom);

    /// <summary>Whether <paramref name="other"/> tells the input method the same thing (a monitor only hears changes).</summary>
    public bool SameAs(ImeCursorAnchor? other) =>
        other is not null && SelectionStart == other.SelectionStart && SelectionEnd == other.SelectionEnd && ComposingStart == other.ComposingStart
        && ComposingText == other.ComposingText && InsertionMarker == other.InsertionMarker && ViewOrigin == other.ViewOrigin
        && Characters.SequenceEqual(other.Characters) && VisibleLines.SequenceEqual(other.VisibleLines);
}
