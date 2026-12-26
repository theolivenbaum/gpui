namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// Result grid column widths: each column fits its header (name and type) and its longest sampled value, within
/// bounds, until the user drags its edge (port of cellar's <c>grid/widths.rs</c>). Widths are measured with a
/// caller-supplied text measure so the model stays free of the text system.
/// </summary>
public sealed class ColumnSizing
{
    public const float MinWidth = 56;
    public const float MaxWidth = 420;
    /// <summary>Rows considered when fitting: enough to settle on a width without walking every row.</summary>
    public const int SampleRows = 200;
    /// <summary>Horizontal padding inside a cell, both sides together.</summary>
    public const float CellPadding = 20;
    /// <summary>Space between a header's name and its type label.</summary>
    public const float HeaderGap = 8;

    private float[] _widths = [];
    private bool[] _userSet = [];

    public IReadOnlyList<float> Widths => _widths;

    public float TotalWidth { get; private set; }

    /// <summary>Fits every column of <paramref name="result"/>; <paramref name="measureCell"/> and
    /// <paramref name="measureHeader"/> return text widths in pixels.</summary>
    public void Fit(QueryResult result, Func<string, float> measureCell, Func<ColumnInfo, float> measureHeader)
    {
        _widths = new float[result.Columns.Count];
        _userSet = new bool[result.Columns.Count];
        for (int column = 0; column < _widths.Length; column++)
        {
            _widths[column] = FitColumn(result, column, measureCell, measureHeader);
        }
        UpdateTotal();
    }

    /// <summary>The width that fits column <paramref name="column"/>'s header and sampled values.</summary>
    public static float FitColumn(QueryResult result, int column, Func<string, float> measureCell, Func<ColumnInfo, float> measureHeader)
    {
        float width = measureHeader(result.Columns[column]);
        int rows = Math.Min(result.Rows.Count, SampleRows);
        // Measure only the longest strings (within two characters of the longest): width tracks length closely.
        int longest = 0;
        for (int row = 0; row < rows; row++)
        {
            longest = Math.Max(longest, result.Rows[row][column].Display.Length);
        }
        for (int row = 0; row < rows && longest > 0; row++)
        {
            string text = result.Rows[row][column].Display;
            if (text.Length >= longest - 2)
            {
                width = Math.Max(width, measureCell(text));
            }
        }
        return Math.Clamp(width + CellPadding, MinWidth, MaxWidth);
    }

    /// <summary>Sets a column's width from a drag on its edge; it keeps that width until the next result.</summary>
    public void Resize(int column, float width)
    {
        _widths[column] = Math.Clamp(width, MinWidth, MaxWidth * 3);
        _userSet[column] = true;
        UpdateTotal();
    }

    /// <summary>Refits a column to its content (double-click on its edge).</summary>
    public void AutoFit(int column, QueryResult result, Func<string, float> measureCell, Func<ColumnInfo, float> measureHeader)
    {
        _widths[column] = FitColumn(result, column, measureCell, measureHeader);
        _userSet[column] = false;
        UpdateTotal();
    }

    public bool IsUserSet(int column) => _userSet[column];

    /// <summary>The left edge of <paramref name="column"/> relative to the first column.</summary>
    public float Left(int column)
    {
        float x = 0;
        for (int i = 0; i < column; i++)
        {
            x += _widths[i];
        }
        return x;
    }

    /// <summary>The columns that intersect <c>[offset, offset + viewport)</c> (horizontal virtualization).</summary>
    public Range VisibleColumns(float offset, float viewport)
    {
        int start = 0;
        float x = 0;
        while (start < _widths.Length && x + _widths[start] <= offset)
        {
            x += _widths[start];
            start++;
        }
        int end = start;
        while (end < _widths.Length && x < offset + viewport)
        {
            x += _widths[end];
            end++;
        }
        return new Range(start, end);
    }

    private void UpdateTotal()
    {
        float total = 0;
        foreach (float width in _widths)
        {
            total += width;
        }
        TotalWidth = total;
    }
}
