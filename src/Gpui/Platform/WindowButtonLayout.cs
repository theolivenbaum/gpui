namespace Gpui;

/// <summary>A titlebar button GPUI draws for client-side decorations (Rust's <c>WindowButton</c>).</summary>
public enum WindowButton : byte
{
    Minimize,
    Maximize,
    Close,
}

/// <summary>
/// Which <see cref="WindowButton"/>s appear on each side of the titlebar (Rust's <c>WindowButtonLayout</c>).
/// On Linux it comes from the desktop's <c>button-layout</c> setting, read through the settings portal.
/// </summary>
public sealed record WindowButtonLayout(IReadOnlyList<WindowButton> Left, IReadOnlyList<WindowButton> Right)
{
    /// <summary>At most this many buttons per side (Rust's <c>MAX_BUTTONS_PER_SIDE</c>).</summary>
    public const int MaxButtonsPerSide = 3;

    /// <summary>The fallback for Linux titlebars: minimize, maximize and close on the right.</summary>
    public static WindowButtonLayout LinuxDefault { get; } = new([], [WindowButton.Minimize, WindowButton.Maximize, WindowButton.Close]);

    /// <summary>
    /// Parses a GNOME-style layout (<c>"close,minimize:maximize"</c>): left of the colon is the left side.
    /// Names GPUI doesn't draw (appmenu, menu, icon, spacer) and unknown names are skipped, and a button
    /// appears once. Returns false when the string names only unknown buttons.
    /// </summary>
    public static bool TryParse(string layout, out WindowButtonLayout result)
    {
        int colon = layout.IndexOf(':', StringComparison.Ordinal);
        string left = colon < 0 ? "" : layout[..colon];
        string right = colon < 0 ? layout : layout[(colon + 1)..];
        Span<bool> seen = stackalloc bool[3];
        seen.Clear();
        bool unrecognized = false;
        List<WindowButton> leftButtons = ParseSide(left, seen, ref unrecognized);
        List<WindowButton> rightButtons = ParseSide(right, seen, ref unrecognized);
        result = new WindowButtonLayout(leftButtons, rightButtons);
        return !(unrecognized && leftButtons.Count == 0 && rightButtons.Count == 0);
    }

    private static List<WindowButton> ParseSide(string side, Span<bool> seen, ref bool unrecognized)
    {
        var buttons = new List<WindowButton>(MaxButtonsPerSide);
        foreach (string name in side.Split(','))
        {
            WindowButton? button = name.Trim() switch
            {
                "minimize" => WindowButton.Minimize,
                "maximize" => WindowButton.Maximize,
                "close" => WindowButton.Close,
                "" or "appmenu" or "menu" or "icon" or "spacer" => null,
                _ => Unrecognized(ref unrecognized),
            };
            if (button is { } b && !seen[(int)b] && buttons.Count < MaxButtonsPerSide)
            {
                seen[(int)b] = true;
                buttons.Add(b);
            }
        }
        return buttons;
    }

    private static WindowButton? Unrecognized(ref bool unrecognized)
    {
        unrecognized = true;
        return null;
    }

    /// <summary>Formats the layout back into GNOME's syntax.</summary>
    public override string ToString() => string.Join(',', Left.Select(Name)) + ":" + string.Join(',', Right.Select(Name));

    private static string Name(WindowButton button) => button switch
    {
        WindowButton.Minimize => "minimize",
        WindowButton.Maximize => "maximize",
        WindowButton.Close => "close",
    };

    public bool Equals(WindowButtonLayout? other) => other is not null && Left.SequenceEqual(other.Left) && Right.SequenceEqual(other.Right);

    public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);
}
