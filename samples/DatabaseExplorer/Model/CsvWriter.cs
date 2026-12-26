using System.Text;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// Writes results as CSV (RFC 4180): a header row of column names, then the rows; fields with commas, quotes or line
/// breaks are quoted with doubled quotes; NULL is an empty field; values are the exact text (not the grid's one-line
/// form). Lines end with CRLF, as the RFC and spreadsheets expect.
/// </summary>
public static class CsvWriter
{
    public static void Write(TextWriter writer, IReadOnlyList<ColumnInfo> columns, IEnumerable<IReadOnlyList<CellValue>> rows)
    {
        for (int i = 0; i < columns.Count; i++)
        {
            if (i > 0)
            {
                writer.Write(',');
            }
            WriteField(writer, columns[i].Name);
        }
        writer.Write("\r\n");
        foreach (IReadOnlyList<CellValue> row in rows)
        {
            for (int i = 0; i < row.Count; i++)
            {
                if (i > 0)
                {
                    writer.Write(',');
                }
                if (!row[i].IsNull)
                {
                    WriteField(writer, row[i].Text);
                }
            }
            writer.Write("\r\n");
        }
    }

    public static string ToString(IReadOnlyList<ColumnInfo> columns, IEnumerable<IReadOnlyList<CellValue>> rows)
    {
        var writer = new StringWriter(new StringBuilder(), System.Globalization.CultureInfo.InvariantCulture);
        Write(writer, columns, rows);
        return writer.ToString();
    }

    private static void WriteField(TextWriter writer, string value)
    {
        if (value.AsSpan().IndexOfAny(",\"\r\n") < 0)
        {
            writer.Write(value);
            return;
        }
        writer.Write('"');
        writer.Write(value.Replace("\"", "\"\"", StringComparison.Ordinal));
        writer.Write('"');
    }
}
