// Port of crates/gpui/examples/view_example/example_editor.rs.
//
// `Editor` — the workhorse entity. It owns the cursor, blink, focus, keyboard handling, and the specialized
// text-shaping renderer. The *text itself* lives in a shared `Entity<StringBuilder>` (Rust's `Entity<String>`)
// it's handed at construction, so the value is readable/writable from outside while the editing machinery
// stays in here.
//
// Differences from Rust: offsets are UTF-16 code units (C# strings), so "a char boundary" means "not inside a
// surrogate pair" and the UTF-8 ⇄ UTF-16 conversions are the identity; cursor movement still steps over
// grapheme clusters. Dropping a Rust `Task` cancels it; here a restarted blink loop retires the previous
// one through `_blinkEpoch`.
using System.Globalization;
using System.Text;

namespace Gpui.Examples.ViewExample;

public sealed class Editor : IRender<Editor>, IEntityInputHandler<Editor>
{
    /// <summary>How long the cursor stays on or off.</summary>
    public static readonly TimeSpan BlinkInterval = TimeSpan.FromMilliseconds(500);

    private int _blinkEpoch;
    private readonly List<Subscription> _subscriptions = [];

    private Editor(Entity<StringBuilder> value, FocusHandle focusHandle)
    {
        Value = value;
        FocusHandle = focusHandle;
    }

    public Entity<StringBuilder> Value { get; }

    public FocusHandle FocusHandle { get; }

    /// <summary>The cursor, a UTF-16 offset into <see cref="Value"/>.</summary>
    public int Cursor { get; private set; }

    public bool CursorVisible { get; private set; }

    /// <summary>An editor that owns its own string internally, seeded with <paramref name="text"/>. Nothing to allocate or wire up at the call site.</summary>
    public static Editor New(string text, Window window, Context<Editor> cx)
    {
        Entity<StringBuilder> value = cx.New(() => new StringBuilder(text));
        return Over(value, window, cx);
    }

    /// <summary>An editor over a string <em>you</em> own, so the value is shared in and out.</summary>
    public static Editor Over(Entity<StringBuilder> value, Window window, Context<Editor> cx)
    {
        FocusHandle focusHandle = cx.FocusHandle();
        var editor = new Editor(value, focusHandle);

        editor._subscriptions.Add(cx.OnFocus(focusHandle, window, (self, _, ecx) => self.StartBlink(ecx)));
        editor._subscriptions.Add(cx.OnBlur(focusHandle, window, (self, _, ecx) => self.StopBlink(ecx)));

        // The value is shared: anything can write it while we hold a cursor into it. Observe it so external
        // writes (a) clamp the cursor back onto a char boundary before the next IME round-trip can slice out of
        // bounds, and (b) notify us, so an `editor.Cached(..)` subtree re-renders — the cache is keyed on *our*
        // notify, not the value's.
        editor._subscriptions.Add(cx.Observe(value, (self, observed, ecx) =>
        {
            StringBuilder content = observed.Read(ecx);
            int cursor = Math.Min(self.Cursor, content.Length);
            while (cursor > 0 && cursor < content.Length && char.IsLowSurrogate(content[cursor]))
            {
                cursor--;
            }
            self.Cursor = cursor;
            ecx.Notify();
        }));
        return editor;
    }

    /// <summary>The current text. Read this from anywhere to get the value out.</summary>
    public string Text(App cx) => Value.Read(cx).ToString();

    private void StartBlink(Context<Editor> cx)
    {
        CursorVisible = true;
        SpawnBlinkTask(cx);
    }

    private void StopBlink(Context<Editor> cx)
    {
        CursorVisible = false;
        _blinkEpoch++;
        cx.Notify();
    }

    private void SpawnBlinkTask(Context<Editor> cx)
    {
        int epoch = ++_blinkEpoch;
        _ = cx.Spawn(async (self, acx) =>
        {
            while (true)
            {
                await acx.BackgroundExecutor.Timer(BlinkInterval);
                bool current = false;
                try
                {
                    bool alive = acx.Update(self, (editor, ecx) =>
                    {
                        current = editor._blinkEpoch == epoch;
                        if (current)
                        {
                            editor.CursorVisible = !editor.CursorVisible;
                            ecx.Notify();
                        }
                    });
                    if (!alive || !current)
                    {
                        break;
                    }
                }
                catch (AppReleasedException)
                {
                    break;
                }
            }
        });
    }

    private void ResetBlink(Context<Editor> cx)
    {
        CursorVisible = true;
        SpawnBlinkTask(cx);
    }

