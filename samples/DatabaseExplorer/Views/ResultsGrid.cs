using System.Globalization;
using System.Text;

namespace Gpui.Samples.DatabaseExplorer;

public sealed record GridUp : IAction;
public sealed record GridDown : IAction;
public sealed record GridPageUp : IAction;
public sealed record GridPageDown : IAction;
public sealed record GridCopyRow : IAction;

/// <summary>
/// The results grid (port of cellar's <c>DataGrid</c>, read-only): a sticky header with each column's name and type,
/// row numbers, rows virtualized in both directions (only the visible rows and columns are built), auto-sized columns
/// the user can resize by dragging a header edge (double-click refits), click-to-sort headers, NULL dimmed, numbers
/// right-aligned, a selectable row, and overlay scrollbars.
/// </summary>
public sealed class ResultsGrid : IRender<ResultsGrid>
{
    public const float RowHeight = 26;
    public const float HeaderHeight = 30;
    public const float CellFontSize = 12.5f;
    private const float ScrollbarThickness = 7;

    public ResultsGrid(FocusHandle focusHandle) => FocusHandle = focusHandle;

    public FocusHandle FocusHandle { get; }
    public QueryResult? Result { get; private set; }
    public ColumnSizing Sizing { get; } = new();
    public float ScrollX { get; private set; }
    public float ScrollY { get; private set; }
    /// <summary>The selected row, as a display position (after sorting).</summary>
    public int? SelectedRow { get; private set; }
    public int SortColumn { get; private set; } = -1;
    public SortDirection SortDirection { get; private set; }

    /// <summary>The size of the scrolling body from the last frame (rows area, below the header).</summary>
    public Size<Pixels> Viewport { get; internal set; }

    private int[] _order = [];
    private (int Column, float StartX, float StartWidth)? _resizing;
    private (bool Vertical, float StartMouse, float StartScroll)? _thumbDrag;
    private bool _suppressSort;

    public int RowCount => Result?.Rows.Count ?? 0;

    /// <summary>The width of the row-number column.</summary>
    public float GutterWidth => 18 + (7.2f * Math.Max(2, Digits(RowCount)));

    private static int Digits(int value)
    {
        int digits = 1;
        while (value >= 10)
        {
            value /= 10;
            digits++;
        }
        return digits;
    }

    /// <summary>Row-number labels, formatted once per result (painting a frame doesn't format numbers).</summary>
    private string?[] _rowLabels = [];

    private string RowLabel(int sourceRow) =>
        _rowLabels[sourceRow] ??= (sourceRow + 1).ToString(CultureInfo.InvariantCulture);

    private float ContentWidth => GutterWidth + Sizing.TotalWidth;
    private float ContentHeight => RowCount * RowHeight;
    private float MaxScrollX => Math.Max(0, ContentWidth - Viewport.Width.Value);
    private float MaxScrollY => Math.Max(0, ContentHeight - Viewport.Height.Value);

    /// <summary>Shows a new result: columns fitted to their content, scrolled to the top, unsorted.</summary>
    public void SetResult(QueryResult result, App cx)
    {
        Result = result;
        _rowLabels = new string?[result.Rows.Count];
        _order = ResultSorter.Order(result, 0, SortDirection.None);
        SortColumn = -1;
        SortDirection = SortDirection.None;
        Sizing.Fit(result, text => MeasureCell(text, cx), column => MeasureHeader(column, cx));
        ScrollX = ScrollY = 0;
        SelectedRow = null;
    }

    public void Clear()
    {
        Result = null;
        _order = [];
        ScrollX = ScrollY = 0;
        SelectedRow = null;
    }

    /// <summary>The result row shown at display position <paramref name="position"/>.</summary>
    public CellValue[] RowAt(int position) => Result!.Rows[_order[position]];

    public void ToggleSort(int column)
    {
        if (Result is null)
        {
            return;
        }
        SortDirection = column == SortColumn ? ResultSorter.Next(SortDirection) : SortDirection.Ascending;
        SortColumn = SortDirection == SortDirection.None ? -1 : column;
        int? selected = SelectedRow is { } row ? _order[row] : null;
        _order = ResultSorter.Order(Result, Math.Max(0, column), SortDirection);
        SelectedRow = selected is { } source ? Array.IndexOf(_order, source) : null;
    }

