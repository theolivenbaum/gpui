using System.Globalization;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>Whether a cursor move extends the selection.</summary>
public enum SelectionMode : byte
{
    Move,
    Extend,
}

/// <summary>
/// The query editor's text and selection: a multi-line string, a caret (<see cref="Head"/>) and a selection anchor
/// (<see cref="Anchor"/>), with the edits and moves a code editor needs. Offsets are UTF-16 code units; moves step
/// over grapheme clusters. Pure model, no UI: the editor view renders it and maps keys to these calls.
/// </summary>
public sealed class TextBuffer
{
    public const string Indent = "  ";

    private readonly List<int> _lineStarts = [0];
    private readonly Stack<(string Text, int Anchor, int Head)> _undo = new();
    private readonly Stack<(string Text, int Anchor, int Head)> _redo = new();
    /// <summary>The column vertical moves aim for (the column the caret had before moving through shorter lines).</summary>
    private int? _goalColumn;

    public TextBuffer(string text = "")
    {
        Text = text;
        RebuildLines();
        Anchor = Head = text.Length;
    }

    public string Text { get; private set; }

    /// <summary>Bumped on every text change (for caches keyed on the text).</summary>
    public int Version { get; private set; }

    /// <summary>The fixed end of the selection.</summary>
    public int Anchor { get; private set; }

    /// <summary>The caret: the moving end of the selection.</summary>
    public int Head { get; private set; }

    public int SelectionStart => Math.Min(Anchor, Head);
    public int SelectionEnd => Math.Max(Anchor, Head);
    public bool HasSelection => Anchor != Head;
    public string SelectedText => Text[SelectionStart..SelectionEnd];

    public int LineCount => _lineStarts.Count;

    public int LineStart(int line) => _lineStarts[line];

    /// <summary>The end of <paramref name="line"/>, before its newline.</summary>
    public int LineEnd(int line) => line + 1 < _lineStarts.Count ? _lineStarts[line + 1] - 1 : Text.Length;

    public ReadOnlySpan<char> LineText(int line) => Text.AsSpan(LineStart(line), LineEnd(line) - LineStart(line));

    /// <summary>The line containing <paramref name="offset"/>.</summary>
    public int LineOf(int offset)
    {
        int index = _lineStarts.BinarySearch(offset);
        return index >= 0 ? index : ~index - 1;
    }

    /// <summary>(line, column) of <paramref name="offset"/>, both zero-based.</summary>
    public (int Line, int Column) Position(int offset)
    {
        int line = LineOf(offset);
        return (line, offset - _lineStarts[line]);
    }

    public int Offset(int line, int column)
    {
        line = Math.Clamp(line, 0, LineCount - 1);
        return LineStart(line) + Math.Clamp(column, 0, LineEnd(line) - LineStart(line));
    }

    // ---- Selection -------------------------------------------------------------------------------

    public void Select(int anchor, int head)
    {
        Anchor = Math.Clamp(anchor, 0, Text.Length);
        Head = Math.Clamp(head, 0, Text.Length);
        _goalColumn = null;
    }

    public void SelectAll() => Select(0, Text.Length);

    /// <summary>Moves the caret to <paramref name="offset"/>, extending the selection or collapsing it.</summary>
    public void MoveTo(int offset, SelectionMode mode)
    {
        Head = Math.Clamp(offset, 0, Text.Length);
        if (mode == SelectionMode.Move)
        {
            Anchor = Head;
        }
        _goalColumn = null;
    }

    public void MoveLeft(SelectionMode mode)
    {
        if (mode == SelectionMode.Move && HasSelection)
        {
            MoveTo(SelectionStart, mode);
            return;
        }
        MoveTo(PreviousBoundary(Head), mode);
    }

    public void MoveRight(SelectionMode mode)
    {
        if (mode == SelectionMode.Move && HasSelection)
        {
            MoveTo(SelectionEnd, mode);
            return;
        }
        MoveTo(NextBoundary(Head), mode);
    }

    public void MoveWordLeft(SelectionMode mode) => MoveTo(PreviousWordStart(Head), mode);

    public void MoveWordRight(SelectionMode mode) => MoveTo(NextWordEnd(Head), mode);

    public void MoveUp(SelectionMode mode) => MoveVertically(-1, mode);

    public void MoveDown(SelectionMode mode) => MoveVertically(1, mode);

    /// <summary>Moves by <paramref name="lines"/>; past the first or last line the caret goes to the text's start or end.</summary>
    public void MoveVertically(int lines, SelectionMode mode)
    {
        (int line, int column) = Position(Head);
        int goal = _goalColumn ?? column;
        int target = line + lines;
        int offset = target < 0 ? 0 : target >= LineCount ? Text.Length : Offset(target, goal);
        MoveTo(offset, mode);
        _goalColumn = target < 0 || target >= LineCount ? null : goal;
    }

    /// <summary>Home goes to the first non-blank character, then to the line start (as code editors do).</summary>
    public void MoveLineStart(SelectionMode mode)
    {
        int line = LineOf(Head);
        int start = LineStart(line);
        int firstNonBlank = start;
        while (firstNonBlank < LineEnd(line) && Text[firstNonBlank] is ' ' or '\t')
        {
            firstNonBlank++;
        }
        MoveTo(Head == firstNonBlank ? start : firstNonBlank, mode);
    }

