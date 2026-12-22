using System.Globalization;

namespace Gpui.Samples.VideoEditor.Views;

public sealed record Backspace : IAction;
public sealed record Delete : IAction;
public sealed record Left : IAction;
public sealed record Right : IAction;
public sealed record SelectLeft : IAction;
public sealed record SelectRight : IAction;
public sealed record SelectAll : IAction;
public sealed record Home : IAction;
public sealed record End : IAction;
public sealed record Paste : IAction;
public sealed record Cut : IAction;
public sealed record Copy : IAction;

/// <summary>
/// A single-line text field. Offsets are UTF-16 code units (C# strings), so the Rust example's
/// UTF-8 ⇄ UTF-16 conversions are the identity here; cursor movement steps over grapheme clusters.
/// </summary>
public sealed class TextField : IRender<TextField>, IEntityInputHandler<TextField>
{
    /// <summary>Called after every edit of <see cref="Content"/> (typing, paste, cut, delete).</summary>
    public Action<string, App>? Changed { get; set; }

    /// <summary>Replaces the text (no <see cref="Changed"/> callback), e.g. when another clip is selected.</summary>
    public void SetContent(string content, Context<TextField> cx)
    {
        if (Content == content)
        {
            return;
        }
        Content = content;
        SelectedRange = new Range(content.Length, content.Length);
        SelectionReversed = false;
        MarkedRange = null;
        cx.Notify();
    }

    public required FocusHandle FocusHandle { get; init; }
    public string Content { get; set; } = "";
    public string Placeholder { get; init; } = "";
    public Range SelectedRange { get; set; } = new(0, 0);
    public bool SelectionReversed { get; set; }
    public Range? MarkedRange { get; set; }
    public ShapedLine? LastLayout { get; set; }
    public Bounds<Pixels>? LastBounds { get; set; }
    public bool IsSelecting { get; set; }

    private static bool IsEmpty(Range range) => range.Start.Value == range.End.Value;

    private void OnLeft(Window window, Context<TextField> cx)
    {
        if (IsEmpty(SelectedRange))
        {
            MoveTo(PreviousBoundary(CursorOffset), cx);
        }
        else
        {
            MoveTo(SelectedRange.Start.Value, cx);
        }
    }

    private void OnRight(Window window, Context<TextField> cx)
    {
        if (IsEmpty(SelectedRange))
        {
            MoveTo(NextBoundary(SelectedRange.End.Value), cx);
        }
        else
        {
            MoveTo(SelectedRange.End.Value, cx);
        }
    }

    private void OnSelectLeft(Context<TextField> cx) => SelectTo(PreviousBoundary(CursorOffset), cx);

    private void OnSelectRight(Context<TextField> cx) => SelectTo(NextBoundary(CursorOffset), cx);

    private void OnSelectAll(Context<TextField> cx)
    {
        MoveTo(0, cx);
        SelectTo(Content.Length, cx);
    }

    private void OnHome(Context<TextField> cx) => MoveTo(0, cx);

    private void OnEnd(Context<TextField> cx) => MoveTo(Content.Length, cx);

    private void OnBackspace(Window window, Context<TextField> cx)
    {
        if (IsEmpty(SelectedRange))
        {
            int prev = PreviousBoundary(CursorOffset);
            if (CursorOffset == prev)
            {
                // Rust plays the system bell here; no backend exposes one yet.
                return;
            }
            SelectTo(prev, cx);
        }
        ReplaceTextInRange(null, "", window, cx);
    }

    private void OnDelete(Window window, Context<TextField> cx)
    {
        if (IsEmpty(SelectedRange))
        {
            int next = NextBoundary(CursorOffset);
            if (CursorOffset == next)
            {
                return;
            }
            SelectTo(next, cx);
        }
        ReplaceTextInRange(null, "", window, cx);
    }

    private void OnMouseDown(MouseDownEvent e, Context<TextField> cx)
    {
        IsSelecting = true;
        if (e.Modifiers.Has(Modifiers.Shift))
        {
            SelectTo(IndexForMousePosition(e.Position), cx);
        }
        else
        {
            MoveTo(IndexForMousePosition(e.Position), cx);
        }
    }

    private void OnMouseUp() => IsSelecting = false;

    private void OnMouseMove(MouseMoveEvent e, Context<TextField> cx)
    {
        if (IsSelecting)
        {
            SelectTo(IndexForMousePosition(e.Position), cx);
        }
    }

