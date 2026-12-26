namespace Gpui.Samples.DatabaseExplorer;

public sealed record EditorBackspace : IAction;
public sealed record EditorDelete : IAction;
public sealed record EditorLeft : IAction;
public sealed record EditorRight : IAction;
public sealed record EditorUp : IAction;
public sealed record EditorDown : IAction;
public sealed record EditorSelectLeft : IAction;
public sealed record EditorSelectRight : IAction;
public sealed record EditorSelectUp : IAction;
public sealed record EditorSelectDown : IAction;
public sealed record EditorWordLeft : IAction;
public sealed record EditorWordRight : IAction;
public sealed record EditorSelectWordLeft : IAction;
public sealed record EditorSelectWordRight : IAction;
public sealed record EditorLineStart : IAction;
public sealed record EditorLineEnd : IAction;
public sealed record EditorSelectLineStart : IAction;
public sealed record EditorSelectLineEnd : IAction;
public sealed record EditorDocumentStart : IAction;
public sealed record EditorDocumentEnd : IAction;
public sealed record EditorSelectAll : IAction;
public sealed record EditorNewline : IAction;
public sealed record EditorTab : IAction;
public sealed record EditorCopy : IAction;
public sealed record EditorCut : IAction;
public sealed record EditorPaste : IAction;
public sealed record EditorUndo : IAction;
public sealed record EditorRedo : IAction;

/// <summary>Whether the editor is the multi-line SQL editor or a single-line field.</summary>
public enum EditorMode : byte
{
    /// <summary>Multi-line, SQL highlighting, line numbers.</summary>
    Sql,
    /// <summary>One line, plain text; Enter submits.</summary>
    SingleLine,
}

/// <summary>Raised by a single-line editor when Enter is pressed.</summary>
public sealed record EditorSubmitted(string Text);

/// <summary>
/// A code editor view over a <see cref="TextBuffer"/>: the query editor (multi-line, SQL highlighting, line-number
/// gutter, vertical scrolling) and, in <see cref="EditorMode.SingleLine"/>, the path field. Text arrives through the
/// platform input handler (so IMEs work); editing keys are actions bound in the <c>CodeEditor</c> key context.
/// </summary>
public sealed class CodeEditor : IRender<CodeEditor>, IEntityInputHandler<CodeEditor>, IEventEmitter<EditorSubmitted>
{
    public const string KeyContext = "CodeEditor";

    public CodeEditor(FocusHandle focusHandle, EditorMode mode, string text = "", string placeholder = "")
    {
        FocusHandle = focusHandle;
        Mode = mode;
        Buffer = new TextBuffer(text);
        Placeholder = placeholder;
    }

    public FocusHandle FocusHandle { get; }
    public EditorMode Mode { get; }
    public TextBuffer Buffer { get; }
    public string Placeholder { get; set; }

    /// <summary>The platform IME's composition range, if any.</summary>
    public Range? MarkedRange { get; private set; }

    /// <summary>How far the text is scrolled up (multi-line) or left (single-line), in pixels.</summary>
    public float ScrollY { get; private set; }
    public float ScrollX { get; private set; }

    // Layout of the last frame, for mouse hit-testing and the input handler.
    internal Bounds<Pixels> TextBounds;
    internal float LineHeightPx = 18;
    internal readonly List<ShapedLine?> Lines = [];
    internal bool ScrollToCaret;
    private bool _selecting;

    public string Text => Buffer.Text;

    /// <summary>Replaces the text (undoable) and puts the caret at its end.</summary>
    public void SetText(string text, Context<CodeEditor> cx)
    {
        Buffer.SetText(text);
        MarkedRange = null;
        ScrollToCaret = true;
        cx.Notify();
    }

    private void Edited(Context<CodeEditor> cx)
    {
        MarkedRange = null;
        ScrollToCaret = true;
        cx.Notify();
    }

    private void Moved(Context<CodeEditor> cx)
    {
        ScrollToCaret = true;
        cx.Notify();
    }

    // ---- Mouse --------------------------------------------------------------------------------------