    internal void OnLeft(Context<Editor> cx)
    {
        string content = Text(cx.App);
        if (Cursor > 0)
        {
            Cursor = PreviousBoundary(content, Cursor);
        }
        ResetBlink(cx);
        cx.Notify();
    }

    internal void OnRight(Context<Editor> cx)
    {
        string content = Text(cx.App);
        if (Cursor < content.Length)
        {
            Cursor = NextBoundary(content, Cursor);
        }
        ResetBlink(cx);
        cx.Notify();
    }

    internal void OnHome(Context<Editor> cx)
    {
        Cursor = 0;
        ResetBlink(cx);
        cx.Notify();
    }

    internal void OnEnd(Context<Editor> cx)
    {
        Cursor = Text(cx.App).Length;
        ResetBlink(cx);
        cx.Notify();
    }

    internal void OnBackspace(Context<Editor> cx)
    {
        string content = Text(cx.App);
        if (Cursor > 0)
        {
            int prev = PreviousBoundary(content, Cursor);
            int cursor = Cursor;
            Value.Update(cx, (s, scx) =>
            {
                s.Remove(prev, cursor - prev);
                scx.Notify();
            });
            Cursor = prev;
        }
        ResetBlink(cx);
        cx.Notify();
    }

    internal void OnDelete(Context<Editor> cx)
    {
        string content = Text(cx.App);
        if (Cursor < content.Length)
        {
            int next = NextBoundary(content, Cursor);
            int cursor = Cursor;
            Value.Update(cx, (s, scx) =>
            {
                s.Remove(cursor, next - cursor);
                scx.Notify();
            });
        }
        ResetBlink(cx);
        cx.Notify();
    }

    public void InsertNewline(Context<Editor> cx)
    {
        int cursor = Cursor;
        Value.Update(cx, (s, scx) =>
        {
            s.Insert(cursor, '\n');
            scx.Notify();
        });
        Cursor += 1;
        ResetBlink(cx);
        cx.Notify();
    }

    internal static int PreviousBoundary(string content, int offset)
    {
        int previous = 0;
        for (int index = 0; index < content.Length; index += StringInfo.GetNextTextElementLength(content, index))
        {
            if (index >= offset)
            {
                break;
            }
            previous = index;
        }
        return previous;
    }

    internal static int NextBoundary(string content, int offset)
    {
        for (int index = 0; index < content.Length; index += StringInfo.GetNextTextElementLength(content, index))
        {
            if (index > offset)
            {
                return index;
            }
        }
        return content.Length;
    }

    private static Range Clamp(string content, Range range)
    {
        int start = Math.Min(range.Start.Value, content.Length);
        int end = Math.Min(range.End.Value, content.Length);
        return new Range(start, Math.Max(start, end));
    }

    // ---- IEntityInputHandler ------------------------------------------------------------------

    public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<Editor> cx)
    {
        string content = Text(cx.App);
        Range clamped = Clamp(content, range);
        adjustedRange = clamped;
        return content[clamped];
    }

    public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<Editor> cx) =>
        new(new Range(Cursor, Cursor), false);

    public Range? MarkedTextRange(Window window, Context<Editor> cx) => null;

    public void UnmarkText(Window window, Context<Editor> cx)
    {
    }

    public void ReplaceTextInRange(Range? range, string text, Window window, Context<Editor> cx)
    {
        string content = Text(cx.App);
        Range target = range is { } r ? Clamp(content, r) : new Range(Cursor, Cursor);
        int start = target.Start.Value;
        string newContent = string.Concat(content.AsSpan(0, start), text, content.AsSpan(target.End.Value));
        Cursor = start + text.Length;
        Value.Update(cx, (s, scx) =>
        {
            s.Clear().Append(newContent);
            scx.Notify();
        });
        ResetBlink(cx);
        cx.Notify();
    }

    public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<Editor> cx) =>
        ReplaceTextInRange(range, newText, window, cx);

    public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<Editor> cx) => null;

    public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<Editor> cx) => null;

    public IIntoElement Render(Window window, Context<Editor> cx) => new EditorText(cx.Entity);

    /// <summary>
    /// The actions every editor-backed input handles (Rust's <c>standard_actions</c>), for <c>Div.Map</c>.
    /// </summary>
    public static Func<Div, Div> StandardActions(Entity<Editor> editor) => element => element
        .OnAction<Left>((_, _, cx) => editor.Update(cx, (e, ecx) => e.OnLeft(ecx)))
        .OnAction<Right>((_, _, cx) => editor.Update(cx, (e, ecx) => e.OnRight(ecx)))
        .OnAction<Home>((_, _, cx) => editor.Update(cx, (e, ecx) => e.OnHome(ecx)))
        .OnAction<End>((_, _, cx) => editor.Update(cx, (e, ecx) => e.OnEnd(ecx)))
        .OnAction<Backspace>((_, _, cx) => editor.Update(cx, (e, ecx) => e.OnBackspace(ecx)))
        .OnAction<Delete>((_, _, cx) => editor.Update(cx, (e, ecx) => e.OnDelete(ecx)));

    /// <summary>The (line, offset in line) of <paramref name="cursor"/> in <paramref name="content"/>.</summary>
    internal static (int Line, int Offset) CursorLineAndOffset(string content, int cursor)
    {
        int lineIndex = 0;
        int lineStart = 0;
        for (int i = 0; i < content.Length && i < cursor; i++)
        {
            if (content[i] == '\n')
            {
                lineIndex++;
                lineStart = i + 1;
            }
        }
        return (lineIndex, cursor - lineStart);
    }
}

