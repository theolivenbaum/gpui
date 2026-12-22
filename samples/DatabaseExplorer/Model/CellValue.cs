using System.Globalization;

namespace Gpui.Samples.DatabaseExplorer;

/// <summary>SQLite's storage classes, plus NULL (port of cellar's <c>CellValue</c>, narrowed to what SQLite stores).</summary>
public enum CellKind : byte
{
    Null,
    Integer,
    Real,
    Text,
    Blob,
}

/// <summary>
/// One result cell: its storage class and the text the grid shows. The text is formatted once, when the row is read
/// on the background thread, so painting a row never formats values.
/// </summary>
public readonly record struct CellValue(CellKind Kind, string Display)
{
    public static CellValue Null { get; } = new(CellKind.Null, "NULL");

    public bool IsNull => Kind == CellKind.Null;

    /// <summary>Numbers are right-aligned in the grid.</summary>
    public bool IsNumeric => Kind is CellKind.Integer or CellKind.Real;

    /// <summary>Longest text kept for a cell: a grid cell never shows more, and huge values would slow shaping.</summary>
    public const int MaxDisplayLength = 256;

    public static CellValue FromInteger(long value) => new(CellKind.Integer, value.ToString(CultureInfo.InvariantCulture));

    public static CellValue FromReal(double value) => new(CellKind.Real, FormatReal(value));

    public static CellValue FromText(string value) => new(CellKind.Text, SingleLine(value));

    public static CellValue FromBlob(ReadOnlySpan<byte> value)
    {
        int shown = Math.Min(value.Length, 16);
        string hex = Convert.ToHexString(value[..shown]).ToLowerInvariant();
        return new(CellKind.Blob, value.Length <= shown ? $"x'{hex}'" : $"x'{hex}…' ({value.Length:N0} bytes)");
    }

    /// <summary>Reals keep up to 10 significant decimals, and always show a decimal point so they read as reals.</summary>
    public static string FormatReal(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
        double magnitude = Math.Abs(value);
        string text = magnitude >= 1e15 || (magnitude > 0 && magnitude < 1e-6)
            ? value.ToString("R", CultureInfo.InvariantCulture)
            : value.ToString("0.##########", CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) || text.Contains('E', StringComparison.Ordinal) ? text : text + ".0";
    }

    /// <summary>Multi-line text shows on one line (newlines as ⏎, tabs as spaces), clipped to <see cref="MaxDisplayLength"/>.</summary>
    public static string SingleLine(string value)
    {
        bool needsWork = value.Length > MaxDisplayLength || value.AsSpan().IndexOfAny('\n', '\r', '\t') >= 0;
        if (!needsWork)
        {
            return value;
        }
        ReadOnlySpan<char> source = value.AsSpan(0, Math.Min(value.Length, MaxDisplayLength));
        return string.Create(source.Length + (value.Length > MaxDisplayLength ? 1 : 0), (value, source.Length), static (span, state) =>
        {
            ReadOnlySpan<char> src = state.value.AsSpan(0, state.Length);
            for (int i = 0; i < src.Length; i++)
            {
                span[i] = src[i] switch
                {
                    '\n' => '⏎',
                    '\r' => ' ',
                    '\t' => ' ',
                    char c => c,
                };
            }
            if (span.Length > src.Length)
            {
                span[^1] = '…';
            }
        });
    }
}