    /// <summary>The text offset under a window position, from the last painted layout.</summary>
    public int OffsetForPosition(Point<Pixels> position)
    {
        if (Buffer.Text.Length == 0)
        {
            return 0;
        }
        float y = position.Y.Value - TextBounds.Top.Value + ScrollY;
        int line = Math.Clamp((int)MathF.Floor(y / LineHeightPx), 0, Buffer.LineCount - 1);
        if (y < 0)
        {
            return 0;
        }
        if (line >= Buffer.LineCount - 1 && y > Buffer.LineCount * LineHeightPx)
        {
            return Buffer.Text.Length;
        }
        float x = position.X.Value - TextBounds.Left.Value + ScrollX;
        ShapedLine? shaped = line < Lines.Count ? Lines[line] : null;
        int column = shaped is null ? 0 : shaped.Layout.ClosestIndexForX(Px(Math.Max(0, x)));
        return Buffer.Offset(line, column);
    }

    private void OnMouseDown(MouseDownEvent e, Window window, Context<CodeEditor> cx)
    {
        window.Focus(FocusHandle);
        int offset = OffsetForPosition(e.Position);
        switch (e.ClickCount)
        {
            case 2:
                Buffer.SelectWordAt(offset);
                break;
            case >= 3:
                Buffer.SelectLineAt(offset);
                break;
            default:
                Buffer.MoveTo(offset, e.Modifiers.Has(Modifiers.Shift) ? SelectionMode.Extend : SelectionMode.Move);
                _selecting = true;
                break;
        }
        cx.Notify();
    }

    private void OnMouseMove(MouseMoveEvent e, Context<CodeEditor> cx)
    {
        if (_selecting && e.Dragging)
        {
            Buffer.MoveTo(OffsetForPosition(e.Position), SelectionMode.Extend);
            Moved(cx);
        }
    }

    private void OnScroll(ScrollWheelEvent e, Context<CodeEditor> cx)
    {
        Point<Pixels> delta = e.Delta.PixelDelta(Px(LineHeightPx));
        if (Mode == EditorMode.SingleLine)
        {
            return;
        }
        float max = MaxScrollY;
        float next = Math.Clamp(ScrollY - delta.Y.Value, 0, max);
        if (next != ScrollY)
        {
            ScrollY = next;
            cx.Notify();
        }
    }

    internal float MaxScrollY => Math.Max(0, (Buffer.LineCount * LineHeightPx) - TextBounds.Size.Height.Value + (LineHeightPx * 0.5f));

    /// <summary>Scrolls so the caret is inside the viewport (called while painting, after a move).</summary>
    internal void RevealCaret(float viewportWidth, float viewportHeight, float caretX)
    {
        ScrollToCaret = false;
        if (Mode == EditorMode.Sql)
        {
            int line = Buffer.LineOf(Buffer.Head);
            float top = line * LineHeightPx, bottom = top + LineHeightPx;
            if (top < ScrollY)
            {
                ScrollY = top;
            }
            else if (bottom > ScrollY + viewportHeight)
            {
                ScrollY = bottom - viewportHeight;
            }
            ScrollY = Math.Clamp(ScrollY, 0, Math.Max(0, MaxScrollY));
        }
        if (caretX < ScrollX)
        {
            ScrollX = Math.Max(0, caretX - 24);
        }
        else if (caretX > ScrollX + viewportWidth - 4)
        {
            ScrollX = caretX - viewportWidth + 24;
        }
    }

    // ---- Clipboard ----------------------------------------------------------------------------------

