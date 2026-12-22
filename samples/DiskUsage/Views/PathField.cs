using System.Globalization;

namespace Gpui.Samples.DiskUsage;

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
public sealed record FieldCopy : IAction;
public sealed record FieldCut : IAction;
public sealed record FieldSubmit : IAction;

/// <summary>Raised when Return is pressed in the field.</summary>
public sealed record PathSubmitted(string Path);

/// <summary>
/// The single-line folder path field in the toolbar (adapted from the Input example's <c>TextInput</c>): typing,
/// selection with the mouse and shift-arrows, clipboard, and Return to scan the typed path.
/// </summary>
public sealed class PathField : IRender<PathField>, IEntityInputHandler<PathField>, IEventEmitter<PathSubmitted>
{
    public const string KeyContext = "PathField";

    public required FocusHandle FocusHandle { get; init; }
    public string Content { get; private set; } = "";
    public string Placeholder { get; init; } = "";
    public Range SelectedRange { get; set; } = new(0, 0);
    public bool SelectionReversed { get; set; }
    public Range? MarkedRange { get; set; }
    internal ShapedLine? LastLayout { get; set; }
    internal Bounds<Pixels>? LastBounds { get; set; }
    private bool _selecting;

    public static void BindKeys(App cx) =>
        cx.BindKeys(
            KeyBinding.Create("backspace", new FieldBackspace(), KeyContext),
            KeyBinding.Create("delete", new FieldDelete(), KeyContext),
            KeyBinding.Create("left", new FieldLeft(), KeyContext),
            KeyBinding.Create("right", new FieldRight(), KeyContext),
            KeyBinding.Create("shift-left", new FieldSelectLeft(), KeyContext),
            KeyBinding.Create("shift-right", new FieldSelectRight(), KeyContext),
            KeyBinding.Create("secondary-a", new FieldSelectAll(), KeyContext),
            KeyBinding.Create("secondary-v", new FieldPaste(), KeyContext),
            KeyBinding.Create("secondary-c", new FieldCopy(), KeyContext),
            KeyBinding.Create("secondary-x", new FieldCut(), KeyContext),
            KeyBinding.Create("home", new FieldHome(), KeyContext),
            KeyBinding.Create("end", new FieldEnd(), KeyContext),
            KeyBinding.Create("enter", new FieldSubmit(), KeyContext));

    public void SetText(string text, Context<PathField> cx)
    {
        Content = text;
        SelectedRange = new Range(text.Length, text.Length);
        SelectionReversed = false;
        MarkedRange = null;
        cx.Notify();
    }

    private static bool IsEmpty(Range range) => range.Start.Value == range.End.Value;

    public int CursorOffset => SelectionReversed ? SelectedRange.Start.Value : SelectedRange.End.Value;

    private void MoveTo(int offset, Context<PathField> cx)
    {
        SelectedRange = new Range(offset, offset);
        SelectionReversed = false;
        cx.Notify();
    }