    private void OnPaste(Window window, Context<TextField> cx)
    {
        if (cx.App.ReadFromClipboard() is { } item)
        {
            ReplaceTextInRange(null, item.Text.Replace("\n", " ", StringComparison.Ordinal), window, cx);
        }
    }

    private void OnCopy(Context<TextField> cx)
    {
        if (!IsEmpty(SelectedRange))
        {
            cx.App.WriteToClipboard(new ClipboardItem(Content[SelectedRange]));
        }
    }

    private void OnCut(Window window, Context<TextField> cx)
    {
        if (!IsEmpty(SelectedRange))
        {
            cx.App.WriteToClipboard(new ClipboardItem(Content[SelectedRange]));
            ReplaceTextInRange(null, "", window, cx);
        }
    }

    private void MoveTo(int offset, Context<TextField> cx)
    {
        SelectedRange = new Range(offset, offset);
        SelectionReversed = false;
        cx.Notify();
    }

    public int CursorOffset => SelectionReversed ? SelectedRange.Start.Value : SelectedRange.End.Value;

    private int IndexForMousePosition(Point<Pixels> position)
    {
        if (Content.Length == 0)
        {
            return 0;
        }
        if (LastBounds is not { } bounds || LastLayout is not { } line)
        {
            return 0;
        }
        if (position.Y < bounds.Top)
        {
            return 0;
        }
        if (position.Y > bounds.Bottom)
        {
            return Content.Length;
        }
        return line.Layout.ClosestIndexForX(position.X - bounds.Left);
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

    private int ClampOffset(int offset) => Math.Clamp(offset, 0, Content.Length);

    private Range ClampRange(Range range) => new(ClampOffset(range.Start.Value), ClampOffset(range.End.Value));

    /// <summary>Start of the grapheme cluster before <paramref name="offset"/>.</summary>
    public int PreviousBoundary(int offset)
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

    /// <summary>Start of the grapheme cluster after <paramref name="offset"/>.</summary>
    public int NextBoundary(int offset)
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

    public void Reset(Context<TextField> cx)
    {
        Content = "";
        SelectedRange = new Range(0, 0);
        SelectionReversed = false;
        MarkedRange = null;
        LastLayout = null;
        LastBounds = null;
        IsSelecting = false;
        cx.Notify();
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
        Changed?.Invoke(Content, cx.App);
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
        Changed?.Invoke(Content, cx.App);
    }

    public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<TextField> cx)
    {
        if (LastLayout is not { } layout || layout.Text != Content)
        {
            return null;
        }
        Range range = ClampRange(rangeUtf16);
        return Bounds<Pixels>.FromCorners(
            new Point<Pixels>(elementBounds.Left + layout.Layout.XForIndex(range.Start.Value), elementBounds.Top),
            new Point<Pixels>(elementBounds.Left + layout.Layout.XForIndex(range.End.Value), elementBounds.Bottom));
    }

