using System.Globalization;
using System.Text;

namespace Gpui.Samples.DatabaseExplorer;

public sealed record GridUp : IAction;
public sealed record GridDown : IAction;
public sealed record GridLeft : IAction;
public sealed record GridRight : IAction;
public sealed record GridPageUp : IAction;
public sealed record GridPageDown : IAction;
public sealed record GridCopyRow : IAction;
public sealed record GridEditCell : IAction;
public sealed record GridSetNull : IAction;

/// <summary>
/// The results grid (port of cellar's <c>DataGrid</c>): a sticky header with each column's name and type, row numbers,
/// rows virtualized in both directions (only the visible rows and columns are built), auto-sized columns the user can
/// resize by dragging a header edge (double-click refits), click-to-sort headers, a quick filter, NULL dimmed, numbers
/// right-aligned, a selected row and cell, overlay scrollbars, and cell editing: when the result maps to one table with
/// its key (<see cref="QueryResult.EditTarget"/>), double-click a cell or press Return to edit it; Return keeps the new
/// value as a pending edit (tinted), Escape cancels; <see cref="Edits"/> holds them until the explorer commits them.
/// Styled from the theme: row height and type from its metrics, the macOS accent row or the Fluent fill and pill.
/// </summary>
public sealed class ResultsGrid : IRender<ResultsGrid>
{
    public ResultsGrid(FocusHandle focusHandle, Entity<TextField> cellEditor, Theme theme)
    {
        FocusHandle = focusHandle;
        CellEditor = cellEditor;
        _theme = theme;
    }

    public FocusHandle FocusHandle { get; }

    /// <summary>How the selected row was last drawn (tests check it stays active while the cell editor has focus).</summary>
    public RowSelection RenderedSelection { get; private set; }
    /// <summary>The field shown over a cell while it is edited.</summary>
    public Entity<TextField> CellEditor { get; }
    public QueryResult? Result { get; private set; }
    public ColumnSizing Sizing { get; } = new();
    public float ScrollX { get; private set; }
    public float ScrollY { get; private set; }
    /// <summary>The selected row, as a display position (after sorting and filtering).</summary>
    public int? SelectedRow { get; private set; }
    /// <summary>The selected cell's column (Return edits it).</summary>
    public int SelectedColumn { get; private set; }
    public int SortColumn { get; private set; } = -1;
    public SortDirection SortDirection { get; private set; }
    /// <summary>The quick filter's text (rows where any cell contains it).</summary>
    public string Filter { get; private set; } = "";
    /// <summary>Uncommitted edits, by result row.</summary>
    public CellEdits Edits { get; } = new();
    /// <summary>The cell being edited, as a result row and column.</summary>
    public CellRef? EditingCell { get; private set; }
    /// <summary>Where the cell context menu is open, and for which cell.</summary>
    public (Point<Pixels> Position, CellRef Cell)? Menu { get; private set; }

    /// <summary>The size of the scrolling body from the last frame (rows area, below the header).</summary>
    public Size<Pixels> Viewport { get; internal set; }

    private Theme _theme;
    private int[] _sorted = [];
    private int[] _order = [];
    private (int Column, float StartX, float StartWidth)? _resizing;
    private (bool Vertical, float StartMouse, float StartScroll)? _thumbDrag;
    private bool _suppressSort;
    private bool _refocus;

    /// <summary>Rows shown (after the filter).</summary>
    public int RowCount => _order.Length;
    /// <summary>Rows in the result.</summary>
    public int TotalRows => Result?.Rows.Count ?? 0;

    public float RowHeight => RowHeightFor(_theme);
    public float HeaderHeight => HeaderHeightFor(_theme);
    public float CellFontSize => CellFontSizeFor(_theme);

    public static float RowHeightFor(Theme theme) => theme.Metrics.RowHeight;
    public static float HeaderHeightFor(Theme theme) => theme.IsWindows ? 32 : 30;
    /// <summary>Grid text: a little under body size (macOS 12.5 next to 13; Fluent 13 next to 14), as data grids use.</summary>
    public static float CellFontSizeFor(Theme theme) => theme.IsWindows ? 13 : 12.5f;
    private float ScrollbarThickness => _theme.IsWindows ? 5 : 7;

    /// <summary>The width of the row-number column.</summary>
    public float GutterWidth => 18 + (7.2f * Math.Max(2, Digits(TotalRows)));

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

