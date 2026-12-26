using System.Globalization;

namespace Gpui.Samples.Ui;

public sealed record FieldBackspace : IAction;
public sealed record FieldDelete : IAction;
public sealed record FieldDeleteToStart : IAction;
public sealed record FieldLeft : IAction;
public sealed record FieldRight : IAction;
public sealed record FieldWordLeft : IAction;
public sealed record FieldWordRight : IAction;
public sealed record FieldSelectLeft : IAction;
public sealed record FieldSelectRight : IAction;
public sealed record FieldSelectWordLeft : IAction;
public sealed record FieldSelectWordRight : IAction;
public sealed record FieldSelectAll : IAction;
public sealed record FieldHome : IAction;
public sealed record FieldEnd : IAction;
public sealed record FieldPaste : IAction;
public sealed record FieldCut : IAction;
public sealed record FieldCopy : IAction;
public sealed record FieldSubmit : IAction;
public sealed record FieldCancel : IAction;

/// <summary>Emitted after every edit of the text (typing, paste, cut, delete, <see cref="TextField.Clear"/>).</summary>
public sealed record TextFieldChanged(string Text);
/// <summary>Emitted on Return (when the field claims <see cref="TextFieldKeys.Enter"/>).</summary>
public sealed record TextFieldSubmitted(string Text);
/// <summary>Emitted on Escape (when the field claims <see cref="TextFieldKeys.Escape"/>).</summary>
public sealed record TextFieldCancelled;

/// <summary>How a <see cref="TextField"/> is framed.</summary>
public enum TextFieldChrome : byte
{
    /// <summary>A bordered text box (macOS text field, Fluent TextBox with its accent underline when focused).</summary>
    Box,
    /// <summary>A search box: a magnifier (leading on macOS, trailing on Windows) and a clear button.</summary>
    Search,
    /// <summary>Just the editable line, for fields framed by their parent (inline rename, a cell editor).</summary>
    Bare,
}

/// <summary>Keys the field handles itself; unclaimed keys reach the field's parents' key bindings.</summary>
[Flags]
public enum TextFieldKeys : byte
{
    None = 0,
    /// <summary>Return emits <see cref="TextFieldSubmitted"/>.</summary>
    Enter = 1,
    /// <summary>Escape emits <see cref="TextFieldCancelled"/> (a search field also clears itself).</summary>
    Escape = 2,
}