    public void ScrollBy(float dx, float dy)
    {
        ScrollX = Math.Clamp(ScrollX + dx, 0, MaxScrollX);
        ScrollY = Math.Clamp(ScrollY + dy, 0, MaxScrollY);
    }

    public void Select(int? row)
    {
        if (row is not { } r || RowCount == 0)
        {
            SelectedRow = null;
            return;
        }
        r = Math.Clamp(r, 0, RowCount - 1);
        SelectedRow = r;
        float top = r * RowHeight, bottom = top + RowHeight;
        if (top < ScrollY)
        {
            ScrollY = top;
        }
        else if (bottom > ScrollY + Viewport.Height.Value)
        {
            ScrollY = Math.Min(bottom - Viewport.Height.Value, MaxScrollY);
        }
    }

    /// <summary>The selected row as tab-separated values (NULL as empty), for the clipboard.</summary>
    public string? SelectedRowText()
    {
        if (SelectedRow is not { } row || Result is null)
        {
            return null;
        }
        var text = new StringBuilder();
        CellValue[] cells = RowAt(row);
        for (int i = 0; i < cells.Length; i++)
        {
            text.Append(i > 0 ? "\t" : "").Append(cells[i].IsNull ? "" : cells[i].Display);
        }
        return text.ToString();
    }

    /// <summary>Visible display rows for the current scroll offset.</summary>
    public Range VisibleRows()
    {
        int first = Math.Max(0, (int)(ScrollY / RowHeight));
        int last = Math.Min(RowCount, (int)MathF.Ceiling((ScrollY + Viewport.Height.Value) / RowHeight) + 1);
        return new Range(first, Math.Max(first, last));
    }

    internal static float MeasureCell(string text, App cx) =>
        cx.TextSystem.ShapeLine(text, Px(CellFontSize), [new TextRun(text.Length, Font.Create(Theme.FontFamily), default, null, null, null)]).Width.Value;

    internal static float MeasureHeader(ColumnInfo column, App cx)
    {
        Font font = Font.Create(Theme.FontFamily) with { Weight = FontWeight.Semibold };
        float name = cx.TextSystem.ShapeLine(column.Name, Px(CellFontSize), [new TextRun(column.Name.Length, font, default, null, null, null)]).Width.Value;
        float type = column.DataType.Length == 0 ? 0 : ColumnSizing.HeaderGap + cx.TextSystem.ShapeLine(column.DataType, Px(Theme.TextSmall), [new TextRun(column.DataType.Length, Font.Create(Theme.FontFamily), default, null, null, null)]).Width.Value;
        return name + type + 14; // room for the sort arrow
    }

    // ---- Input ---------------------------------------------------------------------------------------

    private void OnScroll(ScrollWheelEvent e, Context<ResultsGrid> cx)
    {
        Point<Pixels> delta = e.Delta.PixelDelta(Px(RowHeight));
        float dx = -delta.X.Value, dy = -delta.Y.Value;
        if (e.Modifiers.Has(Modifiers.Shift) && dx == 0)
        {
            (dx, dy) = (dy, 0);
        }
        float x = ScrollX, y = ScrollY;
        ScrollBy(dx, dy);
        if (x != ScrollX || y != ScrollY)
        {
            cx.Notify();
        }
    }

    private void OnMouseMove(MouseMoveEvent e, Context<ResultsGrid> cx)
    {
        if (!e.Dragging)
        {
            _resizing = null;
            _thumbDrag = null;
            return;
        }
        if (_resizing is { } resize)
        {
            Sizing.Resize(resize.Column, resize.StartWidth + (e.Position.X.Value - resize.StartX));
            ScrollBy(0, 0);
            cx.Notify();
        }
        else if (_thumbDrag is { } drag)
        {
            float mouse = drag.Vertical ? e.Position.Y.Value : e.Position.X.Value;
            float track = drag.Vertical ? Viewport.Height.Value : Viewport.Width.Value;
            float content = drag.Vertical ? ContentHeight : ContentWidth;
            float scroll = drag.StartScroll + ((mouse - drag.StartMouse) * content / Math.Max(1, track));
            if (drag.Vertical)
            {
                ScrollY = Math.Clamp(scroll, 0, MaxScrollY);
            }
            else
            {
                ScrollX = Math.Clamp(scroll, 0, MaxScrollX);
            }
            cx.Notify();
        }
    }

