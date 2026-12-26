using System.Globalization;

namespace Gpui.Samples.DiskUsage;

/// <summary>Human-readable sizes, counts, dates and rates (decimal units, as Finder shows them).</summary>
public static class Format
{
    private static readonly string[] s_units = ["kB", "MB", "GB", "TB", "PB"];

    public static string Size(long bytes)
    {
        if (bytes < 1000)
        {
            return bytes == 1 ? "1 byte" : $"{bytes.ToString(CultureInfo.InvariantCulture)} bytes";
        }
        double value = bytes;
        int unit = -1;
        while (value >= 999.95 && unit < s_units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        string number = value >= 100 ? value.ToString("0", CultureInfo.InvariantCulture) : value.ToString("0.0", CultureInfo.InvariantCulture);
        return $"{number} {s_units[unit]}";
    }

    public static string Count(long count) => count.ToString("N0", CultureInfo.InvariantCulture);

    public static string Items(long count) => count == 1 ? "1 item" : $"{Count(count)} items";

    public static string Percent(double fraction)
    {
        double percent = fraction * 100;
        return percent switch
        {
            <= 0 => "0%",
            < 0.1 => "<0.1%",
            < 10 => percent.ToString("0.0", CultureInfo.InvariantCulture) + "%",
            _ => percent.ToString("0", CultureInfo.InvariantCulture) + "%",
        };
    }

    /// <summary>"Today", "Yesterday", or a short date ("12 Mar 2024") relative to <paramref name="now"/>.</summary>
    public static string Date(DateTime modifiedUtc, DateTime nowUtc)
    {
        if (modifiedUtc == default)
        {
            return "—";
        }
        DateTime local = modifiedUtc.ToLocalTime(), today = nowUtc.ToLocalTime().Date;
        if (local.Date == today)
        {
            return "Today";
        }
        if (local.Date == today.AddDays(-1))
        {
            return "Yesterday";
        }
        return local.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }

    public static string Duration(TimeSpan elapsed) =>
        elapsed.TotalSeconds < 10
            ? elapsed.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s"
            : elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";

    public static string Rate(double perSecond) => $"{Count((long)Math.Round(perSecond))}/s";
}
