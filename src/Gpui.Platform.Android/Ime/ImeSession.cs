namespace Gpui.Platform.Android.Ime;

/// <summary>An edit an input method made, replayed on GPUI's input handler (UTF-16 document offsets).</summary>
public enum ImeOpKind : byte
{
    /// <summary>Replace <c>[Start, End)</c> with the text, ending any composition.</summary>
    Replace,
    /// <summary>Replace <c>[Start, End)</c> with the text and mark it as composing; the selection is relative to it.</summary>
    ReplaceAndMark,
    /// <summary>End the composition, keeping its text.</summary>
    Unmark,
    /// <summary>Select <c>[Start, End)</c>.</summary>
    Select,
    /// <summary>Text committed while no text input is focused: typed as key presses.</summary>
    Type,
}

public readonly record struct ImeOp(ImeOpKind Kind, int Start, int End, string Text = "", int SelectionStart = 0, int SelectionEnd = 0);

/// <summary>What <see cref="ImeSession.Sync"/> found the input method must be told.</summary>
public enum ImeSyncResult : byte
{
    /// <summary>The input method's view is current.</summary>
    None,
    /// <summary>The selection or composing region moved: call <c>InputMethodManager.updateSelection</c>.</summary>
    SelectionChanged,
    /// <summary>The text changed under the input method (not by its own edits): call <c>restartInput</c>.</summary>
    TextChanged,
}

/// <summary>What <c>getExtractedText</c> and <c>updateExtractedText</c> report: the mirrored text and the selection relative to it.</summary>
public readonly record struct ImeExtractedText(string Text, int StartOffset, int SelectionStart, int SelectionEnd);

/// <summary><c>InputConnection.requestCursorUpdates</c> modes (<c>CURSOR_UPDATE_IMMEDIATE</c>, <c>CURSOR_UPDATE_MONITOR</c>).</summary>
[Flags]
public enum ImeCursorUpdates
{
    None = 0,
    Immediate = 1,
    Monitor = 2,
}

/// <summary>
/// The editor state an Android <c>InputConnection</c> works on, mirrored from GPUI's input handler. The input method's
/// calls arrive on the UI thread and many expect an answer at once (<c>getTextBeforeCursor</c> right after
/// <c>commitText</c>), but platform callbacks must not update the app synchronously. So, as Flutter's engine does, the
/// edits apply to this mirror immediately and are queued (<see cref="Apply"/> replays them on the input handler from the
/// foreground executor); afterwards <see cref="Sync"/> reloads the mirror and says whether the input method must be told
/// about changes it didn't make. The mirror holds the text around the selection (<see cref="WindowRadius"/> UTF-16
/// units on each side), and every offset is a document offset, as <c>InputConnection</c> uses them.
/// </summary>
/// <remarks>
/// Replacing text ends a GPUI composition, so a composition the input method keeps across an edit is marked again when
/// the selection is inside it. Edits apply only while the handler's element still accepts text
/// (<see cref="IPlatformInputHandler.QueryAcceptsFocusedTextInput"/>), and the mirror stays inside the handler's
/// <see cref="IPlatformInputHandler.TextInputEditableRange"/>, as iOS's text input does.
/// </remarks>
public sealed class ImeSession
{
    /// <summary>How much text on each side of the selection the mirror holds.</summary>
    public const int WindowRadius = 2048;

    private readonly Queue<ImeOp> _ops = new();
    private string _text = "";
    private int _offset;
    private int _selectionStart;
    private int _selectionEnd;
    private int _composingStart = -1;
    private int _composingEnd = -1;
    private int _batchDepth;
    private (int SelectionStart, int SelectionEnd, int ComposingStart, int ComposingEnd) _reported;

    /// <summary>Raised when edits are queued outside a batch edit: schedule <see cref="Apply"/> on the foreground executor.</summary>
    public event Action? EditsQueued;

    /// <summary>Raised when the input method asks for the cursor's position now (<see cref="ImeCursorUpdates.Immediate"/>).</summary>
    public event Action? CursorUpdateRequested;