/// <summary>The specialized renderer: shapes the text and paints the cursor (Rust's <c>EditorText</c>).</summary>
internal sealed class EditorText(Entity<Editor> editor) : Element
{
    private const string Placeholder = "Type here...";

    private ShapedLine[] _lines = [];
    private PaintQuad? _cursor;

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        StringBuilder content = editor.Read(cx).Value.Read(cx);
        int lineCount = 1;
        for (int i = 0; i < content.Length; i++)
        {
            if (content[i] == '\n')
            {
                lineCount++;
            }
        }
        Pixels lineHeight = window.LineHeight();
        Style style = Style.Default;
        style.Size = new SizeOf<Length>(Relative(1), lineHeight * lineCount);
        return window.RequestLayout(style, []);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        Editor state = editor.Read(cx);
        string content = state.Text(cx);
        int cursorOffset = state.Cursor;
        bool cursorVisible = state.CursorVisible;
        bool isFocused = state.FocusHandle.IsFocused(window);

        TextStyle style = window.TextStyle();
        Hsla textColor = style.Color;
        Pixels fontSize = style.FontSize.ToPixels(window.RemSize);
        Pixels lineHeight = window.LineHeight();

        bool isPlaceholder = content.Length == 0;
        if (isPlaceholder)
        {
            TextRun run = style.ToRun(Placeholder.Length) with { Color = Hsla(0, 0, 0.5f, 0.5f), BackgroundColor = null, Underline = null, Strikethrough = null };
            _lines = [cx.TextSystem.ShapeLine(Placeholder, fontSize, [run])];
        }
        else
        {
            string[] lines = content.Split('\n');
            _lines = new ShapedLine[lines.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                TextRun run = style.ToRun(lines[i].Length) with { Color = textColor, BackgroundColor = null, Underline = null, Strikethrough = null };
                _lines[i] = cx.TextSystem.ShapeLine(lines[i], fontSize, [run]);
            }
        }

        if (isFocused && cursorVisible && !isPlaceholder)
        {
            (int cursorLine, int offsetInLine) = Editor.CursorLineAndOffset(content, cursorOffset);
            cursorLine = Math.Min(cursorLine, Math.Max(_lines.Length - 1, 0));
            Pixels cursorX = _lines[cursorLine].Layout.XForIndex(offsetInLine);
            _cursor = PaintQuad.Fill(
                new Bounds<Pixels>(new Point<Pixels>(bounds.Left + cursorX, bounds.Top + (lineHeight * cursorLine)), new Size<Pixels>(Px(1.5f), lineHeight)),
                textColor);
        }
        else if (isFocused && cursorVisible && isPlaceholder)
        {
            _cursor = PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(bounds.Left, bounds.Top), new Size<Pixels>(Px(1.5f), lineHeight)), textColor);
        }
        else
        {
            _cursor = null;
        }
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        FocusHandle focusHandle = editor.Read(cx).FocusHandle;
        window.HandleInput(focusHandle, new ElementInputHandler<Editor>(editor, bounds));

        Pixels lineHeight = window.LineHeight();
        for (int i = 0; i < _lines.Length; i++)
        {
            _lines[i].Paint(new Point<Pixels>(bounds.Left, bounds.Top + (lineHeight * i)), lineHeight, window);
        }

        if (_cursor is { } cursor)
        {
            window.PaintQuad(cursor);
            _cursor = null;
        }
    }
}
