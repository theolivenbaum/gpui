using System.Globalization;

namespace Gpui.Samples.Paint;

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
public sealed record FieldSubmit : IAction;
public sealed record FieldCancel : IAction;

/// <summary>What a <see cref="TextField"/> tells its owner.</summary>
public enum TextFieldEvent : byte
{
    Changed,
    /// <summary>Enter was pressed.</summary>
    Submitted,
    /// <summary>Escape was pressed.</summary>
    Cancelled,
}

/// <summary>
/// A single-line text field in the macOS style (adapted from the port's <c>examples/Input</c> text input): typing,
/// IME composition, selection with the mouse and Shift-arrows, clipboard. Emits <see cref="TextFieldEvent"/>s.
/// </summary>
public sealed class TextField : IRender<TextField>, IEntityInputHandler<TextField>, IEventEmitter<TextFieldEvent>
{
    public const string Context = "TextField";

    public required FocusHandle FocusHandle { get; init; }
    public string Content { get; private set; } = "";
    public string Placeholder { get; set; } = "";
    /// <summary>When set, only characters it accepts are typed or pasted.</summary>
    public Func<char, bool>? Accepts { get; init; }
    public int MaxLength { get; init; } = 200;
    public Range SelectedRange { get; private set; } = new(0, 0);
    public bool SelectionReversed { get; private set; }
    public Range? MarkedRange { get; private set; }
    internal ShapedLine? LastLayout { get; set; }
    internal Bounds<Pixels>? LastBounds { get; set; }
    private bool _selecting;

    public static void BindKeys(App cx) => cx.BindKeys(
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
        KeyBinding.Create("home", new FieldHome(), Context),
        KeyBinding.Create("end", new FieldEnd(), Context),
        KeyBinding.Create("enter", new FieldSubmit(), Context),
        KeyBinding.Create("escape", new FieldCancel(), Context));

    private static bool IsEmpty(Range range) => range.Start.Value == range.End.Value;

    public int CursorOffset => SelectionReversed ? SelectedRange.Start.Value : SelectedRange.End.Value;

    /// <summary>Replaces the whole text (without emitting <see cref="TextFieldEvent.Changed"/>) and selects it.</summary>
    public void SetContent(string text, Context<TextField> cx)
    {
        Content = text;
        SelectedRange = new Range(0, text.Length);
        SelectionReversed = false;
        MarkedRange = null;
        cx.Notify();
    }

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

    private int IndexForMousePosition(Point<Pixels> position)
    {
        if (Content.Length == 0 || LastBounds is not { } bounds || LastLayout is not { } line)
        {
            return 0;
        }
        return line.Layout.ClosestIndexForX(position.X - bounds.Left);
    }

    private int ClampOffset(int offset) => Math.Clamp(offset, 0, Content.Length);

    private Range ClampRange(Range range) => new(ClampOffset(range.Start.Value), ClampOffset(range.End.Value));

