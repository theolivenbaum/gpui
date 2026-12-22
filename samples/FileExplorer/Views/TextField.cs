using System.Globalization;

namespace Gpui.Samples.FileExplorer;

public sealed record FieldBackspace : IAction;
public sealed record FieldDelete : IAction;
public sealed record FieldLeft : IAction;
public sealed record FieldRight : IAction;
public sealed record FieldSelectLeft : IAction;
public sealed record FieldSelectRight : IAction;
public sealed record FieldSelectAll : IAction;
public sealed record FieldHome : IAction;
public sealed record FieldEnd : IAction;
public sealed record FieldPaste : IAction;
public sealed record FieldCut : IAction;
public sealed record FieldCopy : IAction;
public sealed record FieldConfirm : IAction;
public sealed record FieldCancel : IAction;
public sealed record FieldDeleteToStart : IAction;

/// <summary>Emitted when the text changes.</summary>
public sealed record TextFieldChanged(string Text);
/// <summary>Emitted on Enter.</summary>
public sealed record TextFieldConfirmed(string Text);
/// <summary>Emitted on Escape.</summary>
public sealed record TextFieldCancelled;

/// <summary>
/// A single-line text field for the search box and inline rename, adapted from <c>examples/Input/TextInput.cs</c>: themed,
/// with Enter/Escape events and horizontal scrolling that keeps the caret in view. Offsets are UTF-16 code units; the
/// caret steps over grapheme clusters.
/// </summary>
public sealed class TextField : IRender<TextField>, IEntityInputHandler<TextField>, IEventEmitter<TextFieldChanged>, IEventEmitter<TextFieldConfirmed>, IEventEmitter<TextFieldCancelled>
{
    public const string Context = "TextField";

    public required FocusHandle FocusHandle { get; init; }
    public string Content { get; private set; } = "";
    public string Placeholder { get; set; } = "";
    public float FontSize { get; set; } = Theme.TextBody;
    public Range SelectedRange { get; private set; } = new(0, 0);
    public bool SelectionReversed { get; private set; }
    public Range? MarkedRange { get; private set; }
    internal ShapedLine? LastLayout { get; set; }
    internal Bounds<Pixels>? LastBounds { get; set; }
    /// <summary>How far the line is scrolled left so the caret stays visible.</summary>
    internal Pixels ScrollX { get; set; }
    private bool _selecting;

    public static void BindKeys(App cx)
    {
        cx.BindKeys(
            KeyBinding.Create("backspace", new FieldBackspace(), Context),
            KeyBinding.Create("delete", new FieldDelete(), Context),
            KeyBinding.Create("left", new FieldLeft(), Context),
            KeyBinding.Create("right", new FieldRight(), Context),
            KeyBinding.Create("shift-left", new FieldSelectLeft(), Context),
            KeyBinding.Create("shift-right", new FieldSelectRight(), Context),
            KeyBinding.Create("secondary-a", new FieldSelectAll(), Context),
            KeyBinding.Create("secondary-v", new FieldPaste(), Context),
            KeyBinding.Create("secondary-c", new FieldCopy(), Context),
            KeyBinding.Create("secondary-x", new FieldCut(), Context),
            KeyBinding.Create("secondary-backspace", new FieldDeleteToStart(), Context),
            KeyBinding.Create("home", new FieldHome(), Context),
            KeyBinding.Create("end", new FieldEnd(), Context),
            KeyBinding.Create("up", new FieldHome(), Context),
            KeyBinding.Create("down", new FieldEnd(), Context),
            KeyBinding.Create("enter", new FieldConfirm(), Context),
            KeyBinding.Create("escape", new FieldCancel(), Context));
    }

    /// <summary>Replaces the text and selects <paramref name="selection"/> (all of it when null).</summary>
    public void SetText(string text, Range? selection, Context<TextField> cx)
    {
        Content = text;
        SelectedRange = selection is { } s ? ClampRange(s) : new Range(0, text.Length);
        SelectionReversed = false;
        MarkedRange = null;
        ScrollX = Pixels.Zero;
        cx.Notify();
    }

    public void Clear(Context<TextField> cx)
    {
        bool changed = Content.Length > 0;
        SetText("", new Range(0, 0), cx);
        if (changed)
        {
            cx.Emit(new TextFieldChanged(""));
        }
    }

    public int CursorOffset => SelectionReversed ? SelectedRange.Start.Value : SelectedRange.End.Value;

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

    private int ClampOffset(int offset) => Math.Clamp(offset, 0, Content.Length);

    private Range ClampRange(Range range) => new(ClampOffset(range.Start.Value), ClampOffset(range.End.Value));