    private ImeExtractedText _reportedExtracted;

    /// <summary>
    /// The token of the input method's <c>getExtractedText</c> request with <c>GET_EXTRACTED_TEXT_MONITOR</c>: while set,
    /// every change to the text or selection is reported with <c>updateExtractedText</c> (full-screen editors use it).
    /// </summary>
    public int? ExtractedTextMonitor { get; private set; }

    /// <summary>Whether the input method monitors the cursor (<c>CURSOR_UPDATE_MONITOR</c>): report its position after every change.</summary>
    public bool MonitorsCursor { get; private set; }

    /// <summary>The mirror as <c>ExtractedText</c>: the text around the selection, where it starts, and the selection in it.</summary>
    public ImeExtractedText ExtractedText => new(_text, _offset, _selectionStart - _offset, _selectionEnd - _offset);

    /// <summary><c>getExtractedText</c>: with <c>GET_EXTRACTED_TEXT_MONITOR</c>, later changes are reported for <paramref name="token"/>.</summary>
    public ImeExtractedText GetExtractedText(int token, bool monitor)
    {
        ImeExtractedText extracted = ExtractedText;
        if (monitor)
        {
            ExtractedTextMonitor = token;
            _reportedExtracted = extracted;
        }
        return extracted;
    }

    /// <summary>The extracted text to report to a monitoring input method, if it changed since it was last reported.</summary>
    public bool TryTakeExtractedTextUpdate(out int token, out ImeExtractedText text)
    {
        text = ExtractedText;
        if (ExtractedTextMonitor is not { } monitor || HasPendingEdits || text == _reportedExtracted)
        {
            token = 0;
            return false;
        }
        token = monitor;
        _reportedExtracted = text;
        return true;
    }

    /// <summary><c>requestCursorUpdates</c>: an immediate report, a monitor, both, or (none) stop monitoring. Filters are ignored: everything is sent.</summary>
    public bool RequestCursorUpdates(ImeCursorUpdates mode)
    {
        if (!IsActive)
        {
            return false;
        }
        MonitorsCursor = (mode & ImeCursorUpdates.Monitor) != 0;
        if ((mode & ImeCursorUpdates.Immediate) != 0)
        {
            CursorUpdateRequested?.Invoke();
        }
        return true;
    }

    /// <summary>Whether a GPUI text input is focused (the window has an input handler).</summary>
    public bool IsActive { get; private set; }

    public int SelectionStart => _selectionStart;

    public int SelectionEnd => _selectionEnd;

    /// <summary>The composing region's start, or -1.</summary>
    public int ComposingStart => _composingStart;

    /// <summary>The composing region's end, or -1.</summary>
    public int ComposingEnd => _composingEnd;

    /// <summary>The mirrored text and the document offset of its first unit.</summary>
    public (string Text, int Offset) Window => (_text, _offset);

    public bool HasPendingEdits => _ops.Count > 0;

    // ---- InputConnection queries -----------------------------------------------------------------------------

    public string TextBeforeCursor(int length)
    {
        int end = Local(Math.Min(_selectionStart, _selectionEnd));
        int start = Math.Max(0, end - Math.Max(0, length));
        return _text[start..end];
    }

    public string TextAfterCursor(int length)
    {
        int start = Local(Math.Max(_selectionStart, _selectionEnd));
        int end = Math.Min(_text.Length, start + Math.Max(0, length));
        return _text[start..end];
    }

    public string? SelectedText() => _selectionStart == _selectionEnd ? null : _text[Local(_selectionStart)..Local(_selectionEnd)];

    // ---- InputConnection edits -------------------------------------------------------------------------------