    private string Filter(string text)
    {
        text = text.Replace("\r", "", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        if (Accepts is { } accepts)
        {
            text = string.Concat(text.Where(accepts));
        }
        return text;
    }

    private void Backspace(Window window, Context<TextField> cx)
    {
        if (IsEmpty(SelectedRange))
        {
            int previous = PreviousBoundary(CursorOffset);
            if (previous == CursorOffset)
            {
                return;
            }
            SelectTo(previous, cx);
        }
        ReplaceTextInRange(null, "", window, cx);
    }

    private void Delete(Window window, Context<TextField> cx)
    {
        if (IsEmpty(SelectedRange))
        {
            int next = NextBoundary(CursorOffset);
            if (next == CursorOffset)
            {
                return;
            }
            SelectTo(next, cx);
        }
        ReplaceTextInRange(null, "", window, cx);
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
        text = Filter(text);
        Range r = range is { } given ? ClampRange(given) : MarkedRange ?? SelectedRange;
        if (Content.Length - (r.End.Value - r.Start.Value) + text.Length > MaxLength)
        {
            return;
        }
        Content = string.Concat(Content.AsSpan(0, r.Start.Value), text, Content.AsSpan(r.End.Value));
        int caret = r.Start.Value + text.Length;
        SelectedRange = new Range(caret, caret);
        SelectionReversed = false;
        MarkedRange = null;
        cx.Emit(TextFieldEvent.Changed);
        cx.Notify();
    }

    public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<TextField> cx)
    {
        newText = Filter(newText);
        Range r = range is { } given ? ClampRange(given) : MarkedRange ?? SelectedRange;
        int start = r.Start.Value;
        Content = string.Concat(Content.AsSpan(0, start), newText, Content.AsSpan(r.End.Value));
        MarkedRange = newText.Length > 0 ? new Range(start, start + newText.Length) : null;
        SelectedRange = newSelectedRange is { } selected
            ? ClampRange(new Range(start + Math.Min(selected.Start.Value, newText.Length), start + Math.Min(selected.End.Value, newText.Length)))
            : new Range(start + newText.Length, start + newText.Length);
        SelectionReversed = false;
        cx.Emit(TextFieldEvent.Changed);
        cx.Notify();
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
            .KeyContext(Context)
            .TrackFocus(FocusHandle)
            .Cursor(CursorStyle.IBeam)
            .OnAction(cx.Listener<FieldBackspace>((v, _, w, c) => v.Backspace(w, c)))
            .OnAction(cx.Listener<FieldDelete>((v, _, w, c) => v.Delete(w, c)))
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
                if (c.App.ReadFromClipboard() is { Text.Length: > 0 } item)
                {
                    v.ReplaceTextInRange(null, item.Text, w, c);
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
            .OnAction(cx.Listener<FieldSubmit>((_, _, _, c) => c.Emit(TextFieldEvent.Submitted)))
            .OnAction(cx.Listener<FieldCancel>((_, _, _, c) => c.Emit(TextFieldEvent.Cancelled)))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) =>
            {
                v._selecting = true;
                w.Focus(v.FocusHandle);
                if (e.Modifiers.Has(Modifiers.Shift))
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
            .H(Px(26))
            .WFull()
            .Px(Px(8))
            .Rounded(Px(Theme.RadiusSmall + 1))
            .Bg(theme.Control)
            .Border1()
            .BorderColor(focused ? theme.Accent : theme.Border)
            .Shadow(focused ? [new BoxShadow(theme.FocusRing, new Point<Pixels>(Px(0), Px(0)), Px(0), Px(3), false)] : theme.ControlShadow)
            .TextSize(Px(Theme.TextBody))
            .LineHeight(Px(18))
            .TextColor(theme.Text)
            .OverflowHidden()
            .Child(new TextFieldElement(cx.Entity, theme));
    }
}

/// <summary>Paints the field's line, selection and caret, and registers the input handler.</summary>
internal sealed class TextFieldElement(Entity<TextField> input, Theme theme) : Element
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
        TextStyle style = window.TextStyle();
        (string displayText, Hsla color) = content.Length == 0 ? (state.Placeholder, theme.TertiaryText) : (content, style.Color);
        TextRun run = style.ToRun(displayText.Length) with { Color = color, BackgroundColor = null, Underline = null, Strikethrough = null };
        TextRun[] runs = state.MarkedRange is { } marked && content.Length > 0
            ? [.. new[]
            {
                run with { Length = marked.Start.Value },
                run with { Length = marked.End.Value - marked.Start.Value, Underline = new UnderlineStyle(Px(1), run.Color, false) },
                run with { Length = displayText.Length - marked.End.Value },
            }.Where(r => r.Length > 0)]
            : [run];
        ShapedLine line = cx.TextSystem.ShapeLine(displayText, style.FontSize.ToPixels(window.RemSize), runs);
        Range selected = state.SelectedRange;
        if (selected.Start.Value == selected.End.Value || content.Length == 0)
        {
            _selection = null;
            Pixels x = content.Length == 0 ? Px(0) : line.Layout.XForIndex(state.CursorOffset);
            _cursor = PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(bounds.Left + x, bounds.Top + Px(1)), new Size<Pixels>(Px(1.5f), bounds.Size.Height - Px(2))), theme.Accent);
        }
        else
        {
            _selection = PaintQuad.Fill(
                Bounds<Pixels>.FromCorners(
                    new Point<Pixels>(bounds.Left + line.Layout.XForIndex(selected.Start.Value), bounds.Top),
                    new Point<Pixels>(bounds.Left + line.Layout.XForIndex(selected.End.Value), bounds.Bottom)),
                theme.Accent.Opacity(0.25f));
            _cursor = null;
        }
        _line = line;
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        FocusHandle focus = input.Read(cx).FocusHandle;
        window.HandleInput(focus, new ElementInputHandler<TextField>(input, bounds));
        if (_selection is { } selection)
        {
            window.PaintQuad(selection);
        }
        ShapedLine line = _line!;
        line.Paint(bounds.Origin, window.LineHeight(), window);
        if (focus.IsFocused(window) && _cursor is { } cursor)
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