/// <summary>
/// The shared single-line text field, adapted from <c>examples/Input/TextInput.cs</c>: themed for both styles, with a
/// placeholder, a focus ring (macOS) or accent underline (Windows), horizontal scrolling that keeps the caret in view,
/// mouse and Shift-arrow selection, word movement (⌥←/→ on macOS, Ctrl+←/→ elsewhere), double-click select-all,
/// clipboard, IME composition through the platform input handler, and Return/Escape events. Offsets are UTF-16 code
/// units; the caret steps over grapheme clusters. Call <see cref="Controls.BindKeys"/> (or <see cref="BindKeys"/>) once.
/// </summary>
public sealed class TextField : IRender<TextField>, IEntityInputHandler<TextField>,
    IEventEmitter<TextFieldChanged>, IEventEmitter<TextFieldSubmitted>, IEventEmitter<TextFieldCancelled>
{
    public const string KeyContext = "UiTextField";

    public TextField(FocusHandle focusHandle)
    {
        FocusHandle = focusHandle;
    }

    /// <summary>A new field entity.</summary>
    public static Entity<TextField> Create(App cx, string placeholder = "", string text = "", TextFieldChrome chrome = TextFieldChrome.Box) =>
        cx.New(() => new TextField(cx.FocusHandle())
        {
            Placeholder = placeholder,
            Chrome = chrome,
            Content = text,
            SelectedRange = new Range(text.Length, text.Length),
        });

    public FocusHandle FocusHandle { get; }
    public string Content { get; private set; } = "";
    public string Placeholder { get; set; } = "";
    public TextFieldChrome Chrome { get; set; } = TextFieldChrome.Box;
    public TextFieldKeys ClaimedKeys { get; set; } = TextFieldKeys.Enter | TextFieldKeys.Escape;
    /// <summary>Font size; null uses the theme's body size.</summary>
    public float? FontSize { get; set; }
    /// <summary>A disabled field can't be focused or edited and draws dimmed.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Which characters typing, pasting and input methods may insert (null: any). Rejected characters are dropped from
    /// the inserted text; <see cref="SetText(string, Context{TextField})"/> isn't filtered.
    /// </summary>
    public Func<char, bool>? CharacterFilter { get; set; }

    /// <summary>The most characters (UTF-16 units) the user can enter (null: no limit); inserted text past it is cut.</summary>
    public int? MaxLength { get; set; }

    /// <summary>Accepts the ASCII digits 0–9 (a <see cref="CharacterFilter"/>).</summary>
    public static bool Digits(char c) => char.IsAsciiDigit(c);

    /// <summary>Accepts hex digits and '#' (a <see cref="CharacterFilter"/> for color fields).</summary>
    public static bool HexColor(char c) => char.IsAsciiHexDigit(c) || c == '#';

    /// <summary>
    /// <paramref name="text"/> with the characters <see cref="CharacterFilter"/> rejects dropped and cut to what fits in
    /// <see cref="MaxLength"/> once <paramref name="replaced"/> is replaced.
    /// </summary>
    private string Constrain(string text, Range replaced)
    {
        if (CharacterFilter is { } filter)
        {
            int keep = 0;
            foreach (char c in text)
            {
                keep += filter(c) ? 1 : 0;
            }
            if (keep != text.Length)
            {
                text = string.Create(keep, (text, filter), static (span, state) =>
                {
                    int i = 0;
                    foreach (char c in state.text)
                    {
                        if (state.filter(c))
                        {
                            span[i++] = c;
                        }
                    }
                });
            }
        }
        if (MaxLength is { } max)
        {
            int room = Math.Max(0, max - (Content.Length - (replaced.End.Value - replaced.Start.Value)));
            if (text.Length > room)
            {
                // Don't split a surrogate pair.
                int cut = room > 0 && char.IsHighSurrogate(text[room - 1]) ? room - 1 : room;
                text = text[..cut];
            }
        }
        return text;
    }
    public Range SelectedRange { get; private set; } = new(0, 0);
    public bool SelectionReversed { get; private set; }
    public Range? MarkedRange { get; private set; }
    internal ShapedLine? LastLayout { get; set; }
    internal Bounds<Pixels>? LastBounds { get; set; }
    /// <summary>How far the line is scrolled left so the caret stays visible.</summary>
    internal Pixels ScrollX { get; set; }
    private bool _selecting;

    public int CursorOffset => SelectionReversed ? SelectedRange.Start.Value : SelectedRange.End.Value;

    public string SelectedText => Content[SelectedRange];

    public static void BindKeys(App cx)
    {
        string word = OperatingSystem.IsMacOS() ? "alt" : "ctrl";
        cx.BindKeys(
            KeyBinding.Create("backspace", new FieldBackspace(), KeyContext),
            KeyBinding.Create("delete", new FieldDelete(), KeyContext),
            KeyBinding.Create("secondary-backspace", new FieldDeleteToStart(), KeyContext),
            KeyBinding.Create("left", new FieldLeft(), KeyContext),
            KeyBinding.Create("right", new FieldRight(), KeyContext),
            KeyBinding.Create($"{word}-left", new FieldWordLeft(), KeyContext),
            KeyBinding.Create($"{word}-right", new FieldWordRight(), KeyContext),
            KeyBinding.Create("shift-left", new FieldSelectLeft(), KeyContext),
            KeyBinding.Create("shift-right", new FieldSelectRight(), KeyContext),
            KeyBinding.Create($"{word}-shift-left", new FieldSelectWordLeft(), KeyContext),
            KeyBinding.Create($"{word}-shift-right", new FieldSelectWordRight(), KeyContext),
            KeyBinding.Create("secondary-a", new FieldSelectAll(), KeyContext),
            KeyBinding.Create("secondary-v", new FieldPaste(), KeyContext),
            KeyBinding.Create("secondary-c", new FieldCopy(), KeyContext),
            KeyBinding.Create("secondary-x", new FieldCut(), KeyContext),
            KeyBinding.Create("home", new FieldHome(), KeyContext),
            KeyBinding.Create("end", new FieldEnd(), KeyContext),
            KeyBinding.Create("up", new FieldHome(), KeyContext),
            KeyBinding.Create("down", new FieldEnd(), KeyContext),
            KeyBinding.Create("enter", new FieldSubmit(), KeyContext),
            KeyBinding.Create("escape", new FieldCancel(), KeyContext));
    }

    /// <summary>Replaces the text (no <see cref="TextFieldChanged"/>) with the caret at the end.</summary>
    public void SetText(string text, Context<TextField> cx) => SetText(text, new Range(text.Length, text.Length), cx);

    /// <summary>Replaces the text (no <see cref="TextFieldChanged"/>) and selects <paramref name="selection"/> (all of it when null).</summary>
    public void SetText(string text, Range? selection, Context<TextField> cx)
    {
        Content = text;
        SelectedRange = selection is { } s ? ClampRange(s) : new Range(0, text.Length);
        SelectionReversed = false;
        MarkedRange = null;
        ScrollX = Pixels.Zero;
        cx.Notify();
    }

    /// <summary>Selects all the text.</summary>
    public void SelectAll(Context<TextField> cx)
    {
        MoveTo(0, cx);
        SelectTo(Content.Length, cx);
    }

    /// <summary>Empties the field, emitting <see cref="TextFieldChanged"/> if it had text.</summary>
    public void Clear(Context<TextField> cx)
    {
        bool changed = Content.Length > 0;
        SetText("", new Range(0, 0), cx);
        if (changed)
        {
            cx.Emit(new TextFieldChanged(""));
        }
    }

    private static bool IsEmpty(Range range) => range.Start.Value == range.End.Value;

    private void MoveTo(int offset, Context<TextField> cx)
    {
        SelectedRange = new Range(offset, offset);
        SelectionReversed = false;
        cx.Notify();
    }

    private void SelectTo(int offset, Context<TextField> cx)
    {
        int start = SelectedRange.Start.Value, end = SelectedRange.End.Value;
        if (SelectionReversed)
        {
            start = offset;
        }
        else
        {
            end = offset;
        }
        if (end < start)
        {
            SelectionReversed = !SelectionReversed;
            (start, end) = (end, start);
        }
        SelectedRange = new Range(start, end);
        cx.Notify();
    }

    private int PreviousBoundary(int offset)
    {
        int previous = 0;
        for (int index = 0; index < Content.Length; index += StringInfo.GetNextTextElementLength(Content, index))
        {
            if (index >= offset)
            {
                break;
            }
            previous = index;
        }
        return previous;
    }

    private int NextBoundary(int offset)
    {
        for (int index = 0; index < Content.Length; index += StringInfo.GetNextTextElementLength(Content, index))
        {
            if (index > offset)
            {
                return index;
            }
        }
        return Content.Length;
    }

    /// <summary>The start of the word before <paramref name="offset"/> (skipping separators first).</summary>
    private int PreviousWord(int offset)
    {
        int i = Math.Clamp(offset, 0, Content.Length);
        while (i > 0 && !char.IsLetterOrDigit(Content[i - 1]))
        {
            i--;
        }
        while (i > 0 && char.IsLetterOrDigit(Content[i - 1]))
        {
            i--;
        }
        return i;
    }

    /// <summary>The end of the word after <paramref name="offset"/>.</summary>
    private int NextWord(int offset)
    {
        int i = Math.Clamp(offset, 0, Content.Length);
        while (i < Content.Length && !char.IsLetterOrDigit(Content[i]))
        {
            i++;
        }
        while (i < Content.Length && char.IsLetterOrDigit(Content[i]))
        {
            i++;
        }
        return i;
    }

    private int ClampOffset(int offset) => Math.Clamp(offset, 0, Content.Length);

    private Range ClampRange(Range range) => new(ClampOffset(range.Start.Value), ClampOffset(range.End.Value));

    private void DeleteTo(Window window, Context<TextField> cx, int to)
    {
        if (IsEmpty(SelectedRange))
        {
            if (to == CursorOffset)
            {
                return;
            }
            SelectTo(to, cx);
        }
        ReplaceTextInRange(null, "", window, cx);
    }

    private int IndexForMousePosition(Point<Pixels> position)
    {
        if (Content.Length == 0 || LastBounds is not { } bounds || LastLayout is not { } line)
        {
            return 0;
        }
        return line.Layout.ClosestIndexForX(position.X - bounds.Left + ScrollX);
    }

    // ---- IEntityInputHandler ----------------------------------------------------------------

    public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<TextField> cx)
    {
        Range clamped = ClampRange(range);
        adjustedRange = clamped;
        return Content[clamped];
    }

    public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<TextField> cx) =>
        new Utf16Selection(SelectedRange, SelectionReversed);

    public Range? MarkedTextRange(Window window, Context<TextField> cx) => MarkedRange;

    public void UnmarkText(Window window, Context<TextField> cx)
    {
        MarkedRange = null;
        cx.Notify();
    }

    public void ReplaceTextInRange(Range? range, string text, Window window, Context<TextField> cx)
    {
        if (!IsEnabled)
        {
            return;
        }
        Range r = range is { } given ? ClampRange(given) : MarkedRange ?? SelectedRange;
        text = Constrain(text, r);
        if (text.Length == 0 && r.Start.Value == r.End.Value && MarkedRange is null)
        {
            // Nothing accepted and nothing replaced: no change.
            return;
        }
        Content = string.Concat(Content.AsSpan(0, r.Start.Value), text, Content.AsSpan(r.End.Value));
        int caret = r.Start.Value + text.Length;
        SelectedRange = new Range(caret, caret);
        SelectionReversed = false;
        MarkedRange = null;
        cx.Notify();
        cx.Emit(new TextFieldChanged(Content));
    }

    public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<TextField> cx)
    {
        if (!IsEnabled)
        {
            return;
        }
        Range r = range is { } given ? ClampRange(given) : MarkedRange ?? SelectedRange;
        if (Constrain(newText, r).Length != newText.Length)
        {
            // The composition holds rejected characters or runs past the limit: commit what is accepted as plain text.
            ReplaceTextInRange(range, newText, window, cx);
            return;
        }
        int start = r.Start.Value;
        Content = string.Concat(Content.AsSpan(0, start), newText, Content.AsSpan(r.End.Value));
        MarkedRange = newText.Length > 0 ? new Range(start, start + newText.Length) : null;
        SelectedRange = newSelectedRange is { } selected
            ? ClampRange(new Range(start + Math.Min(selected.Start.Value, newText.Length), start + Math.Min(selected.End.Value, newText.Length)))
            : new Range(start + newText.Length, start + newText.Length);
        SelectionReversed = false;
        cx.Notify();
        cx.Emit(new TextFieldChanged(Content));
    }

    public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<TextField> cx)
    {
        if (LastLayout is not { } layout || layout.Text != Content)
        {
            return null;
        }
        Range range = ClampRange(rangeUtf16);
        Pixels left = elementBounds.Left - ScrollX;
        return Bounds<Pixels>.FromCorners(
            new Point<Pixels>(left + layout.Layout.XForIndex(range.Start.Value), elementBounds.Top),
            new Point<Pixels>(left + layout.Layout.XForIndex(range.End.Value), elementBounds.Bottom));
    }

    public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<TextField> cx)
    {
        if (LastBounds?.Localize(point) is not { } linePoint || LastLayout is not { } layout || layout.Text != Content)
        {
            return null;
        }
        return layout.Layout.ClosestIndexForX(linePoint.X + ScrollX);
    }

    // ---- Render ---------------------------------------------------------------------------

    public IIntoElement Render(Window window, Context<TextField> cx)
    {
        Theme theme = Theme.For(window);
        bool focused = FocusHandle.IsFocused(window);
        Div editor = Editor(theme, cx);
        return Chrome switch
        {
            TextFieldChrome.Bare => editor,
            TextFieldChrome.Box => Frame(theme, focused, editor, cx),
            TextFieldChrome.Search => Frame(theme, focused, editor, cx),
        };
    }

    private Div Frame(Theme theme, bool focused, Div editor, Context<TextField> cx)
    {
        bool win = theme.IsWindows;
        bool search = Chrome == TextFieldChrome.Search;
        Div frame = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(win ? 8 : 5))
            .H(Px(win ? theme.Metrics.ControlHeight : theme.Metrics.ControlHeight + 2))
            .WFull()
            .MinW0()
            .Pl(Px(win ? 11 : search ? 7 : 8))
            .Pr(Px(win ? (search ? 4 : 11) : 7))
            .Rounded(Px(win ? theme.Metrics.ControlRadius : search ? theme.Metrics.ControlRadius : RadiusFor(theme)))
            .Border1()
            .TextColor(IsEnabled ? theme.Text : theme.DisabledText)
            .Cursor(IsEnabled ? CursorStyle.IBeam : CursorStyle.Arrow);
        if (!IsEnabled)
        {
            frame = frame.Bg(win ? theme.ControlPressed : theme.Recess).BorderColor(theme.Border);
        }
        else if (win)
        {
            // Fluent TextBox: a hairline with a stronger bottom edge; focused, a solid fill and a 2 px accent underline.
            frame = frame
                .Bg(focused ? theme.InputFocused : theme.Input)
                .BorderColor(theme.Border)
                .Shadow(focused
                    ? [new BoxShadow(theme.Accent, new Point<Pixels>(Px(0), Px(-2)), Px(0), Px(0), true)]
                    : [new BoxShadow(theme.StrongBorder.Opacity(0.9f), new Point<Pixels>(Px(0), Px(-1)), Px(0), Px(0), true)])
                .When(!focused, d => d.Hover(s => s.Bg(theme.ControlHover.WithAlpha(theme.IsDark ? 0.084f : 0.5f))));
        }
        else
        {
            frame = frame
                .Bg(search ? (theme.IsDark ? Theme.FromHex(0xffffff, 0.08f) : Theme.FromHex(0x000000, 0.05f)) : theme.Input)
                .BorderColor(focused ? theme.Accent : search ? Hsla.TransparentBlack : theme.Border)
                .Shadow(focused ? Controls.FocusShadow(theme) : search ? [] : theme.ControlShadow);
        }
        if (search && !win)
        {
            frame = frame.Child(Controls.Icon(Symbol.Search, theme.SecondaryText, 14));
        }
        frame = frame.Child(editor);
        if (search)
        {
            if (Content.Length > 0 && IsEnabled && (!win || focused))
            {
                frame = frame.Child(Div()
                    .WithId("clear")
                    .Flex()
                    .ItemsCenter()
                    .JustifyCenter()
                    .Size(Px(win ? 24 : 16))
                    .Rounded(Px(win ? 4 : 8))
                    .FlexShrink0()
                    .Cursor(CursorStyle.Arrow)
                    .When(!win, d => d.Bg(theme.TertiaryText))
                    .When(win, d => d.Hover(s => s.Bg(theme.RowHover)))
                    .OnMouseDown(MouseButton.Left, (_, w, _) => w.StopPropagation())
                    .OnClick(cx.Listener<ClickEvent>((v, _, w, c) =>
                    {
                        v.Clear(c);
                        w.Focus(v.FocusHandle);
                    }))
                    .Child(Controls.Icon(Symbol.Close, win ? theme.SecondaryText : theme.Surface, win ? 12 : 9)));
            }
            if (win)
            {
                frame = frame.Child(Div().Flex().ItemsCenter().JustifyCenter().Size(Px(24)).FlexShrink0()
                    .Child(Controls.Icon(Symbol.Search, theme.SecondaryText, 14)));
            }
        }
        return frame;
    }

    private static float RadiusFor(Theme theme) => theme.Metrics.SmallRadius + 1;

    private Div Editor(Theme theme, Context<TextField> cx)
    {
        Div editor = Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Flex1()
            .MinW0()
            .OverflowHidden()
            .KeyContext(KeyContext)
            .TrackFocus(FocusHandle)
            .Cursor(IsEnabled ? CursorStyle.IBeam : CursorStyle.Arrow)
            .TextSize(Px(FontSize ?? theme.Metrics.BodyText))
            .LineHeight(Px(theme.IsWindows ? 20 : 18))
            .Child(new TextFieldElement(cx.Entity, theme));
        if (!IsEnabled)
        {
            return editor;
        }
        editor = editor
            .OnAction(cx.Listener<FieldBackspace>((v, _, w, c) => v.DeleteTo(w, c, v.PreviousBoundary(v.CursorOffset))))
            .OnAction(cx.Listener<FieldDelete>((v, _, w, c) => v.DeleteTo(w, c, v.NextBoundary(v.CursorOffset))))
            .OnAction(cx.Listener<FieldDeleteToStart>((v, _, w, c) => v.DeleteTo(w, c, 0)))
            .OnAction(cx.Listener<FieldLeft>((v, _, _, c) => v.MoveTo(IsEmpty(v.SelectedRange) ? v.PreviousBoundary(v.CursorOffset) : v.SelectedRange.Start.Value, c)))
            .OnAction(cx.Listener<FieldRight>((v, _, _, c) => v.MoveTo(IsEmpty(v.SelectedRange) ? v.NextBoundary(v.SelectedRange.End.Value) : v.SelectedRange.End.Value, c)))
            .OnAction(cx.Listener<FieldWordLeft>((v, _, _, c) => v.MoveTo(v.PreviousWord(IsEmpty(v.SelectedRange) ? v.CursorOffset : v.SelectedRange.Start.Value), c)))
            .OnAction(cx.Listener<FieldWordRight>((v, _, _, c) => v.MoveTo(v.NextWord(IsEmpty(v.SelectedRange) ? v.CursorOffset : v.SelectedRange.End.Value), c)))
            .OnAction(cx.Listener<FieldSelectLeft>((v, _, _, c) => v.SelectTo(v.PreviousBoundary(v.CursorOffset), c)))
            .OnAction(cx.Listener<FieldSelectRight>((v, _, _, c) => v.SelectTo(v.NextBoundary(v.CursorOffset), c)))
            .OnAction(cx.Listener<FieldSelectWordLeft>((v, _, _, c) => v.SelectTo(v.PreviousWord(v.CursorOffset), c)))
            .OnAction(cx.Listener<FieldSelectWordRight>((v, _, _, c) => v.SelectTo(v.NextWord(v.CursorOffset), c)))
            .OnAction(cx.Listener<FieldSelectAll>((v, _, _, c) => v.SelectAll(c)))
            .OnAction(cx.Listener<FieldHome>((v, _, _, c) => v.MoveTo(0, c)))
            .OnAction(cx.Listener<FieldEnd>((v, _, _, c) => v.MoveTo(v.Content.Length, c)))
            .OnAction(cx.Listener<FieldPaste>((v, _, w, c) =>
            {
                if (c.App.ReadClipboard(ClipboardKind.Standard) is { } item)
                {
                    v.ReplaceTextInRange(null, item.Text.ReplaceLineEndings(" "), w, c);
                }
            }))
            .OnAction(cx.Listener<FieldCopy>((v, _, _, c) =>
            {
                if (!IsEmpty(v.SelectedRange))
                {
                    c.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(v.SelectedText));
                }
            }))
            .OnAction(cx.Listener<FieldCut>((v, _, w, c) =>
            {
                if (!IsEmpty(v.SelectedRange))
                {
                    c.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(v.SelectedText));
                    v.ReplaceTextInRange(null, "", w, c);
                }
            }))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) =>
            {
                w.Focus(v.FocusHandle);
                v._selecting = true;
                if (e.ClickCount >= 2)
                {
                    v.SelectAll(c);
                }
                else if (e.Modifiers.Has(Modifiers.Shift))
                {
                    v.SelectTo(v.IndexForMousePosition(e.Position), c);
                }
                else
                {
                    v.MoveTo(v.IndexForMousePosition(e.Position), c);
                }
            }))
            .OnMouseUp(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => v._selecting = false))
            .OnMouseUpOut(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => v._selecting = false))
            .OnMouseMove(cx.Listener<MouseMoveEvent>((v, e, _, c) =>
            {
                if (v._selecting)
                {
                    v.SelectTo(v.IndexForMousePosition(e.Position), c);
                }
            }));
        if (ClaimedKeys.HasFlag(TextFieldKeys.Enter))
        {
            editor = editor.OnAction(cx.Listener<FieldSubmit>((v, _, _, c) => c.Emit(new TextFieldSubmitted(v.Content))));
        }
        if (ClaimedKeys.HasFlag(TextFieldKeys.Escape))
        {
            editor = editor.OnAction(cx.Listener<FieldCancel>((v, _, _, c) =>
            {
                if (v.Chrome == TextFieldChrome.Search && v.Content.Length > 0)
                {
                    v.Clear(c);
                }
                c.Emit(new TextFieldCancelled());
            }));
        }
        return editor;
    }
}