    public void MoveLineEnd(SelectionMode mode) => MoveTo(LineEnd(LineOf(Head)), mode);

    public void MoveDocumentStart(SelectionMode mode) => MoveTo(0, mode);

    public void MoveDocumentEnd(SelectionMode mode) => MoveTo(Text.Length, mode);

    /// <summary>Selects the word at <paramref name="offset"/> (double-click).</summary>
    public void SelectWordAt(int offset)
    {
        int start = Math.Clamp(offset, 0, Text.Length), end = start;
        while (start > 0 && IsWordChar(Text[start - 1]))
        {
            start--;
        }
        while (end < Text.Length && IsWordChar(Text[end]))
        {
            end++;
        }
        Select(start, end);
    }

    /// <summary>Selects the whole line at <paramref name="offset"/>, including its newline (triple-click).</summary>
    public void SelectLineAt(int offset)
    {
        int line = LineOf(Math.Clamp(offset, 0, Text.Length));
        Select(LineStart(line), line + 1 < LineCount ? LineStart(line + 1) : Text.Length);
    }

    // ---- Edits -----------------------------------------------------------------------------------

    /// <summary>Replaces the selection (or <paramref name="range"/>) with <paramref name="text"/>; the caret ends after it.</summary>
    public void Insert(string text, Range? range = null)
    {
        int start = range?.Start.Value ?? SelectionStart, end = range?.End.Value ?? SelectionEnd;
        start = Math.Clamp(start, 0, Text.Length);
        end = Math.Clamp(end, start, Text.Length);
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (start == end && text.Length == 0)
        {
            return;
        }
        PushUndo();
        Text = string.Concat(Text.AsSpan(0, start), text, Text.AsSpan(end));
        RebuildLines();
        Anchor = Head = start + text.Length;
        _goalColumn = null;
    }

    /// <summary>Inserts a newline that keeps the current line's indentation.</summary>
    public void InsertNewline()
    {
        ReadOnlySpan<char> line = LineText(LineOf(SelectionStart));
        int indent = 0;
        while (indent < line.Length && line[indent] is ' ' or '\t')
        {
            indent++;
        }
        int column = SelectionStart - LineStart(LineOf(SelectionStart));
        Insert("\n" + line[..Math.Min(indent, column)].ToString());
    }

    public void InsertTab() => Insert(Indent);

    public void Backspace()
    {
        if (!HasSelection)
        {
            if (Head == 0)
            {
                return;
            }
            Anchor = PreviousBoundary(Head);
        }
        Insert("");
    }

    public void Delete()
    {
        if (!HasSelection)
        {
            if (Head == Text.Length)
            {
                return;
            }
            Anchor = NextBoundary(Head);
        }
        Insert("");
    }

    /// <summary>Replaces the whole text (e.g. opening a table's query); undoable.</summary>
    public void SetText(string text)
    {
        Select(0, Text.Length);
        Insert(text);
    }

    public bool Undo() => Restore(_undo, _redo);

    public bool Redo() => Restore(_redo, _undo);

    private bool Restore(Stack<(string Text, int Anchor, int Head)> from, Stack<(string Text, int Anchor, int Head)> to)
    {
        if (!from.TryPop(out (string Text, int Anchor, int Head) state))
        {
            return false;
        }
        to.Push((Text, Anchor, Head));
        Text = state.Text;
        RebuildLines();
        Select(state.Anchor, state.Head);
        return true;
    }

    private void PushUndo()
    {
        _undo.Push((Text, Anchor, Head));
        _redo.Clear();
        if (_undo.Count > 500)
        {
            // Drop the oldest state: rebuild without it (rare, so the copy is fine).
            (string, int, int)[] states = [.. _undo];
            _undo.Clear();
            for (int i = states.Length - 2; i >= 0; i--)
            {
                _undo.Push(states[i]);
            }
        }
    }

    private void RebuildLines()
    {
        _lineStarts.Clear();
        _lineStarts.Add(0);
        for (int i = 0; i < Text.Length; i++)
        {
            if (Text[i] == '\n')
            {
                _lineStarts.Add(i + 1);
            }
        }
        Version++;
    }

    // ---- Boundaries --------------------------------------------------------------------------------

    public int PreviousBoundary(int offset)
    {
        if (offset <= 0)
        {
            return 0;
        }
        // Step back within the line by grapheme clusters; a newline is its own boundary.
        int lineStart = LineStart(LineOf(offset - 1));
        int previous = lineStart;
        for (int index = lineStart; index < offset; index += StringInfo.GetNextTextElementLength(Text, index))
        {
            previous = index;
        }
        return previous;
    }

    public int NextBoundary(int offset) =>
        offset >= Text.Length ? Text.Length : offset + Math.Max(1, StringInfo.GetNextTextElementLength(Text, offset));

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private int PreviousWordStart(int offset)
    {
        int i = offset;
        while (i > 0 && !IsWordChar(Text[i - 1]))
        {
            i--;
        }
        while (i > 0 && IsWordChar(Text[i - 1]))
        {
            i--;
        }
        return i;
    }

    private int NextWordEnd(int offset)
    {
        int i = offset;
        while (i < Text.Length && !IsWordChar(Text[i]))
        {
            i++;
        }
        while (i < Text.Length && IsWordChar(Text[i]))
        {
            i++;
        }
        return i;
    }
}
