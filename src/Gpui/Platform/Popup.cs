namespace Gpui.Popup;

/// <summary>The point of the anchor rectangle a popup is anchored to (Rust's <c>PopupAnchor</c>).</summary>
public enum PopupAnchor : byte
{
    Center,
    Top,
    Bottom,
    Left,
    Right,
    TopLeft,
    BottomLeft,
    TopRight,
    BottomRight,
}

/// <summary>The direction a popup extends away from its anchor point (Rust's <c>PopupGravity</c>).</summary>
public enum PopupGravity : byte
{
    Center,
    Top,
    Bottom,
    Left,
    Right,
    TopLeft,
    BottomLeft,
    TopRight,
    BottomRight,
}

/// <summary>
/// How the platform may adjust a popup that would go off-screen (Rust's <c>PopupConstraintAdjustment</c>); with no flag the
/// popup is placed exactly as requested and may be clipped. The values match xdg_positioner's bitfield.
/// </summary>
[Flags]
public enum PopupConstraintAdjustment : uint
{
    None = 0,
    SlideX = 1,
    SlideY = 2,
    FlipX = 4,
    FlipY = 8,
    ResizeX = 16,
    ResizeY = 32,
}

/// <summary>
/// Options for a parent-anchored popup window (menu, dropdown, context menu, tooltip): placed relative to a rectangle on
/// its parent, so it works where the compositor owns placement (Rust's <c>PopupOptions</c>). The size comes from
/// <see cref="WindowOptions.WindowBounds"/>, whose origin is ignored. Coordinates are logical pixels.
/// </summary>
public sealed record PopupOptions(WindowId Parent, Bounds<Pixels> AnchorRect)
{
    /// <summary>Which point of <see cref="AnchorRect"/> (in the parent's window coordinates) the popup is anchored to.</summary>
    public PopupAnchor Anchor { get; init; }

    /// <summary>The direction the popup extends: a dropdown uses <see cref="PopupAnchor.BottomLeft"/> with <see cref="PopupGravity.BottomRight"/>.</summary>
    public PopupGravity Gravity { get; init; }

    public PopupConstraintAdjustment ConstraintAdjustment { get; init; }

    /// <summary>An offset applied after anchoring.</summary>
    public Point<Pixels> Offset { get; init; }

    /// <summary>
    /// Whether the popup takes an explicit input grab, like a menu: it gets keyboard focus and is dismissed when the user
    /// clicks another app. Request it while the triggering press is active (open from a mouse-down handler), or the
    /// compositor refuses it.
    /// </summary>
    public bool Grab { get; init; }
}

/// <summary>
/// The platform has no native popups (Rust's <c>PopupNotSupportedError</c>): fall back to in-window popovers. Only the
/// Wayland backend implements <see cref="WindowKind.AnchoredPopup"/>, as in Rust.
/// </summary>
public sealed class PopupNotSupportedException() : NotSupportedException("popups are not supported on this platform");