    private void BeginResize(int column, MouseDownEvent e, Context<ResultsGrid> cx)
    {
        _suppressSort = true;
        if (e.ClickCount == 2 && Result is not null)
        {
            Sizing.AutoFit(column, Result, text => MeasureCell(text, cx.App), c => MeasureHeader(c, cx.App));
            _resizing = null;
        }
        else
        {
            _resizing = (column, e.Position.X.Value, Sizing.Widths[column]);
        }
        cx.Notify();
    }

    // ---- Render --------------------------------------------------------------------------------------

    public IIntoElement Render(Window window, Context<ResultsGrid> cx)
    {
        Theme theme = Theme.For(window);
        if (Result is null)
        {
            return Div().SizeFull();
        }
        Entity<ResultsGrid> entity = cx.Entity;
        return Div()
            .WithId("results-grid")
            .KeyContext("ResultsGrid")
            .TrackFocus(FocusHandle)
            .Flex()
            .FlexCol()
            .SizeFull()
            .Bg(theme.Surface)
            .OnScrollWheel(cx.Listener<ScrollWheelEvent>((v, e, _, c) => v.OnScroll(e, c)))
            .OnMouseMove(cx.Listener<MouseMoveEvent>((v, e, _, c) => v.OnMouseMove(e, c)))
            .OnMouseUp(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => { v._resizing = null; v._thumbDrag = null; }))
            .OnMouseUpOut(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => { v._resizing = null; v._thumbDrag = null; }))
            .OnAction(cx.Listener<GridUp>((v, _, _, c) => { v.Select((v.SelectedRow ?? 1) - 1); c.Notify(); }))
            .OnAction(cx.Listener<GridDown>((v, _, _, c) => { v.Select((v.SelectedRow ?? -1) + 1); c.Notify(); }))
            .OnAction(cx.Listener<GridPageUp>((v, _, _, c) => { v.Select((v.SelectedRow ?? 0) - v.PageRows); c.Notify(); }))
            .OnAction(cx.Listener<GridPageDown>((v, _, _, c) => { v.Select((v.SelectedRow ?? 0) + v.PageRows); c.Notify(); }))
            .OnAction(cx.Listener<GridCopyRow>((v, _, _, c) =>
            {
                if (v.SelectedRowText() is { } text)
                {
                    c.App.WriteToClipboard(new ClipboardItem(text));
                }
            }))
            .Child(new ViewportElement(
                (size, app) =>
                {
                    // The rows area is below the header; virtualize against it.
                    ResultsGrid grid = entity.Read(app);
                    grid.Viewport = new Size<Pixels>(size.Width, Pixels.Max(Px(0), size.Height - Px(HeaderHeight)));
                    grid.ScrollBy(0, 0);
                },
                (_, app) => app.Update(entity, (grid, gcx) => grid.Content(theme, gcx))));
    }

    /// <summary>The header and the visible rows, for the current viewport and scroll offsets.</summary>
    private Div Content(Theme theme, Context<ResultsGrid> cx)
    {
        QueryResult result = Result!;
        Range columns = Sizing.VisibleColumns(ScrollX, Math.Max(0, Viewport.Width.Value - GutterWidth));
        Range rows = VisibleRows();
        float gutter = GutterWidth;

        Div header = Div()
            .WithId("grid-header")
            .Relative()
            .FlexShrink0()
            .H(Px(HeaderHeight))
            .WFull()
            .Bg(theme.Surface)
            .BorderB1()
            .BorderColor(theme.Separator)
            .TextSize(Px(CellFontSize))
            .OverflowHidden();
        for (int column = columns.Start.Value; column < columns.End.Value; column++)
        {
            header = header.Child(HeaderCell(column, result.Columns[column], gutter + Sizing.Left(column) - ScrollX, theme, cx));
        }
        // Resize handles straddle the column edges, above the cells.
        for (int column = columns.Start.Value; column < columns.End.Value; column++)
        {
            header = header.Child(ResizeHandle(column, gutter + Sizing.Left(column) + Sizing.Widths[column] - ScrollX, cx));
        }
        // The row-number corner sits above scrolled headers.
        header = header.Child(Div().Absolute().Left(Px(0)).Top(Px(0)).H(Px(HeaderHeight)).W(Px(gutter)).Bg(theme.Surface).BorderR1().BorderColor(theme.Separator));

        Div body = Div()
            .WithId("grid-body")
            .Relative()
            .Flex1()
            .MinH0()
            .WFull()
            .OverflowHidden()
            .TextSize(Px(CellFontSize));
        for (int row = rows.Start.Value; row < rows.End.Value; row++)
        {
            body = body.Child(RenderRow(row, columns, gutter, theme, cx));
        }
        body = body.Child(Div().Absolute().Left(Px(0)).Top(Px(0)).Bottom(Px(0)).W(Px(gutter)).BorderR1().BorderColor(theme.Separator));
        if (RowCount == 0)
        {
            body = body.Child(Div().Absolute().Left(Px(gutter)).Right(Px(0)).Top(Px(24)).Flex().JustifyCenter().TextColor(theme.SecondaryText).Child("No rows"));
        }
        AddScrollbars(ref body, theme, cx);
        return Div().Flex().FlexCol().SizeFull().Child(header).Child(body);
    }

    private int PageRows => Math.Max(1, (int)(Viewport.Height.Value / RowHeight) - 1);

    private Div HeaderCell(int column, ColumnInfo info, float x, Theme theme, Context<ResultsGrid> cx)
    {
        float width = Sizing.Widths[column];
        bool sorted = SortColumn == column && SortDirection != SortDirection.None;
        Div cell = Div()
            .WithId(ElementId.Named("header", (ulong)column))
            .Absolute()
            .Left(Px(x))
            .Top(Px(0))
            .W(Px(width))
            .H(Px(HeaderHeight))
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(ColumnSizing.HeaderGap))
            .Pl(Px(10))
            .Pr(Px(12))
            .BorderR1()
            .BorderColor(theme.Separator)
            .OverflowHidden()
            .Hover(s => s.Bg(theme.RowHover))
            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) =>
            {
                // A click that started on the resize handle resizes, not sorts (cellar's suppress_sort).
                if (!v._suppressSort)
                {
                    v.ToggleSort(column);
                    c.Notify();
                }
                v._suppressSort = false;
            }))
            .Child(Div().FlexShrink().MinW0().Truncate().FontWeight(FontWeight.Semibold).Child(info.Name))
            .When(info.DataType.Length > 0, d => d.Child(Div().FlexShrink0().TextSize(Px(Theme.TextSmall)).TextColor(theme.TertiaryText).Child(info.DataType)))
            .Child(Div().Flex1())
            .When(sorted, d => d.Child(Icons.Icon(SortDirection == SortDirection.Ascending ? Icons.SortUp : Icons.SortDown, theme.Accent, 12)));
        return cell;
    }

    /// <summary>The grab area on a column's right edge: drag to resize, double-click to refit.</summary>
    private Div ResizeHandle(int column, float edge, Context<ResultsGrid> cx) =>
        Div()
            .WithId(ElementId.Named("resize", (ulong)column))
            .Absolute()
            .Left(Px(edge - (ResizeHandleWidth / 2)))
            .Top(Px(0))
            .H(Px(HeaderHeight))
            .W(Px(ResizeHandleWidth))
            .Cursor(CursorStyle.ResizeLeftRight)
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, _, c) => v.BeginResize(column, e, c)));

    public const float ResizeHandleWidth = 8;

    private Div RenderRow(int row, Range columns, float gutter, Theme theme, Context<ResultsGrid> cx)
    {
        bool selected = SelectedRow == row;
        CellValue[] cells = RowAt(row);
        Hsla text = selected ? theme.SelectionText : theme.Text;
        Hsla dim = selected ? theme.SelectionText with { A = 0.7f } : theme.TertiaryText;
        Div div = Div()
            .WithId(ElementId.Named("row", (ulong)row))
            .Absolute()
            .Left(Px(0))
            .Right(Px(0))
            .Top(Px((row * RowHeight) - ScrollY))
            .H(Px(RowHeight))
            .TextColor(text)
            .When(selected, d => d.Bg(theme.Selection))
            .When(!selected && row % 2 == 1, d => d.Bg(theme.RowHover with { A = theme.RowHover.A * 0.6f }))
            .When(!selected, d => d.Hover(s => s.Bg(theme.RowHover)))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, _, w, c) =>
            {
                w.Focus(v.FocusHandle);
                v.Select(row);
                c.Notify();
            }));
        for (int column = columns.Start.Value; column < columns.End.Value; column++)
        {
            CellValue cell = cells[column];
            float x = gutter + Sizing.Left(column) - ScrollX;
            Div content = Div()
                .Absolute()
                .Left(Px(x))
                .Top(Px(0))
                .W(Px(Sizing.Widths[column]))
                .H(Px(RowHeight))
                .Px(Px(10))
                .Flex()
                .ItemsCenter()
                .OverflowHidden()
                .When(cell.IsNumeric, d => d.JustifyEnd())
                .Child(Div().MinW0().Truncate().When(cell.IsNull, d => d.TextColor(dim).Italic()).Child(cell.Display));
            div = div.Child(content);
        }
        // Row number, drawn over horizontally scrolled cells.
        div = div.Child(Div()
            .Absolute()
            .Left(Px(0))
            .Top(Px(0))
            .W(Px(gutter))
            .H(Px(RowHeight))
            .Flex()
            .ItemsCenter()
            .JustifyEnd()
            .Pr(Px(8))
            .Bg(selected ? theme.Selection : theme.Surface)
            .TextSize(Px(Theme.TextSmall))
            .TextColor(dim)
            .Child(RowLabel(_order[row])));
        return div;
    }

    private void AddScrollbars(ref Div body, Theme theme, Context<ResultsGrid> cx)
    {
        float viewW = Viewport.Width.Value, viewH = Viewport.Height.Value;
        Hsla thumb = theme.SecondaryText with { A = theme.IsDark ? 0.45f : 0.4f };
        if (MaxScrollY > 0 && viewH > 0)
        {
            float length = Math.Max(28, viewH * viewH / ContentHeight);
            float offset = (viewH - length) * (ScrollY / MaxScrollY);
            body = body.Child(Div()
                .WithId("vscroll")
                .Absolute()
                .Right(Px(2))
                .Top(Px(offset))
                .W(Px(ScrollbarThickness))
                .H(Px(length))
                .RoundedFull()
                .Bg(thumb)
                .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, _, c) => v._thumbDrag = (true, e.Position.Y.Value, v.ScrollY))));
        }
        if (MaxScrollX > 0 && viewW > 0)
        {
            float track = viewW - GutterWidth;
            float length = Math.Max(28, track * viewW / ContentWidth);
            float offset = GutterWidth + ((track - length) * (ScrollX / MaxScrollX));
            body = body.Child(Div()
                .WithId("hscroll")
                .Absolute()
                .Bottom(Px(2))
                .Left(Px(offset))
                .H(Px(ScrollbarThickness))
                .W(Px(length))
                .RoundedFull()
                .Bg(thumb)
                .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, _, c) => v._thumbDrag = (false, e.Position.X.Value, v.ScrollX))));
        }
    }

    public static void BindKeys(App cx) => cx.BindKeys(
        KeyBinding.Create("up", new GridUp(), "ResultsGrid"),
        KeyBinding.Create("down", new GridDown(), "ResultsGrid"),
        KeyBinding.Create("pageup", new GridPageUp(), "ResultsGrid"),
        KeyBinding.Create("pagedown", new GridPageDown(), "ResultsGrid"),
        KeyBinding.Create("secondary-c", new GridCopyRow(), "ResultsGrid"));
}