    private void OnCopy(Context<CodeEditor> cx)
    {
        if (Buffer.HasSelection)
        {
            cx.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(Buffer.SelectedText));
        }
    }

    private void OnCut(Context<CodeEditor> cx)
    {
        if (Buffer.HasSelection)
        {
            cx.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(Buffer.SelectedText));
            Buffer.Insert("");
            Edited(cx);
        }
    }

    private void OnPaste(Context<CodeEditor> cx)
    {
        if (cx.App.ReadClipboard(ClipboardKind.Standard) is { } item)
        {
            Buffer.Insert(Mode == EditorMode.SingleLine ? item.Text.ReplaceLineEndings(" ") : item.Text);
            Edited(cx);
        }
    }

    private void OnNewline(Context<CodeEditor> cx)
    {
        if (Mode == EditorMode.SingleLine)
        {
            cx.Emit(new EditorSubmitted(Buffer.Text));
            return;
        }
        Buffer.InsertNewline();
        Edited(cx);
    }

    // ---- IEntityInputHandler ------------------------------------------------------------------------

    private Range Clamp(Range range)
    {
        int start = Math.Clamp(range.Start.Value, 0, Buffer.Text.Length);
        return new Range(start, Math.Clamp(range.End.Value, start, Buffer.Text.Length));
    }

    public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<CodeEditor> cx)
    {
        Range clamped = Clamp(range);
        adjustedRange = clamped;
        return Buffer.Text[clamped];
    }

    public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<CodeEditor> cx) =>
        new Utf16Selection(new Range(Buffer.SelectionStart, Buffer.SelectionEnd), Buffer.Head < Buffer.Anchor);

    public Range? MarkedTextRange(Window window, Context<CodeEditor> cx) => MarkedRange;

    public void UnmarkText(Window window, Context<CodeEditor> cx)
    {
        MarkedRange = null;
        cx.Notify();
    }

    public void ReplaceTextInRange(Range? range, string text, Window window, Context<CodeEditor> cx)
    {
        if (Mode == EditorMode.SingleLine)
        {
            text = text.ReplaceLineEndings(" ");
        }
        Buffer.Insert(text, range is { } r ? Clamp(r) : MarkedRange);
        Edited(cx);
    }

    public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<CodeEditor> cx)
    {
        Range target = range is { } r ? Clamp(r) : MarkedRange ?? new Range(Buffer.SelectionStart, Buffer.SelectionEnd);
        int start = target.Start.Value;
        Buffer.Insert(newText, target);
        MarkedRange = newText.Length > 0 ? new Range(start, start + newText.Length) : null;
        if (newSelectedRange is { } selected)
        {
            Buffer.Select(start + Math.Min(selected.Start.Value, newText.Length), start + Math.Min(selected.End.Value, newText.Length));
        }
        ScrollToCaret = true;
        cx.Notify();
    }

    public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<CodeEditor> cx)
    {
        Range range = Clamp(rangeUtf16);
        (int line, int column) = Buffer.Position(range.Start.Value);
        if (line >= Lines.Count || Lines[line] is not { } shaped)
        {
            return null;
        }
        float x = TextBounds.Left.Value - ScrollX + shaped.Layout.XForIndex(column).Value;
        float y = TextBounds.Top.Value - ScrollY + (line * LineHeightPx);
        return new Bounds<Pixels>(new Point<Pixels>(Px(x), Px(y)), new Size<Pixels>(Px(2), Px(LineHeightPx)));
    }

    public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<CodeEditor> cx) => OffsetForPosition(point);

    // ---- Layout cache --------------------------------------------------------------------------------

    private readonly List<SqlToken> _tokens = [];
    private readonly List<ShapedLine?> _numbers = [];
    private readonly List<ShapedLine?> _currentNumbers = [];
    private ShapedLine? _placeholder;
    private int _cacheVersion = -1;
    private Theme? _cacheTheme;

    /// <summary>Drops shaped lines when the text or theme changed since they were shaped.</summary>
    internal void EnsureLayoutCache(Theme theme)
    {
        if (_cacheVersion == Buffer.Version && ReferenceEquals(_cacheTheme, theme))
        {
            return;
        }
        if (!ReferenceEquals(_cacheTheme, theme))
        {
            _numbers.Clear();
            _currentNumbers.Clear();
            _placeholder = null;
        }
        _cacheVersion = Buffer.Version;
        _cacheTheme = theme;
        _tokens.Clear();
        if (Mode == EditorMode.Sql)
        {
            SqlTokenizer.Tokenize(Buffer.Text, _tokens);
        }
        Lines.Clear();
        for (int i = 0; i < Buffer.LineCount; i++)
        {
            Lines.Add(null);
        }
    }

    /// <summary>The color a token kind is painted in.</summary>
    public static Hsla TokenColor(SqlTokenKind kind, Theme theme) => kind switch
    {
        SqlTokenKind.Keyword => theme.Purple,
        SqlTokenKind.Function => theme.Teal,
        SqlTokenKind.String => theme.Red,
        SqlTokenKind.Number => theme.Blue,
        SqlTokenKind.Comment => theme.SecondaryText,
        SqlTokenKind.Parameter => theme.Orange,
        SqlTokenKind.QuotedIdentifier => theme.Text,
        SqlTokenKind.Identifier => theme.Text,
        SqlTokenKind.Operator => theme.SecondaryText,
        SqlTokenKind.Punctuation => theme.SecondaryText,
        SqlTokenKind.Whitespace => theme.Text,
    };

    /// <summary>Line <paramref name="line"/>, highlighted and shaped (cached until the text or theme changes).</summary>
    internal ShapedLine ShapedLine(int line, Font font, Theme theme, App cx)
    {
        if (Lines[line] is { } cached)
        {
            return cached;
        }
        int start = Buffer.LineStart(line), end = Buffer.LineEnd(line);
        string text = Buffer.Text[start..end];
        List<TextRun> runs = [];
        if (Mode == EditorMode.Sql && text.Length > 0)
        {
            int index = FirstTokenAt(start);
            int position = start;
            while (position < end && index < _tokens.Count)
            {
                SqlToken token = _tokens[index];
                int runEnd = Math.Min(token.End, end);
                if (runEnd > position)
                {
                    Hsla color = TokenColor(token.Kind, theme);
                    Font runFont = token.Kind == SqlTokenKind.Keyword ? font with { Weight = FontWeight.Medium } : token.Kind == SqlTokenKind.Comment ? font with { Style = FontStyle.Italic } : font;
                    if (runs.Count > 0 && runs[^1].Color == color && runs[^1].Font == runFont)
                    {
                        runs[^1] = runs[^1] with { Length = runs[^1].Length + (runEnd - position) };
                    }
                    else
                    {
                        runs.Add(new TextRun(runEnd - position, runFont, color, null, null, null));
                    }
                    position = runEnd;
                }
                index++;
            }
        }
        else
        {
            runs.Add(new TextRun(text.Length, font, theme.Text, null, null, null));
        }
        ShapedLine shaped = cx.TextSystem.ShapeLine(text, Px(CodeEditorElement.FontSize), [.. runs]);
        Lines[line] = shaped;
        return shaped;
    }

    private int FirstTokenAt(int offset)
    {
        int lo = 0, hi = _tokens.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_tokens[mid].End <= offset)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        return lo;
    }

    internal ShapedLine LineNumber(int line, Font font, Theme theme, Hsla color, App cx)
    {
        List<ShapedLine?> cache = color == theme.TertiaryText ? _numbers : _currentNumbers;
        while (cache.Count <= line)
        {
            cache.Add(null);
        }
        if (cache[line] is { } cached)
        {
            return cached;
        }
        string text = (line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        ShapedLine shaped = cx.TextSystem.ShapeLine(text, Px(CodeEditorElement.FontSize - 1), [new TextRun(text.Length, font, color, null, null, null)]);
        cache[line] = shaped;
        return shaped;
    }

    internal ShapedLine PlaceholderLine(Font font, Theme theme, App cx) =>
        _placeholder is { } cached && cached.Text == Placeholder
            ? cached
            : _placeholder = cx.TextSystem.ShapeLine(Placeholder, Px(CodeEditorElement.FontSize), [new TextRun(Placeholder.Length, font, theme.TertiaryText, null, null, null)]);

    // ---- Render -------------------------------------------------------------------------------------

    public IIntoElement Render(Window window, Context<CodeEditor> cx)
    {
        Theme theme = Theme.For(window);
        return Div()
            .WithId("code-editor")
            .KeyContext(KeyContext)
            .TrackFocus(FocusHandle)
            .Flex()
            .FlexCol()
            .SizeFull()
            .OverflowHidden()
            .Cursor(CursorStyle.IBeam)
            .OnAction(cx.Listener<EditorBackspace>((v, _, _, c) => { v.Buffer.Backspace(); v.Edited(c); }))
            .OnAction(cx.Listener<EditorDelete>((v, _, _, c) => { v.Buffer.Delete(); v.Edited(c); }))
            .OnAction(cx.Listener<EditorLeft>((v, _, _, c) => { v.Buffer.MoveLeft(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorRight>((v, _, _, c) => { v.Buffer.MoveRight(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorUp>((v, _, _, c) => { v.Buffer.MoveUp(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorDown>((v, _, _, c) => { v.Buffer.MoveDown(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorSelectLeft>((v, _, _, c) => { v.Buffer.MoveLeft(SelectionMode.Extend); v.Moved(c); }))
            .OnAction(cx.Listener<EditorSelectRight>((v, _, _, c) => { v.Buffer.MoveRight(SelectionMode.Extend); v.Moved(c); }))
            .OnAction(cx.Listener<EditorSelectUp>((v, _, _, c) => { v.Buffer.MoveUp(SelectionMode.Extend); v.Moved(c); }))
            .OnAction(cx.Listener<EditorSelectDown>((v, _, _, c) => { v.Buffer.MoveDown(SelectionMode.Extend); v.Moved(c); }))
            .OnAction(cx.Listener<EditorWordLeft>((v, _, _, c) => { v.Buffer.MoveWordLeft(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorWordRight>((v, _, _, c) => { v.Buffer.MoveWordRight(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorSelectWordLeft>((v, _, _, c) => { v.Buffer.MoveWordLeft(SelectionMode.Extend); v.Moved(c); }))
            .OnAction(cx.Listener<EditorSelectWordRight>((v, _, _, c) => { v.Buffer.MoveWordRight(SelectionMode.Extend); v.Moved(c); }))
            .OnAction(cx.Listener<EditorLineStart>((v, _, _, c) => { v.Buffer.MoveLineStart(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorLineEnd>((v, _, _, c) => { v.Buffer.MoveLineEnd(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorSelectLineStart>((v, _, _, c) => { v.Buffer.MoveLineStart(SelectionMode.Extend); v.Moved(c); }))
            .OnAction(cx.Listener<EditorSelectLineEnd>((v, _, _, c) => { v.Buffer.MoveLineEnd(SelectionMode.Extend); v.Moved(c); }))
            .OnAction(cx.Listener<EditorDocumentStart>((v, _, _, c) => { v.Buffer.MoveDocumentStart(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorDocumentEnd>((v, _, _, c) => { v.Buffer.MoveDocumentEnd(SelectionMode.Move); v.Moved(c); }))
            .OnAction(cx.Listener<EditorSelectAll>((v, _, _, c) => { v.Buffer.SelectAll(); c.Notify(); }))
            .OnAction(cx.Listener<EditorNewline>((v, _, _, c) => v.OnNewline(c)))
            .OnAction(cx.Listener<EditorTab>((v, _, w, c) =>
            {
                if (v.Mode == EditorMode.Sql)
                {
                    v.Buffer.InsertTab();
                    v.Edited(c);
                }
                else
                {
                    w.FocusNext();
                }
            }))
            .OnAction(cx.Listener<EditorCopy>((v, _, _, c) => v.OnCopy(c)))
            .OnAction(cx.Listener<EditorCut>((v, _, _, c) => v.OnCut(c)))
            .OnAction(cx.Listener<EditorPaste>((v, _, _, c) => v.OnPaste(c)))
            .OnAction(cx.Listener<EditorUndo>((v, _, _, c) => { if (v.Buffer.Undo()) { v.Edited(c); } }))
            .OnAction(cx.Listener<EditorRedo>((v, _, _, c) => { if (v.Buffer.Redo()) { v.Edited(c); } }))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) => v.OnMouseDown(e, w, c)))
            .OnMouseUp(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => v._selecting = false))
            .OnMouseUpOut(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => v._selecting = false))
            .OnMouseMove(cx.Listener<MouseMoveEvent>((v, e, _, c) => v.OnMouseMove(e, c)))
            .OnScrollWheel(cx.Listener<ScrollWheelEvent>((v, e, _, c) => v.OnScroll(e, c)))
            .Child(new CodeEditorElement(cx.Entity, theme));
    }

    /// <summary>The editing keys, bound in the <see cref="KeyContext"/> context.</summary>
    public static void BindKeys(App cx)
    {
        string c = KeyContext;
        cx.BindKeys(
            KeyBinding.Create("backspace", new EditorBackspace(), c),
            KeyBinding.Create("shift-backspace", new EditorBackspace(), c),
            KeyBinding.Create("delete", new EditorDelete(), c),
            KeyBinding.Create("left", new EditorLeft(), c),
            KeyBinding.Create("right", new EditorRight(), c),
            KeyBinding.Create("up", new EditorUp(), c),
            KeyBinding.Create("down", new EditorDown(), c),
            KeyBinding.Create("shift-left", new EditorSelectLeft(), c),
            KeyBinding.Create("shift-right", new EditorSelectRight(), c),
            KeyBinding.Create("shift-up", new EditorSelectUp(), c),
            KeyBinding.Create("shift-down", new EditorSelectDown(), c),
            KeyBinding.Create("home", new EditorLineStart(), c),
            KeyBinding.Create("end", new EditorLineEnd(), c),
            KeyBinding.Create("shift-home", new EditorSelectLineStart(), c),
            KeyBinding.Create("shift-end", new EditorSelectLineEnd(), c),
            KeyBinding.Create("secondary-home", new EditorDocumentStart(), c),
            KeyBinding.Create("secondary-end", new EditorDocumentEnd(), c),
            KeyBinding.Create("secondary-a", new EditorSelectAll(), c),
            KeyBinding.Create("secondary-c", new EditorCopy(), c),
            KeyBinding.Create("secondary-x", new EditorCut(), c),
            KeyBinding.Create("secondary-v", new EditorPaste(), c),
            KeyBinding.Create("secondary-z", new EditorUndo(), c),
            KeyBinding.Create("secondary-shift-z", new EditorRedo(), c),
            KeyBinding.Create("enter", new EditorNewline(), c),
            KeyBinding.Create("tab", new EditorTab(), c));
        if (OperatingSystem.IsMacOS())
        {
            cx.BindKeys(
                KeyBinding.Create("alt-left", new EditorWordLeft(), c),
                KeyBinding.Create("alt-right", new EditorWordRight(), c),
                KeyBinding.Create("alt-shift-left", new EditorSelectWordLeft(), c),
                KeyBinding.Create("alt-shift-right", new EditorSelectWordRight(), c),
                KeyBinding.Create("cmd-left", new EditorLineStart(), c),
                KeyBinding.Create("cmd-right", new EditorLineEnd(), c),
                KeyBinding.Create("cmd-shift-left", new EditorSelectLineStart(), c),
                KeyBinding.Create("cmd-shift-right", new EditorSelectLineEnd(), c),
                KeyBinding.Create("cmd-up", new EditorDocumentStart(), c),
                KeyBinding.Create("cmd-down", new EditorDocumentEnd(), c),
                KeyBinding.Create("alt-backspace", new EditorBackspace(), c));
        }
        else
        {
            cx.BindKeys(
                KeyBinding.Create("ctrl-left", new EditorWordLeft(), c),
                KeyBinding.Create("ctrl-right", new EditorWordRight(), c),
                KeyBinding.Create("ctrl-shift-left", new EditorSelectWordLeft(), c),
                KeyBinding.Create("ctrl-shift-right", new EditorSelectWordRight(), c),
                KeyBinding.Create("ctrl-y", new EditorRedo(), c));
        }
    }
}