/// <summary>Paints the field's line, selection and caret, and registers the platform input handler.</summary>
internal sealed class TextFieldElement(Entity<TextField> field, Theme theme) : Element
{
    private ShapedLine? _line;
    private PaintQuad? _cursor;
    private PaintQuad? _selection;
    private Pixels _scroll;

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        Style style = Style.Default;
        style.Size = new SizeOf<Length>(Relative(1), window.LineHeight());
        return window.RequestLayout(style, []);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        TextField state = field.Read(cx);
        string content = state.Content;
        Range selected = state.SelectedRange;
        TextStyle style = window.TextStyle();
        bool placeholder = content.Length == 0;
        string display = placeholder ? state.Placeholder : content;
        TextRun run = style.ToRun(display.Length) with
        {
            Color = placeholder ? (theme.IsWindows ? theme.SecondaryText : theme.TertiaryText) : state.IsEnabled ? theme.Text : theme.DisabledText,
            BackgroundColor = null,
            Underline = null,
            Strikethrough = null,
        };
        TextRun[] runs = !placeholder && state.MarkedRange is { } marked
            ? [.. new[]
            {
                run with { Length = marked.Start.Value },
                run with { Length = marked.End.Value - marked.Start.Value, Underline = new UnderlineStyle(Px(1), run.Color, false) },
                run with { Length = display.Length - marked.End.Value },
            }.Where(r => r.Length > 0)]
            : [run];
        ShapedLine line = cx.TextSystem.ShapeLine(display, style.FontSize.ToPixels(window.RemSize), runs);