    /// <summary><c>commitText</c>: replace the composition (else the selection) with <paramref name="text"/>.</summary>
    public void CommitText(string text, int newCursorPosition)
    {
        if (!IsActive)
        {
            Enqueue(new ImeOp(ImeOpKind.Type, 0, 0, text));
            return;
        }
        (int start, int end) = _composingStart >= 0 ? (_composingStart, _composingEnd) : (_selectionStart, _selectionEnd);
        ReplaceMirror(start, end, text);
        ClearComposing();
        int caret = Cursor(start, text.Length, newCursorPosition);
        _selectionStart = _selectionEnd = caret;
        Enqueue(new ImeOp(ImeOpKind.Replace, start, end, text));
        if (caret != start + text.Length)
        {
            Enqueue(new ImeOp(ImeOpKind.Select, caret, caret));
        }
    }

    /// <summary><c>setComposingText</c>: replace the composition (else the selection) with marked <paramref name="text"/>.</summary>
    public void SetComposingText(string text, int newCursorPosition)
    {
        if (!IsActive)
        {
            return;
        }
        (int start, int end) = _composingStart >= 0 ? (_composingStart, _composingEnd) : (_selectionStart, _selectionEnd);
        ReplaceMirror(start, end, text);
        // GPUI keeps the selection inside the marked text.
        int caret = Math.Clamp(Cursor(start, text.Length, newCursorPosition), start, start + text.Length);
        _selectionStart = _selectionEnd = caret;
        if (text.Length > 0)
        {
            (_composingStart, _composingEnd) = (start, start + text.Length);
        }
        else
        {
            ClearComposing();
        }
        Enqueue(new ImeOp(ImeOpKind.ReplaceAndMark, start, end, text, caret - start, caret - start));
    }

    /// <summary><c>setComposingRegion</c>: mark existing text as the composition.</summary>
    public void SetComposingRegion(int start, int end)
    {
        if (!IsActive)
        {
            return;
        }
        (start, end) = Order(Clamp(start), Clamp(end));
        if (start == end)
        {
            FinishComposingText();
            return;
        }
        (_composingStart, _composingEnd) = (start, end);
        MarkComposing();
    }

    /// <summary><c>finishComposingText</c>: keep the composed text and end the composition.</summary>
    public void FinishComposingText()
    {
        if (!IsActive || _composingStart < 0)
        {
            return;
        }
        ClearComposing();
        Enqueue(new ImeOp(ImeOpKind.Unmark, 0, 0));
    }

    /// <summary><c>deleteSurroundingText</c>: delete UTF-16 units before the selection and after it.</summary>
    public void DeleteSurroundingText(int beforeLength, int afterLength)
    {
        if (!IsActive)
        {
            return;
        }
        int afterStart = _selectionEnd;
        int afterEnd = Clamp(afterStart + Math.Max(0, afterLength));
        int beforeEnd = _selectionStart;
        int beforeStart = Clamp(beforeEnd - Math.Max(0, beforeLength));
        // After first, so the earlier range keeps its offsets.
        if (afterEnd > afterStart)
        {
            Delete(afterStart, afterEnd);
        }
        if (beforeEnd > beforeStart)
        {
            Delete(beforeStart, beforeEnd);
        }
        if (_composingStart >= 0 && (afterEnd > afterStart || beforeEnd > beforeStart))
        {
            MarkComposing();
        }
    }

    /// <summary><c>deleteSurroundingTextInCodePoints</c>: as <see cref="DeleteSurroundingText"/>, counting code points.</summary>
    public void DeleteSurroundingTextInCodePoints(int beforeLength, int afterLength)
    {
        int before = 0;
        int position = Local(_selectionStart);
        for (int i = 0; i < beforeLength && position - before > 0; i++)
        {
            before += position - before >= 2 && char.IsSurrogatePair(_text[position - before - 2], _text[position - before - 1]) ? 2 : 1;
        }
        int after = 0;
        int end = Local(_selectionEnd);
        for (int i = 0; i < afterLength && end + after < _text.Length; i++)
        {
            after += end + after + 1 < _text.Length && char.IsSurrogatePair(_text[end + after], _text[end + after + 1]) ? 2 : 1;
        }
        DeleteSurroundingText(before, after);
    }

