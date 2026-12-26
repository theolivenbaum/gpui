namespace Gpui.Platform.MacOS;

/// <summary>Where the titlebar container and the three standard window buttons were, to put them back (Rust's <c>TrafficLightFrames</c>).</summary>
internal readonly record struct TrafficLightFrames(CGRectValue Titlebar, CGRectValue Close, CGRectValue Minimize, CGRectValue Zoom);

/// <summary>An AppKit rect as plain doubles, so the titlebar arithmetic can be tested off macOS.</summary>
internal readonly record struct CGRectValue(double X, double Y, double Width, double Height);

/// <summary>Where <see cref="MacTitlebar.LayOutTrafficLights"/> puts the titlebar container and the buttons.</summary>
/// <param name="Titlebar">The titlebar container's new frame, in the window's frame view (origin at the bottom left).</param>
/// <param name="Close">The close button's origin in the container.</param>
internal readonly record struct TrafficLightLayout(CGRectValue Titlebar, (double X, double Y) Close, (double X, double Y) Minimize, (double X, double Y) Zoom);

/// <summary>What the titlebar does on a double click, from the user's "Double-click a window's title bar to" setting.</summary>
internal enum TitlebarDoubleClickAction : byte
{
    None,
    Minimize,
    Zoom,
    /// <summary>macOS 15's "Fill": AppKit's private <c>_zoomFill:</c>, which keeps the tiling margins; <c>zoom:</c> without it.</summary>
    Fill,
}

/// <summary>The titlebar logic of Rust's <c>MacWindowState</c> that needs no AppKit, so it is tested on every OS.</summary>
internal static class MacTitlebar
{
    // NSWindowStyleMask bits.
    public const ulong Titled = 1 << 0;
    public const ulong Closable = 1 << 1;
    public const ulong Miniaturizable = 1 << 2;
    public const ulong Resizable = 1 << 3;
    public const ulong FullScreen = 1 << 14;
    public const ulong FullSizeContentView = 1 << 15;

    /// <summary>
    /// The style mask Rust's <c>MacWindow::open</c> gives a window: with a titlebar, closable and titled, plus resizable and
    /// miniaturizable as the options allow and a full-size content view when the titlebar is transparent; without one, only
    /// titled with a full-size content view (the buttons are then disabled, as AppKit shows them for such a window).
    /// </summary>
    public static ulong StyleMask(TitlebarOptions? titlebar, bool isResizable, bool isMinimizable)
    {
        if (titlebar is null)
        {
            return Titled | FullSizeContentView;
        }
        ulong mask = Closable | Titled;
        if (isResizable)
        {
            mask |= Resizable;
        }
        if (isMinimizable)
        {
            mask |= Miniaturizable;
        }
        if (titlebar.AppearsTransparent)
        {
            mask |= FullSizeContentView;
        }
        return mask;
    }

    /// <summary>
    /// Rust's <c>move_traffic_light</c> arithmetic: the container becomes as tall as a button plus the position's y above
    /// and below it, at the top of the window, and the buttons keep their size and spacing, starting at the position.
    /// </summary>
    /// <param name="position">Where the close button goes, from the container's left and bottom (which is its top margin too).</param>
    /// <param name="titlebar">The container's current frame.</param>
    /// <param name="close">The close button's current frame.</param>
    /// <param name="minimize">The minimize button's current frame, which gives the spacing between buttons.</param>
    /// <param name="windowHeight">The height of the window's frame.</param>
    public static TrafficLightLayout LayOutTrafficLights(Point<Pixels> position, CGRectValue titlebar, CGRectValue close, CGRectValue minimize, double windowHeight)
    {
        float buttonWidth = (float)close.Width;
        float buttonHeight = (float)close.Height;
        float padding = (float)(minimize.X - close.X - close.Width);
        float x = position.X.Value;
        float y = position.Y.Value;
        float containerHeight = buttonHeight + y + y;
        float minimizeX = x + buttonWidth + padding;
        float zoomX = minimizeX + buttonWidth + padding;
        CGRectValue container = titlebar with { Y = windowHeight - containerHeight, Height = containerHeight };
        return new TrafficLightLayout(container, (x, y), (minimizeX, y), (zoomX, y));
    }

    /// <summary>The action for the <c>AppleActionOnDoubleClick</c> value in the global domain (Rust's <c>titlebar_double_click</c>).</summary>
    public static TitlebarDoubleClickAction DoubleClickAction(string? setting) => setting switch
    {
        "None" => TitlebarDoubleClickAction.None,
        "Minimize" => TitlebarDoubleClickAction.Minimize,
        "Fill" => TitlebarDoubleClickAction.Fill,
        // "Maximize", no setting, and anything newer zoom.
        _ => TitlebarDoubleClickAction.Zoom,
    };

    /// <summary>Whether the window may perform <paramref name="action"/>: zooming needs a resizable window, minimizing a minimizable one.</summary>
    public static bool Allows(TitlebarDoubleClickAction action, bool isResizable, bool isMinimizable) => action switch
    {
        TitlebarDoubleClickAction.None => false,
        TitlebarDoubleClickAction.Minimize => isMinimizable,
        TitlebarDoubleClickAction.Zoom or TitlebarDoubleClickAction.Fill => isResizable,
    };
}