        // Keep the caret inside the field: scroll the line left when it runs past the right edge.
        Pixels caret = placeholder ? Pixels.Zero : line.Layout.XForIndex(state.CursorOffset);
        Pixels width = bounds.Size.Width - Px(2);
        _scroll = placeholder ? Pixels.Zero : state.ScrollX;
        if (caret - _scroll > width)
        {
            _scroll = caret - width;
        }
        else if (caret < _scroll)
        {
            _scroll = caret;
        }
        Pixels maxScroll = placeholder ? Pixels.Zero : Pixels.Max(Pixels.Zero, line.Layout.Width - width);
        _scroll = Pixels.Max(Pixels.Zero, Pixels.Min(_scroll, maxScroll));
        Pixels left = bounds.Left - _scroll;

        Hsla caretColor = theme.IsWindows ? theme.Text : theme.Accent;
        if (IsEmpty(selected) || placeholder)
        {
            _selection = null;
            _cursor = PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(left + caret, bounds.Top + Px(1)), new Size<Pixels>(Px(theme.IsWindows ? 1 : 1.5f), bounds.Size.Height - Px(2))), caretColor);
        }
        else
        {
            _selection = PaintQuad.Fill(
                Bounds<Pixels>.FromCorners(
                    new Point<Pixels>(left + line.Layout.XForIndex(selected.Start.Value), bounds.Top),
                    new Point<Pixels>(left + line.Layout.XForIndex(selected.End.Value), bounds.Bottom)),
                theme.IsWindows ? theme.Accent.Opacity(theme.IsDark ? 0.5f : 0.35f) : theme.Accent.Opacity(theme.IsDark ? 0.45f : 0.28f));
            _cursor = null;
        }
        _line = line;
    }

    private static bool IsEmpty(Range range) => range.Start.Value == range.End.Value;

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        TextField state = field.Read(cx);
        FocusHandle focus = state.FocusHandle;
        if (state.IsEnabled)
        {
            window.HandleInput(focus, new ElementInputHandler<TextField>(field, bounds));
        }
        bool focused = focus.IsFocused(window);
        ShapedLine line = _line!;
        Pixels scroll = _scroll;
        window.WithContentMask(new ContentMask<Pixels>(bounds), () =>
        {
            if (focused && _selection is { } selection)
            {
                window.PaintQuad(selection);
            }
            line.Paint(new Point<Pixels>(bounds.Left - scroll, bounds.Top), window.LineHeight(), window);
            if (focused && _cursor is { } cursor)
            {
                window.PaintQuad(cursor);
            }
        });
        field.Update(cx, (s, _) =>
        {
            s.LastLayout = line;
            s.LastBounds = bounds;
            s.ScrollX = scroll;
        });
    }
}