    /// <summary>Shows a new result: columns fitted to their content, scrolled to the top, unsorted, no edits.</summary>
    public void SetResult(QueryResult result, App cx)
    {
        Result = result;
        _rowLabels = new string?[result.Rows.Count];
        _sorted = ResultSorter.Order(result, 0, SortDirection.None);
        _order = ResultFilter.Apply(result, _sorted, Filter);
        SortColumn = -1;
        SortDirection = SortDirection.None;
        Fit(cx);
        ScrollX = ScrollY = 0;
        SelectedRow = null;
        SelectedColumn = 0;
        Edits.Clear();
        EditingCell = null;
        Menu = null;
    }

    private void Fit(App cx)
    {
        if (Result is { } result)
        {
            Sizing.Fit(result, text => MeasureCell(text, cx), column => MeasureHeader(column, cx));
        }
    }

    public void Clear()
    {
        Result = null;
        _sorted = _order = [];
        ScrollX = ScrollY = 0;
        SelectedRow = null;
        Edits.Clear();
        EditingCell = null;
        Menu = null;
    }

    /// <summary>The result row shown at display position <paramref name="position"/>.</summary>
    public CellValue[] RowAt(int position) => Result!.Rows[_order[position]];

    /// <summary>The result row index shown at display position <paramref name="position"/>.</summary>
    public int SourceRow(int position) => _order[position];

    /// <summary>The result rows in display order (sorted and filtered).</summary>
    public IReadOnlyList<int> DisplayOrder => _order;

    /// <summary>What a cell shows: its pending value when edited, else the result's.</summary>
    public CellValue ShownValue(int sourceRow, int column)
    {
        if (Edits.TryGet(new CellRef(sourceRow, column), out string? value))
        {
            return value is null ? CellValue.Null : CellValue.FromText(value);
        }
        return Result!.Rows[sourceRow][column];
    }

    public void ToggleSort(int column)
    {
        if (Result is null)
        {
            return;
        }
        SortDirection = column == SortColumn ? ResultSorter.Next(SortDirection) : SortDirection.Ascending;
        SortColumn = SortDirection == SortDirection.None ? -1 : column;
        int? selected = SelectedRow is { } row ? _order[row] : null;
        _sorted = ResultSorter.Order(Result, Math.Max(0, column), SortDirection);
        _order = ResultFilter.Apply(Result, _sorted, Filter);
        SelectedRow = selected is { } source && Array.IndexOf(_order, source) is >= 0 and int at ? at : null;
    }