    /// <summary><c>setSelection</c>.</summary>
    public void SetSelection(int start, int end)
    {
        if (!IsActive)
        {
            return;
        }
        (start, end) = Order(Clamp(start), Clamp(end));
        (_selectionStart, _selectionEnd) = (start, end);
        // GPUI's selection lives inside the marked text; a selection outside it ends the composition.
        if (_composingStart >= 0 && (start < _composingStart || end > _composingEnd))
        {
            ClearComposing();
        }
        Enqueue(new ImeOp(ImeOpKind.Select, start, end));
    }

    public void BeginBatchEdit() => _batchDepth++;

    public void EndBatchEdit()
    {
        if (_batchDepth > 0 && --_batchDepth == 0 && _ops.Count > 0)
        {
            EditsQueued?.Invoke();
        }
    }

    // ---- Foreground side -------------------------------------------------------------------------------------

    /// <summary>
    /// Replays the queued edits on <paramref name="handler"/> (on the foreground executor). Text committed with no
    /// text input focused goes to <paramref name="typeText"/>, as key presses.
    /// </summary>
    public void Apply(IPlatformInputHandler? handler, Action<string> typeText)
    {
        while (_ops.TryDequeue(out ImeOp op))
        {
            if (op.Kind == ImeOpKind.Type)
            {
                typeText(op.Text);
                continue;
            }
            if (handler is null || !handler.QueryAcceptsFocusedTextInput())
            {
                continue;
            }
            switch (op.Kind)
            {
                case ImeOpKind.Replace:
                    handler.ReplaceTextInRange(new Range(op.Start, op.End), op.Text);
                    break;
                case ImeOpKind.ReplaceAndMark:
                    handler.ReplaceAndMarkTextInRange(new Range(op.Start, op.End), op.Text, new Range(op.SelectionStart, op.SelectionEnd));
                    break;
                case ImeOpKind.Unmark:
                    handler.UnmarkText();
                    break;
                case ImeOpKind.Select:
                    handler.SetSelectedTextRange(new Range(op.Start, op.End));
                    break;
                case ImeOpKind.Type:
                    break;
            }
        }
    }

    /// <summary>
    /// Starts a session for a newly focused text input (or ends it, for null): loads the mirror and takes it as what the
    /// input method knows (the <c>EditorInfo</c>'s initial selection).
    /// </summary>
    public void Reset(IPlatformInputHandler? handler)
    {
        _ops.Clear();
        _batchDepth = 0;
        IsActive = handler is not null;
        // A new input session: its input method asks again for what it monitors.
        ExtractedTextMonitor = null;
        MonitorsCursor = false;
        Load(handler);
        _reported = (_selectionStart, _selectionEnd, _composingStart, _composingEnd);
    }

    /// <summary>
    /// Reloads the mirror from <paramref name="handler"/> after edits or input and says what the input method must be
    /// told: <see cref="ImeSyncResult.TextChanged"/> when the text differs from what its own edits made, else
    /// <see cref="ImeSyncResult.SelectionChanged"/> when the selection or composition moved since it was last told.
    /// </summary>
    public ImeSyncResult Sync(IPlatformInputHandler? handler)
    {
        if (_ops.Count > 0 || handler is null)
        {
            return ImeSyncResult.None;
        }
        (string expectedText, int expectedOffset) = (_text, _offset);
        Load(handler);
        if (!Overlaps(expectedText, expectedOffset, _text, _offset))
        {
            _reported = (_selectionStart, _selectionEnd, _composingStart, _composingEnd);
            return ImeSyncResult.TextChanged;
        }
        var state = (_selectionStart, _selectionEnd, _composingStart, _composingEnd);
        if (state == _reported)
        {
            return ImeSyncResult.None;
        }
        _reported = state;
        return ImeSyncResult.SelectionChanged;
    }