    private void Edit(Window window, Context<TextField> cx, int deleteTo)
    {
        if (IsEmpty(SelectedRange))
        {
            if (deleteTo == CursorOffset)
            {
                return;
            }
            SelectTo(deleteTo, cx);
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
        Range r = range is { } given ? ClampRange(given) : MarkedRange ?? SelectedRange;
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
        Range r = range is { } given ? ClampRange(given) : MarkedRange ?? SelectedRange;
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

    public IIntoElement Render(Window window, Context<TextField> cx) =>
        Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .WFull()
            .MinW0()
            .OverflowHidden()
            .KeyContext(Context)
            .TrackFocus(FocusHandle)
            .Cursor(CursorStyle.IBeam)
            .TextSize(Px(FontSize))
            .OnAction(cx.Listener<FieldBackspace>((v, _, w, c) => v.Edit(w, c, v.PreviousBoundary(v.CursorOffset))))
            .OnAction(cx.Listener<FieldDelete>((v, _, w, c) => v.Edit(w, c, v.NextBoundary(v.CursorOffset))))
            .OnAction(cx.Listener<FieldDeleteToStart>((v, _, w, c) => v.Edit(w, c, 0)))
            .OnAction(cx.Listener<FieldLeft>((v, _, _, c) => v.MoveTo(IsEmpty(v.SelectedRange) ? v.PreviousBoundary(v.CursorOffset) : v.SelectedRange.Start.Value, c)))
            .OnAction(cx.Listener<FieldRight>((v, _, _, c) => v.MoveTo(IsEmpty(v.SelectedRange) ? v.NextBoundary(v.SelectedRange.End.Value) : v.SelectedRange.End.Value, c)))
            .OnAction(cx.Listener<FieldSelectLeft>((v, _, _, c) => v.SelectTo(v.PreviousBoundary(v.CursorOffset), c)))
            .OnAction(cx.Listener<FieldSelectRight>((v, _, _, c) => v.SelectTo(v.NextBoundary(v.CursorOffset), c)))
            .OnAction(cx.Listener<FieldSelectAll>((v, _, _, c) =>
            {
                v.MoveTo(0, c);
                v.SelectTo(v.Content.Length, c);
            }))
            .OnAction(cx.Listener<FieldHome>((v, _, _, c) => v.MoveTo(0, c)))
            .OnAction(cx.Listener<FieldEnd>((v, _, _, c) => v.MoveTo(v.Content.Length, c)))
            .OnAction(cx.Listener<FieldPaste>((v, _, w, c) =>
            {
                if (c.App.ReadFromClipboard() is { } item)
                {
                    v.ReplaceTextInRange(null, item.Text.ReplaceLineEndings(" "), w, c);
                }
            }))
            .OnAction(cx.Listener<FieldCopy>((v, _, _, c) =>
            {
                if (!IsEmpty(v.SelectedRange))
                {
                    c.App.WriteToClipboard(new ClipboardItem(v.Content[v.SelectedRange]));
                }
            }))
            .OnAction(cx.Listener<FieldCut>((v, _, w, c) =>
            {
                if (!IsEmpty(v.SelectedRange))
                {
                    c.App.WriteToClipboard(new ClipboardItem(v.Content[v.SelectedRange]));
                    v.ReplaceTextInRange(null, "", w, c);
                }
            }))
            .OnAction(cx.Listener<FieldConfirm>((v, _, _, c) => c.Emit(new TextFieldConfirmed(v.Content))))
            .OnAction(cx.Listener<FieldCancel>((_, _, _, c) => c.Emit(new TextFieldCancelled())))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) =>
            {
                w.Focus(v.FocusHandle);
                v._selecting = true;
                if (e.ClickCount >= 2)
                {
                    v.MoveTo(0, c);
                    v.SelectTo(v.Content.Length, c);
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
            }))
            .Child(new TextFieldElement(cx.Entity, Theme.For(window)));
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
            Color = placeholder ? theme.TertiaryText : theme.Text,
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
        _scroll = state.ScrollX;
        if (caret - _scroll > width)
        {
            _scroll = caret - width;
        }
        else if (caret < _scroll)
        {
            _scroll = caret;
        }
        Pixels maxScroll = Pixels.Max(Pixels.Zero, line.Layout.Width - width);
        _scroll = Pixels.Max(Pixels.Zero, Pixels.Min(_scroll, maxScroll));
        Pixels left = bounds.Left - _scroll;

        if (IsEmpty(selected) || placeholder)
        {
            _selection = null;
            _cursor = PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(left + caret, bounds.Top + Px(1)), new Size<Pixels>(Px(1.5f), bounds.Size.Height - Px(2))), theme.Accent);
        }
        else
        {
            _selection = PaintQuad.Fill(
                Bounds<Pixels>.FromCorners(
                    new Point<Pixels>(left + line.Layout.XForIndex(selected.Start.Value), bounds.Top),
                    new Point<Pixels>(left + line.Layout.XForIndex(selected.End.Value), bounds.Bottom)),
                theme.Accent.Opacity(theme.IsDark ? 0.45f : 0.28f));
            _cursor = null;
        }
        _line = line;
    }

    private static bool IsEmpty(Range range) => range.Start.Value == range.End.Value;

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        FocusHandle focus = field.Read(cx).FocusHandle;
        window.HandleInput(focus, new ElementInputHandler<TextField>(field, bounds));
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
        field.Update(cx, (state, _) =>
        {
            state.LastLayout = line;
            state.LastBounds = bounds;
            state.ScrollX = scroll;
        });
    }
}