    private void SelectTo(int offset, Context<PathField> cx)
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
        for (int i = 0; i < Content.Length && i < offset; i += StringInfo.GetNextTextElementLength(Content, i))
        {
            previous = i;
        }
        return previous;
    }

    private int NextBoundary(int offset)
    {
        for (int i = 0; i < Content.Length; i += StringInfo.GetNextTextElementLength(Content, i))
        {
            if (i > offset)
            {
                return i;
            }
        }
        return Content.Length;
    }

    private void Erase(bool backwards, Window window, Context<PathField> cx)
    {
        if (IsEmpty(SelectedRange))
        {
            int target = backwards ? PreviousBoundary(CursorOffset) : NextBoundary(CursorOffset);
            if (target == CursorOffset)
            {
                return;
            }
            SelectTo(target, cx);
        }
        ReplaceTextInRange(null, "", window, cx);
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

    // ---- IEntityInputHandler ----------------------------------------------------------------

    public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<PathField> cx)
    {
        Range clamped = ClampRange(range);
        adjustedRange = clamped;
        return Content[clamped];
    }

    public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<PathField> cx) =>
        new Utf16Selection(SelectedRange, SelectionReversed);

    public Range? MarkedTextRange(Window window, Context<PathField> cx) => MarkedRange;

    public void UnmarkText(Window window, Context<PathField> cx)
    {
        MarkedRange = null;
        cx.Notify();
    }

    public void ReplaceTextInRange(Range? range, string text, Window window, Context<PathField> cx)
    {
        text = text.Replace("\n", "", StringComparison.Ordinal);
        Range r = range is { } given ? ClampRange(given) : MarkedRange ?? SelectedRange;
        Content = string.Concat(Content.AsSpan(0, r.Start.Value), text, Content.AsSpan(r.End.Value));
        int caret = r.Start.Value + text.Length;
        SelectedRange = new Range(caret, caret);
        SelectionReversed = false;
        MarkedRange = null;
        cx.Notify();
    }

    public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<PathField> cx)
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
    }

    public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<PathField> cx)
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

    public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<PathField> cx)
    {
        if (LastBounds?.Localize(point) is not { } linePoint || LastLayout is not { } layout || layout.Text != Content)
        {
            return null;
        }
        return layout.Layout.ClosestIndexForX(linePoint.X);
    }

    // ---- Render ---------------------------------------------------------------------------

    public IIntoElement Render(Window window, Context<PathField> cx)
    {
        Theme theme = Theme.For(window);
        bool focused = FocusHandle.IsFocused(window);
        return Div()
            .WithId("path-field")
            .KeyContext(KeyContext)
            .TrackFocus(FocusHandle)
            .Cursor(CursorStyle.IBeam)
            .OnAction(cx.Listener<FieldBackspace>((v, _, w, c) => v.Erase(true, w, c)))
            .OnAction(cx.Listener<FieldDelete>((v, _, w, c) => v.Erase(false, w, c)))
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
            .OnAction(cx.Listener<FieldSubmit>((v, _, _, c) => c.Emit(new PathSubmitted(v.Content.Trim()))))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) =>
            {
                v._selecting = true;
                w.Focus(v.FocusHandle);
                if (e.Modifiers.Has(Modifiers.Shift))
                {
                    v.SelectTo(v.IndexForMousePosition(e.Position), c);
                }
                else if (e.ClickCount >= 2)
                {
                    v.MoveTo(0, c);
                    v.SelectTo(v.Content.Length, c);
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
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(6))
            .H(Px(26))
            .WFull()
            .Px(Px(8))
            .RoundedMd()
            .Bg(theme.Control)
            .Border1()
            .BorderColor(focused ? theme.Accent.WithAlpha(0.7f) : theme.Border)
            .Shadow(focused ? [new BoxShadow(theme.FocusRing, default, Px(0), Px(3), false)] : theme.ControlShadow)
            .Child(Icons.Icon("folder", theme.SecondaryText, 14))
            .Child(Div().Flex1().MinW0().OverflowHidden().LineHeight(Px(16)).Child(new PathFieldElement(cx.Entity, theme)));
    }
}

/// <summary>Paints the field's line, selection and caret, and registers the input handler.</summary>
internal sealed class PathFieldElement(Entity<PathField> field, Theme theme) : Element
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
        PathField state = field.Read(cx);
        string content = state.Content;
        TextStyle style = window.TextStyle();
        (string text, Hsla color) = content.Length == 0 ? (state.Placeholder, theme.TertiaryText) : (content, theme.Text);
        TextRun run = style.ToRun(text.Length) with { Color = color, BackgroundColor = null, Underline = null, Strikethrough = null };
        Pixels fontSize = style.FontSize.ToPixels(window.RemSize);
        ShapedLine line = cx.TextSystem.ShapeLine(text, fontSize, [run]);
        Range selected = state.SelectedRange;
        if (selected.Start.Value == selected.End.Value)
        {
            _selection = null;
            Pixels x = content.Length == 0 ? Px(0) : line.Layout.XForIndex(state.CursorOffset);
            _cursor = PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(bounds.Left + x, bounds.Top), new Size<Pixels>(Px(1.5f), bounds.Size.Height)), theme.Accent);
        }
        else
        {
            _selection = PaintQuad.Fill(
                Bounds<Pixels>.FromCorners(
                    new Point<Pixels>(bounds.Left + line.Layout.XForIndex(selected.Start.Value), bounds.Top),
                    new Point<Pixels>(bounds.Left + line.Layout.XForIndex(selected.End.Value), bounds.Bottom)),
                theme.Accent.WithAlpha(0.25f));
            _cursor = null;
        }
        _line = line;
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        FocusHandle focus = field.Read(cx).FocusHandle;
        window.HandleInput(focus, new ElementInputHandler<PathField>(field, bounds));
        bool focused = focus.IsFocused(window);
        if (focused && _selection is { } selection)
        {
            window.PaintQuad(selection);
        }
        ShapedLine line = _line!;
        line.Paint(bounds.Origin, window.LineHeight(), window);
        if (focused && _cursor is { } cursor)
        {
            window.PaintQuad(cursor);
        }
        field.Update(cx, (state, _) =>
        {
            state.LastLayout = line;
            state.LastBounds = bounds;
        });
    }
}