    private void Load(IPlatformInputHandler? handler)
    {
        if (handler?.SelectedTextRange() is not { } selection)
        {
            (_text, _offset, _selectionStart, _selectionEnd) = ("", 0, 0, 0);
            ClearComposing();
            return;
        }
        (int start, int end) = Order(selection.Range.Start.Value, selection.Range.End.Value);
        int from = Math.Max(0, start - WindowRadius);
        int to = end + WindowRadius;
        if (handler.TextInputEditableRange() is { } editable)
        {
            from = Math.Max(from, editable.Start.Value);
            to = Math.Min(to, editable.End.Value);
        }
        string? text = handler.TextForRange(new Range(from, Math.Max(from, to)), out Range adjusted);
        _text = text ?? "";
        _offset = text is null ? start : adjusted.Start.Value;
        _selectionStart = Clamp(start);
        _selectionEnd = Clamp(end);
        if (handler.MarkedTextRange() is { } marked)
        {
            (_composingStart, _composingEnd) = Order(Clamp(marked.Start.Value), Clamp(marked.End.Value));
        }
        else
        {
            ClearComposing();
        }
    }

    /// <summary>Whether two windows of the document agree where they overlap.</summary>
    private static bool Overlaps(string a, int aOffset, string b, int bOffset)
    {
        int start = Math.Max(aOffset, bOffset);
        int end = Math.Min(aOffset + a.Length, bOffset + b.Length);
        if (end <= start)
        {
            return a.Length == 0 && b.Length == 0;
        }
        if (!a.AsSpan(start - aOffset, end - start).SequenceEqual(b.AsSpan(start - bOffset, end - start)))
        {
            return false;
        }
        // A window that holds the whole document (short fields) must also keep its length.
        bool whole = aOffset == 0 && bOffset == 0 && a.Length < WindowRadius && b.Length < WindowRadius;
        return !whole || a.Length == b.Length;
    }

    /// <summary>Marks the composing region again, or ends it when the selection left it (GPUI keeps the selection inside).</summary>
    private void MarkComposing()
    {
        if (_selectionStart < _composingStart || _selectionEnd > _composingEnd)
        {
            ClearComposing();
            Enqueue(new ImeOp(ImeOpKind.Unmark, 0, 0));
            return;
        }
        string text = _text[Local(_composingStart)..Local(_composingEnd)];
        Enqueue(new ImeOp(ImeOpKind.ReplaceAndMark, _composingStart, _composingEnd, text,
            _selectionStart - _composingStart, _selectionEnd - _composingStart));
    }

    private void Delete(int start, int end)
    {
        ReplaceMirror(start, end, "");
        Enqueue(new ImeOp(ImeOpKind.Replace, start, end));
    }

    /// <summary>Replaces document <c>[start, end)</c> in the mirror and shifts the offsets after it.</summary>
    private void ReplaceMirror(int start, int end, string text)
    {
        (start, end) = Order(Clamp(start), Clamp(end));
        _text = string.Concat(_text.AsSpan(0, Local(start)), text, _text.AsSpan(Local(end)));
        int delta = text.Length - (end - start);
        _selectionStart = Shift(_selectionStart, start, end, delta);
        _selectionEnd = Shift(_selectionEnd, start, end, delta);
        if (_composingStart >= 0)
        {
            _composingStart = Shift(_composingStart, start, end, delta);
            _composingEnd = Shift(_composingEnd, start, end, delta);
        }
    }

    private static int Shift(int position, int start, int end, int delta) =>
        position >= end ? position + delta : position > start ? start : position;

    /// <summary>Android's <c>newCursorPosition</c>: above zero, relative to the end of the new text, less one; else to its start.</summary>
    private int Cursor(int start, int length, int newCursorPosition) =>
        Clamp(newCursorPosition > 0 ? start + length + newCursorPosition - 1 : start + newCursorPosition);

    private void ClearComposing() => (_composingStart, _composingEnd) = (-1, -1);

    private int Local(int position) => Math.Clamp(position - _offset, 0, _text.Length);

    private int Clamp(int position) => Math.Clamp(position, _offset, _offset + _text.Length);

    private static (int, int) Order(int a, int b) => a <= b ? (a, b) : (b, a);

    private void Enqueue(ImeOp op)
    {
        _ops.Enqueue(op);
        if (_batchDepth == 0 && _ops.Count == 1)
        {
            EditsQueued?.Invoke();
        }
    }
}