    public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<TextField> cx)
    {
        if (LastBounds?.Localize(point) is not { } linePoint || LastLayout is not { } layout || layout.Text != Content)
        {
            return null;
        }
        return layout.Layout.ClosestIndexForX(linePoint.X);
    }

    // ---- Render ---------------------------------------------------------------------------

    public IIntoElement Render(Window window, Context<TextField> cx)
    {
        Theme theme = Theme.For(window);
        bool focused = FocusHandle.IsFocused(window);
        return Div()
            .Flex()
            .ItemsCenter()
            .KeyContext("TextField")
            .TrackFocus(FocusHandle)
            .Cursor(CursorStyle.IBeam)
            .OnAction(cx.Listener<Backspace>((v, _, w, c) => v.OnBackspace(w, c)))
            .OnAction(cx.Listener<Delete>((v, _, w, c) => v.OnDelete(w, c)))
            .OnAction(cx.Listener<Left>((v, _, w, c) => v.OnLeft(w, c)))
            .OnAction(cx.Listener<Right>((v, _, w, c) => v.OnRight(w, c)))
            .OnAction(cx.Listener<SelectLeft>((v, _, _, c) => v.OnSelectLeft(c)))
            .OnAction(cx.Listener<SelectRight>((v, _, _, c) => v.OnSelectRight(c)))
            .OnAction(cx.Listener<SelectAll>((v, _, _, c) => v.OnSelectAll(c)))
            .OnAction(cx.Listener<Home>((v, _, _, c) => v.OnHome(c)))
            .OnAction(cx.Listener<End>((v, _, _, c) => v.OnEnd(c)))
            .OnAction(cx.Listener<Paste>((v, _, w, c) => v.OnPaste(w, c)))
            .OnAction(cx.Listener<Cut>((v, _, w, c) => v.OnCut(w, c)))
            .OnAction(cx.Listener<Copy>((v, _, _, c) => v.OnCopy(c)))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) =>
            {
                w.Focus(v.FocusHandle);
                v.OnMouseDown(e, c);
            }))
            .OnMouseUp(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => v.OnMouseUp()))
            .OnMouseUpOut(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => v.OnMouseUp()))
            .OnMouseMove(cx.Listener<MouseMoveEvent>((v, e, _, c) => v.OnMouseMove(e, c)))
            .H(Px(28))
            .WFull()
            .Px(Px(8))
            .Rounded(Px(Theme.RadiusMedium))
            .Bg(theme.IsDark ? theme.Control : theme.Surface)
            .Border1()
            .BorderColor(focused ? theme.Accent : theme.Border)
            .When(focused, d => d.Shadow([new(theme.FocusRing, new Point<Pixels>(Px(0), Px(0)), Px(0), Px(3), false)]))
            .TextColor(theme.Text)
            .LineHeight(Px(18))
            .TextSize(Px(Theme.TextBody))
            .OverflowHidden()
            .Child(Div().H(Px(18)).WFull().Child(new TextFieldElement(cx.Entity)));
    }
}

/// <summary>Paints the input's line, selection and cursor, and registers the input handler.</summary>
internal sealed class TextFieldElement(Entity<TextField> input) : Element
{
    private ShapedLine? _line;
    private PaintQuad? _cursor;
    private PaintQuad? _selection;

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        Style style = Style.Default;
        style.Size = new SizeOf<Length>(Relative(1), window.LineHeight());
        return window.RequestLayout(style, []);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        TextField state = input.Read(cx);
        string content = state.Content;
        Range selected = state.SelectedRange;
        int cursor = state.CursorOffset;
        TextStyle style = window.TextStyle();

        (string displayText, Hsla textColor) = content.Length == 0
            ? (state.Placeholder, style.Color.Opacity(0.35f))
            : (content, style.Color);

        TextRun run = style.ToRun(displayText.Length) with { Color = textColor, BackgroundColor = null, Underline = null, Strikethrough = null };
        TextRun[] runs = state.MarkedRange is { } marked
            ? [.. new[]
            {
                run with { Length = marked.Start.Value },
                run with { Length = marked.End.Value - marked.Start.Value, Underline = new UnderlineStyle(Px(1), run.Color, false) },
                run with { Length = displayText.Length - marked.End.Value },
            }.Where(r => r.Length > 0)]
            : [run];

        Pixels fontSize = style.FontSize.ToPixels(window.RemSize);
        ShapedLine line = cx.TextSystem.ShapeLine(displayText, fontSize, runs);

        Pixels cursorPos = line.Layout.XForIndex(cursor);
        if (selected.Start.Value == selected.End.Value)
        {
            _selection = null;
            _cursor = PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(bounds.Left + cursorPos, bounds.Top), new Size<Pixels>(Px(1.5f), bounds.Bottom - bounds.Top)), Theme.For(window).Accent);
        }
        else
        {
            _selection = PaintQuad.Fill(
                Bounds<Pixels>.FromCorners(
                    new Point<Pixels>(bounds.Left + line.Layout.XForIndex(selected.Start.Value), bounds.Top),
                    new Point<Pixels>(bounds.Left + line.Layout.XForIndex(selected.End.Value), bounds.Bottom)),
                Theme.For(window).Accent.Opacity(0.3f));
            _cursor = null;
        }
        _line = line;
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        FocusHandle focusHandle = input.Read(cx).FocusHandle;
        window.HandleInput(focusHandle, new ElementInputHandler<TextField>(input, bounds));
        if (_selection is { } selection)
        {
            window.PaintQuad(selection);
        }
        ShapedLine line = _line!;
        line.Paint(bounds.Origin, window.LineHeight(), window);
        if (focusHandle.IsFocused(window) && _cursor is { } cursor)
        {
            window.PaintQuad(cursor);
        }
        input.Update(cx, (state, _) =>
        {
            state.LastLayout = line;
            state.LastBounds = bounds;
        });
    }
}