    /// <summary>Shows only rows where a cell contains <paramref name="filter"/> (ignoring case); keeps the selected row if it still shows.</summary>
    public void SetFilter(string filter)
    {
        if (filter == Filter)
        {
            return;
        }
        Filter = filter;
        if (Result is null)
        {
            return;
        }
        int? selected = SelectedRow is { } row ? _order[row] : null;
        _order = ResultFilter.Apply(Result, _sorted, filter);
        SelectedRow = selected is { } source && Array.IndexOf(_order, source) is >= 0 and int at ? at : null;
        ScrollY = Math.Clamp(ScrollY, 0, MaxScrollY);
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

    /// <summary>Selects the cell at display row <paramref name="row"/>, <paramref name="column"/>, scrolling it into view.</summary>
    public void SelectCell(int row, int column)
    {
        Select(row);
        if (Result is null || Result.Columns.Count == 0)
        {
            return;
        }
        SelectedColumn = Math.Clamp(column, 0, Result.Columns.Count - 1);
        float left = Sizing.Left(SelectedColumn), right = left + Sizing.Widths[SelectedColumn];
        float view = Math.Max(0, Viewport.Width.Value - GutterWidth);
        if (left < ScrollX)
        {
            ScrollX = left;
        }
        else if (right > ScrollX + view)
        {
            ScrollX = Math.Min(right - view, MaxScrollX);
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
        int source = _order[row];
        for (int i = 0; i < Result.Columns.Count; i++)
        {
            CellValue cell = ShownValue(source, i);
            text.Append(i > 0 ? "\t" : "").Append(cell.IsNull ? "" : cell.Display);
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

    internal float MeasureCell(string text, App cx) =>
        cx.TextSystem.ShapeLine(text, Px(CellFontSize), [new TextRun(text.Length, Font.Create(_theme.Font), default, null, null, null)]).Width.Value;

    internal float MeasureHeader(ColumnInfo column, App cx)
    {
        Font font = Font.Create(_theme.Font) with { Weight = FontWeight.Semibold };
        float name = cx.TextSystem.ShapeLine(column.Name, Px(CellFontSize), [new TextRun(column.Name.Length, font, default, null, null, null)]).Width.Value;
        float type = column.DataType.Length == 0 ? 0 : ColumnSizing.HeaderGap + cx.TextSystem.ShapeLine(column.DataType, Px(_theme.Metrics.CaptionText),
            [new TextRun(column.DataType.Length, Font.Create(_theme.Font), default, null, null, null)]).Width.Value;
        return name + type + 14; // room for the sort arrow
    }

    // ---- Editing -------------------------------------------------------------------------------------

    /// <summary>Whether the result's cell at <paramref name="sourceRow"/>, <paramref name="column"/> can be edited.</summary>
    public bool CanEdit(int sourceRow, int column)
    {
        if (Result is not { EditTarget: { } target } result || !target.IsEditable(column) || (uint)sourceRow >= (uint)result.Rows.Count)
        {
            return false;
        }
        CellValue[] row = result.Rows[sourceRow];
        if (row[column].Kind == CellKind.Blob)
        {
            return false; // shown abbreviated: there's no full value to edit
        }
        foreach (int key in target.KeyColumns)
        {
            if (row[key].Kind == CellKind.Blob)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Starts editing the selected cell (when it can be edited): the field shows its value, all selected.</summary>
    public bool BeginEdit(Window window, Context<ResultsGrid> cx)
    {
        if (SelectedRow is not { } row || !CanEdit(_order[row], SelectedColumn))
        {
            return false;
        }
        var cell = new CellRef(_order[row], SelectedColumn);
        string text = ShownValue(cell.Row, cell.Column).Text;
        EditingCell = cell;
        Menu = null;
        float size = CellFontSize;
        CellEditor.Update(cx, (field, fcx) =>
        {
            field.FontSize = size;
            field.SetText(text, null, fcx);
        });
        window.Focus(CellEditor.Read(cx.App).FocusHandle);
        cx.Notify();
        return true;
    }

    /// <summary>Keeps the field's text as the edited cell's pending value (dropped when it equals the original).</summary>
    public void CommitEdit(Context<ResultsGrid> cx)
    {
        if (EditingCell is not { } cell || Result is null)
        {
            return;
        }
        Edits.Set(cell, CellEditor.Read(cx.App).Content, Result.Rows[cell.Row][cell.Column]);
        Edits.FailedRow = null;
        EditingCell = null;
        _refocus = true;
        cx.Notify();
    }

    public void CancelEdit(Context<ResultsGrid> cx)
    {
        if (EditingCell is null)
        {
            return;
        }
        EditingCell = null;
        _refocus = true;
        cx.Notify();
    }

    /// <summary>Sets a cell's pending value to NULL.</summary>
    public void SetNull(CellRef cell, Context<ResultsGrid> cx)
    {
        if (Result is null || !CanEdit(cell.Row, cell.Column))
        {
            return;
        }
        Edits.Set(cell, null, Result.Rows[cell.Row][cell.Column]);
        Edits.FailedRow = null;
        cx.Notify();
    }

    public void RevertCell(CellRef cell, Context<ResultsGrid> cx)
    {
        Edits.Remove(cell);
        cx.Notify();
    }

    /// <summary>Drops every pending edit.</summary>
    public void RevertAll(Context<ResultsGrid> cx)
    {
        Edits.Clear();
        EditingCell = null;
        cx.Notify();
    }

    /// <summary>After a successful commit: the result takes the values SQLite stored, and the edits are cleared.</summary>
    public void ApplyCommitted(IReadOnlyList<SqliteSession.RowUpdate> updates, CellValue[][] stored, Context<ResultsGrid> cx)
    {
        if (Result is null)
        {
            return;
        }
        for (int u = 0; u < updates.Count; u++)
        {
            CellValue[] row = Result.Rows[updates[u].Row];
            for (int i = 0; i < updates[u].Values.Count; i++)
            {
                row[updates[u].Values[i].Column] = stored[u][i];
            }
        }
        Edits.Clear();
        cx.Notify();
    }

    /// <summary>The selected cell, as a result row and column.</summary>
    public CellRef? SelectedCell => SelectedRow is { } row && Result is not null ? new CellRef(_order[row], SelectedColumn) : null;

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
            Menu = null;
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

    private void OnCellMouseDown(int row, int column, MouseDownEvent e, Window window, Context<ResultsGrid> cx)
    {
        if (EditingCell is { } editing)
        {
            if (editing == new CellRef(_order[row], column))
            {
                return; // clicks inside the field are the field's
            }
            CommitEdit(cx);
        }
        Menu = null;
        window.Focus(FocusHandle);
        SelectCell(row, column);
        if (e.ClickCount == 2 && BeginEdit(window, cx))
        {
            // The grid tracks focus: without this, its own focus-on-press would take focus back from the field.
            window.PreventDefault();
        }
        cx.Notify();
    }

    private void OnCellRightClick(int row, int column, MouseDownEvent e, Window window, Context<ResultsGrid> cx)
    {
        if (EditingCell is not null)
        {
            CommitEdit(cx);
        }
        window.Focus(FocusHandle);
        SelectCell(row, column);
        Menu = (e.Position, new CellRef(_order[row], column));
        cx.Notify();
    }

    /// <summary>Selects the cell at display row <paramref name="row"/>, <paramref name="column"/> and opens its context menu at <paramref name="position"/>.</summary>
    public void OpenMenuAt(int row, int column, Point<Pixels> position, Window window, Context<ResultsGrid> cx)
    {
        if (Result is null || RowCount == 0)
        {
            return;
        }
        row = Math.Clamp(row, 0, RowCount - 1);
        OnCellRightClick(row, column, new MouseDownEvent(MouseButton.Right, position, Modifiers.None, 1), window, cx);
    }

    // ---- Render --------------------------------------------------------------------------------------

    public IIntoElement Render(Window window, Context<ResultsGrid> cx)
    {
        Theme theme = Theme.For(window);
        if (theme.IsWindows != _theme.IsWindows || theme.Font != _theme.Font)
        {
            // The style changed: row metrics and the font did, so refit the columns.
            _theme = theme;
            Fit(cx.App);
        }
        _theme = theme;
        if (_refocus)
        {
            _refocus = false;
            window.Focus(FocusHandle);
        }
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
            .OnAction(cx.Listener<GridUp>((v, _, _, c) => { v.SelectCell((v.SelectedRow ?? 1) - 1, v.SelectedColumn); c.Notify(); }))
            .OnAction(cx.Listener<GridDown>((v, _, _, c) => { v.SelectCell((v.SelectedRow ?? -1) + 1, v.SelectedColumn); c.Notify(); }))
            .OnAction(cx.Listener<GridLeft>((v, _, _, c) => { v.SelectCell(v.SelectedRow ?? 0, v.SelectedColumn - 1); c.Notify(); }))
            .OnAction(cx.Listener<GridRight>((v, _, _, c) => { v.SelectCell(v.SelectedRow ?? 0, v.SelectedColumn + 1); c.Notify(); }))
            .OnAction(cx.Listener<GridPageUp>((v, _, _, c) => { v.SelectCell((v.SelectedRow ?? 0) - v.PageRows, v.SelectedColumn); c.Notify(); }))
            .OnAction(cx.Listener<GridPageDown>((v, _, _, c) => { v.SelectCell((v.SelectedRow ?? 0) + v.PageRows, v.SelectedColumn); c.Notify(); }))
            .OnAction(cx.Listener<GridEditCell>((v, _, w, c) => v.BeginEdit(w, c)))
            .OnAction(cx.Listener<GridSetNull>((v, _, _, c) =>
            {
                if (v.EditingCell is null && v.SelectedCell is { } cell)
                {
                    v.SetNull(cell, c);
                }
            }))
            .OnAction(cx.Listener<GridCopyRow>((v, _, _, c) =>
            {
                if (v.SelectedRowText() is { } text)
                {
                    c.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(text));
                }
            }))
            .Child(new ViewportElement(
                (size, app) =>
                {
                    // The rows area is below the header; virtualize against it.
                    ResultsGrid grid = entity.Read(app);
                    grid.Viewport = new Size<Pixels>(size.Width, Pixels.Max(Px(0), size.Height - Px(grid.HeaderHeight)));
                    grid.ScrollBy(0, 0);
                },
                (_, app) => app.Update(entity, (grid, gcx) => grid.Content(window, theme, gcx))))
            .When(Menu is not null, d => d.Child(CellMenu(theme, cx)));
    }

    /// <summary>The header and the visible rows, for the current viewport and scroll offsets.</summary>
    private Div Content(Window window, Theme theme, Context<ResultsGrid> cx)
    {
        QueryResult result = Result!;
        Range columns = Sizing.VisibleColumns(ScrollX, Math.Max(0, Viewport.Width.Value - GutterWidth));
        Range rows = VisibleRows();
        float gutter = GutterWidth;
        float headerHeight = HeaderHeight;

        Div header = Div()
            .WithId("grid-header")
            .Relative()
            .FlexShrink0()
            .H(Px(headerHeight))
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
        header = header.Child(Div().Absolute().Left(Px(0)).Top(Px(0)).H(Px(headerHeight)).W(Px(gutter)).Bg(theme.Surface).BorderR1().BorderColor(theme.Separator));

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
            body = body.Child(RenderRow(window, row, columns, gutter, theme, cx));
        }
        body = body.Child(Div().Absolute().Left(Px(0)).Top(Px(0)).Bottom(Px(0)).W(Px(gutter)).BorderR1().BorderColor(theme.Separator));
        if (RowCount == 0)
        {
            body = body.Child(Div().Absolute().Left(Px(gutter)).Right(Px(0)).Top(Px(24)).Flex().JustifyCenter().TextColor(theme.SecondaryText)
                .Child(TotalRows > 0 ? "No rows match the filter" : "No rows"));
        }
        if (EditingCell is { } editing && Array.IndexOf(_order, editing.Row) is >= 0 and int position)
        {
            body = body.Child(EditorOverlay(position, editing.Column, gutter, theme));
        }
        AddScrollbars(ref body, theme, cx);
        return Div().Flex().FlexCol().SizeFull().Child(header).Child(body);
    }

    private int PageRows => Math.Max(1, (int)(Viewport.Height.Value / RowHeight) - 1);

    private Div HeaderCell(int column, ColumnInfo info, float x, Theme theme, Context<ResultsGrid> cx)
    {
        float width = Sizing.Widths[column];
        bool sorted = SortColumn == column && SortDirection != SortDirection.None;
        bool readOnlyColumn = Result?.EditTarget is { } target && !target.IsEditable(column);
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
            .Child(Div().FlexShrink().MinW0().Truncate().FontWeight(FontWeight.Semibold)
                .TextColor(readOnlyColumn ? theme.SecondaryText : theme.Text).Child(info.Name))
            .When(info.DataType.Length > 0, d => d.Child(Div().FlexShrink0().TextSize(Px(theme.Metrics.CaptionText)).TextColor(theme.TertiaryText).Child(info.DataType)))
            .Child(Div().Flex1())
            .When(sorted, d => d.Child(Controls.Icon(SortDirection == SortDirection.Ascending ? Symbol.SortAscending : Symbol.SortDescending, theme.Accent, 12)));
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

    private Div RenderRow(Window window, int row, Range columns, float gutter, Theme theme, Context<ResultsGrid> cx)
    {
        RowSelection selection = Controls.Selection(SelectedRow == row, window, FocusHandle);
        if (SelectedRow == row)
        {
            RenderedSelection = selection;
        }
        bool solid = selection == RowSelection.Selected && !theme.IsWindows;
        int source = _order[row];
        CellValue[] cells = Result!.Rows[source];
        Hsla text = Controls.RowText(theme, selection);
        Hsla dim = solid ? theme.SelectionText.Opacity(0.7f) : theme.TertiaryText;
        float rowHeight = RowHeight;
        bool failed = Edits.FailedRow == source;
        bool rowEdited = false;
        Div div = Div()
            .WithId(ElementId.Named("row", (ulong)row))
            .Absolute()
            .Left(Px(0))
            .Right(Px(0))
            .Top(Px((row * rowHeight) - ScrollY))
            .H(Px(rowHeight))
            .TextColor(text)
            .When(selection != RowSelection.None, d => d.Bg(Controls.RowFill(theme, selection)))
            .When(selection == RowSelection.None && row % 2 == 1, d => d.Bg(theme.AlternateRow))
            .When(selection == RowSelection.None, d => d.Hover(s => s.Bg(theme.RowHover)));
        for (int column = columns.Start.Value; column < columns.End.Value; column++)
        {
            bool pending = Edits.TryGet(new CellRef(source, column), out string? pendingValue);
            rowEdited |= pending;
            CellValue cell = pending ? (pendingValue is null ? CellValue.Null : CellValue.FromText(pendingValue)) : cells[column];
            float x = gutter + Sizing.Left(column) - ScrollX;
            bool current = SelectedRow == row && SelectedColumn == column;
            int col = column;
            Div content = Div()
                .WithId(ElementId.Named("cell", ((ulong)row << 16) | (uint)column))
                .Absolute()
                .Left(Px(x))
                .Top(Px(0))
                .W(Px(Sizing.Widths[column]))
                .H(Px(rowHeight))
                .Px(Px(10))
                .Flex()
                .ItemsCenter()
                .OverflowHidden()
                .When(cells[column].IsNumeric || (pending && cell.IsNumeric), d => d.JustifyEnd())
                .When(pending, d => d.Bg(PendingFill(theme, failed)))
                .When(current, d => d.Rounded(Px(theme.Metrics.SmallRadius)).Border2().BorderColor(CurrentCellBorder(theme, selection)))
                .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) => v.OnCellMouseDown(row, col, e, w, c)))
                .OnMouseDown(MouseButton.Right, cx.Listener<MouseDownEvent>((v, e, w, c) => v.OnCellRightClick(row, col, e, w, c)))
                .Child(Div().MinW0().Truncate()
                    .When(cell.IsNull, d => d.TextColor(dim).Italic())
                    .When(pending && !cell.IsNull && failed, d => d.TextColor(theme.Red))
                    .Child(cell.Display));
            div = div.Child(content);
        }
        // Row number, drawn over horizontally scrolled cells (opaque); a dot marks rows with pending edits, and the
        // Fluent selection pill sits at its left edge.
        rowEdited = rowEdited || (Edits.Count > 0 && RowHasEdits(source));
        Hsla gutterFill = selection != RowSelection.None ? Flatten(theme.Surface, Controls.RowFill(theme, selection))
            : row % 2 == 1 ? Flatten(theme.Surface, theme.AlternateRow) : theme.Surface;
        div = div.Child(Div()
            .Absolute()
            .Left(Px(0))
            .Top(Px(0))
            .W(Px(gutter))
            .H(Px(rowHeight))
            .Flex()
            .ItemsCenter()
            .JustifyEnd()
            .Gap(Px(4))
            .Pr(Px(8))
            .Bg(gutterFill)
            .TextSize(Px(theme.Metrics.CaptionText))
            .TextColor(dim)
            .When(rowEdited, d => d.Child(Div().Size(Px(6)).RoundedFull().Bg(failed ? theme.Red : theme.Orange)))
            .Child(RowLabel(source)));
        if (theme.IsWindows && selection != RowSelection.None)
        {
            div = div.Child(Controls.SelectionPill(theme));
        }
        return div;
    }

    private bool RowHasEdits(int source)
    {
        for (int column = 0; column < Result!.Columns.Count; column++)
        {
            if (Edits.Contains(new CellRef(source, column)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A translucent color composited over an opaque one (the gutter covers scrolled cells, so it must be opaque).</summary>
    private static Hsla Flatten(Hsla under, Hsla over)
    {
        if (over.A <= 0)
        {
            return under;
        }
        Rgba a = under.ToRgba(), b = over.ToRgba();
        float t = over.A;
        return new Rgba(a.R + ((b.R - a.R) * t), a.G + ((b.G - a.G) * t), a.B + ((b.B - a.B) * t), 1);
    }

    /// <summary>The tint of a cell with a pending edit (orange; red on the row a commit failed on).</summary>
    public static Hsla PendingFill(Theme theme, bool failed) => (failed ? theme.Red : theme.Orange).Opacity(theme.IsDark ? 0.26f : 0.18f);

    private static Hsla CurrentCellBorder(Theme theme, RowSelection selection) => selection switch
    {
        RowSelection.Selected when !theme.IsWindows => theme.SelectionText.Opacity(0.85f),
        RowSelection.Selected => theme.Accent,
        RowSelection.None or RowSelection.SelectedInactive => theme.SecondaryText.Opacity(0.5f),
    };

    /// <summary>The field over the edited cell: an input fill with the focus outline (macOS accent ring; Fluent's accent underline).</summary>
    private Div EditorOverlay(int position, int column, float gutter, Theme theme)
    {
        float x = gutter + Sizing.Left(column) - ScrollX;
        float y = (position * RowHeight) - ScrollY;
        float width = Math.Max(Sizing.Widths[column], 120);
        return Div()
            .WithId("cell-editor")
            .Absolute()
            .Left(Px(x))
            .Top(Px(y))
            .W(Px(width))
            .H(Px(RowHeight))
            .Flex()
            .ItemsCenter()
            .Px(Px(8))
            .Rounded(Px(theme.Metrics.SmallRadius))
            .Bg(theme.InputFocused)
            .When(theme.IsWindows, d => d.Border1().BorderColor(theme.Border).BorderB2().BorderColor(theme.Accent))
            .When(!theme.IsWindows, d => d.Border1().BorderColor(theme.Accent).Shadow(Controls.FocusShadow(theme)))
            .TextColor(theme.Text)
            .Child(Div().Flex1().MinW0().Child(CellEditor.AsView()));
    }

    private IIntoElement CellMenu(Theme theme, Context<ResultsGrid> cx)
    {
        (Point<Pixels> position, CellRef cell) = Menu!.Value;
        bool editable = CanEdit(cell.Row, cell.Column);
        bool pending = Edits.Contains(cell);
        WeakEntity<ResultsGrid> self = cx.WeakEntity;
        void Do(Window window, App app, Action<ResultsGrid, Window, Context<ResultsGrid>> action) =>
            self.Update(app, (v, c) =>
            {
                v.Menu = null;
                action(v, window, c);
                c.Notify();
            });
        MenuEntry[] entries =
        [
            new("edit", "Edit Cell", (w, app) => Do(w, app, (v, win, c) => v.BeginEdit(win, c))) { Icon = Symbol.Pencil, Shortcut = Controls.Shortcut("Enter"), Enabled = editable },
            new("null", "Set to NULL", (w, app) => Do(w, app, (v, _, c) => v.SetNull(cell, c))) { Shortcut = Controls.Shortcut("Ctrl+Backspace"), Enabled = editable },
            new("revert", "Revert Cell", (w, app) => Do(w, app, (v, _, c) => v.RevertCell(cell, c))) { Icon = Symbol.Undo, Enabled = pending },
            MenuEntry.Separator,
            new("copy-value", "Copy Value", (w, app) => Do(w, app, (v, _, c) =>
            {
                CellValue value = v.ShownValue(cell.Row, cell.Column);
                c.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(value.Text));
            })) { Icon = Symbol.Copy },
            new("copy-row", "Copy Row", (w, app) => Do(w, app, (v, _, c) =>
            {
                if (v.SelectedRowText() is { } text)
                {
                    c.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(text));
                }
            })) { Shortcut = Controls.Shortcut("Ctrl+C") },
        ];
        return Controls.ContextMenu(position, Controls.Menu("cell-menu", theme, entries, (w, app) => Do(w, app, (_, _, _) => { })));
    }

    private void AddScrollbars(ref Div body, Theme theme, Context<ResultsGrid> cx)
    {
        float viewW = Viewport.Width.Value, viewH = Viewport.Height.Value;
        float thickness = ScrollbarThickness;
        Hsla thumb = theme.SecondaryText.Opacity(theme.IsDark ? 0.45f : 0.4f);
        if (MaxScrollY > 0 && viewH > 0)
        {
            float length = Math.Max(28, viewH * viewH / ContentHeight);
            float offset = (viewH - length) * (ScrollY / MaxScrollY);
            body = body.Child(Div()
                .WithId("vscroll")
                .Absolute()
                .Right(Px(2))
                .Top(Px(offset))
                .W(Px(thickness))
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
                .H(Px(thickness))
                .W(Px(length))
                .RoundedFull()
                .Bg(thumb)
                .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, _, c) => v._thumbDrag = (false, e.Position.X.Value, v.ScrollX))));
        }
    }

    public static void BindKeys(App cx) => cx.BindKeys(
        KeyBinding.Create("up", new GridUp(), "ResultsGrid"),
        KeyBinding.Create("down", new GridDown(), "ResultsGrid"),
        KeyBinding.Create("left", new GridLeft(), "ResultsGrid"),
        KeyBinding.Create("right", new GridRight(), "ResultsGrid"),
        KeyBinding.Create("pageup", new GridPageUp(), "ResultsGrid"),
        KeyBinding.Create("pagedown", new GridPageDown(), "ResultsGrid"),
        KeyBinding.Create("enter", new GridEditCell(), "ResultsGrid"),
        KeyBinding.Create("secondary-backspace", new GridSetNull(), "ResultsGrid"),
        KeyBinding.Create("secondary-c", new GridCopyRow(), "ResultsGrid"));
}
