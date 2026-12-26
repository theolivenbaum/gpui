using System.Globalization;

namespace Gpui.Samples.FileExplorer.Model;

/// <summary>Finder-style sizes and dates (rustyfiles' <c>rf_core::format</c>, with macOS's wording).</summary>
public static class Formatting
{
    private static readonly string[] s_units = ["KB", "MB", "GB", "TB", "PB"];

    /// <summary>
    /// A size in decimal units as macOS writes them: "Zero bytes", "1 byte", "512 bytes", "12 KB", "3.4 MB". A value is
    /// rounded before its unit is picked, so 999.6 KB is "1 MB", never "1000 KB".
    /// </summary>
    public static string Size(long bytes)
    {
        if (bytes <= 0)
        {
            return "Zero bytes";
        }
        if (bytes < 1000)
        {
            return bytes == 1 ? "1 byte" : bytes.ToString(CultureInfo.InvariantCulture) + " bytes";
        }
        double value = bytes / 1000.0;
        int unit = 0;
        while (unit < s_units.Length - 1 && Math.Round(value, unit == 0 ? 0 : 1) >= 1000)
        {
            value /= 1000;
            unit++;
        }
        // KB without decimals (Finder: "12 KB"), larger units with one ("3.4 MB"), dropping a ".0".
        string number = unit == 0
            ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture)
            : Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);
        return number + " " + s_units[unit];
    }

    /// <summary>"Today at 4:05 PM", "Yesterday at 9:12 AM", else "Mar 3, 2026 at 4:01 PM".</summary>
    public static string Date(DateTime time, DateTime now)
    {
        if (time == default)
        {
            return "--";
        }
        string clock = time.ToString("h:mm tt", CultureInfo.InvariantCulture);
        if (time.Date == now.Date)
        {
            return "Today at " + clock;
        }
        if (time.Date == now.Date.AddDays(-1))
        {
            return "Yesterday at " + clock;
        }
        return time.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) + " at " + clock;
    }

    /// <summary>File Explorer's Details view date: "12/20/2026 8:41 PM" (US short date and time).</summary>
    public static string WindowsDate(DateTime time) =>
        time == default ? "" : time.ToString("M/d/yyyy h:mm tt", CultureInfo.InvariantCulture);

    /// <summary>File Explorer's Details view size: whole kilobytes (1,024 bytes), rounded up, with thousands separators: "1 KB", "14,612 KB".</summary>
    public static string WindowsSize(long bytes) =>
        bytes <= 0 ? "0 KB" : ((bytes + 1023) / 1024).ToString("N0", CultureInfo.InvariantCulture) + " KB";

    /// <summary>"1 item", "12 items".</summary>
    public static string Items(int count) => count == 1 ? "1 item" : count.ToString("N0", CultureInfo.InvariantCulture) + " items";
}
