namespace Gpui;

/// <summary>
/// Whether the platform presents the window's frames (Rust's <c>WindowVisibility</c>): a shown window that is minimized,
/// fully covered or on a sleeping display is <see cref="Hidden"/> where the platform can tell. X11: mapped state,
/// <c>_NET_WM_STATE_HIDDEN</c> and <c>VisibilityNotify</c>; Wayland: the <c>xdg_toplevel</c> <c>suspended</c> state.
/// </summary>
public enum WindowVisibility : byte
{
    /// <summary>At least part of the window is presented; frames drawn for it are shown.</summary>
    Visible,

    /// <summary>No part of the window is presented; the platform doesn't request frames until it is visible again.</summary>
    Hidden,
}

/// <summary>Regions of a window obscured or reserved by the system (Rust's <c>WindowInsets</c>; zero on desktops).</summary>
public readonly record struct WindowInsets(Edges<Pixels> SafeArea, Edges<Pixels> Ime, Corners<Pixels> CornerRadii)
{
    /// <summary>The combined inset content should avoid.</summary>
    public Edges<Pixels> Effective => new(
        Pixels.Max(SafeArea.Top, Ime.Top),
        Pixels.Max(SafeArea.Right, Ime.Right),
        Pixels.Max(SafeArea.Bottom, Ime.Bottom),
        Pixels.Max(SafeArea.Left, Ime.Left));
}

/// <summary>What renders a window (Rust's <c>GpuSpecs</c>).</summary>
/// <param name="IsSoftwareEmulated">The "GPU" runs on the CPU (llvmpipe/lavapipe, or GPUI's software renderer).</param>
/// <param name="DeviceName">The device the renderer uses.</param>
/// <param name="DriverName">The driver or graphics backend.</param>
/// <param name="DriverInfo">Driver version information.</param>
public sealed record GpuSpecs(bool IsSoftwareEmulated, string DeviceName, string DriverName, string DriverInfo);

// Window-level platform calls ported from platform.rs's `PlatformWindow`, with Rust's defaults.
public partial interface IPlatformWindow
{
    /// <summary>Whether the platform presents the window's frames (Rust's <c>visibility</c>).</summary>
    WindowVisibility Visibility => WindowVisibility.Visible;

    /// <summary>The window's background appearance (Rust's <c>background_appearance</c>).</summary>
    WindowBackgroundAppearance BackgroundAppearance => WindowBackgroundAppearance.Opaque;

    /// <summary>Changes the background to opaque, transparent or blurred (Rust's <c>set_background_appearance</c>).</summary>
    void SetBackgroundAppearance(WindowBackgroundAppearance appearance)
    {
    }

    /// <summary>Sets the application id the desktop groups the window by (X11 <c>WM_CLASS</c>, Wayland <c>xdg_toplevel.set_app_id</c>).</summary>
    void SetAppId(string appId)
    {
    }

    /// <summary>Marks the window as having unsaved changes (Rust's <c>set_edited</c>; macOS only).</summary>
    void SetEdited(bool edited)
    {
    }

    /// <summary>
    /// Shows or hides the native titlebar, traffic lights included (Rust's <c>set_native_titlebar_visibility</c>;
    /// macOS only, ignored elsewhere).
    /// </summary>
    void SetNativeTitlebarVisibility(bool visible)
    {
    }

    /// <summary>
    /// Moves the traffic lights so the close button's top left is at <paramref name="position"/> from the window's top
    /// left, and keeps them there through resizes and full-screen changes (Rust's <c>set_traffic_light_position</c>; macOS
    /// only, ignored elsewhere). <see cref="TitlebarOptions.TrafficLightPosition"/> sets it when the window opens.
    /// </summary>
    void SetTrafficLightPosition(Point<Pixels> position)
    {
    }

    /// <summary>Shows the platform's emoji and symbol picker (Rust's <c>show_character_palette</c>; macOS only).</summary>
    void ShowCharacterPalette()
    {
    }

    /// <summary>The window bounds without client-side decoration insets (Rust's <c>inner_window_bounds</c>).</summary>
    WindowBounds InnerWindowBounds => WindowBounds;

    /// <summary>The regions obscured by system UI and the keyboard (Rust's <c>insets</c>; zero on desktops).</summary>
    WindowInsets Insets => default;

    /// <summary>What renders the window (Rust's <c>gpu_specs</c>); null where the platform doesn't say.</summary>
    GpuSpecs? GpuSpecs => null;

    /// <summary>The corner radii the app draws its window with, for platform effects such as blur (Rust's <c>set_client_corner_radii</c>; Wayland).</summary>
    void SetClientCornerRadii(Corners<Pixels> radii)
    {
    }

    /// <summary>The capslock state as of the last keyboard event the window saw (Rust's <c>capslock</c>).</summary>
    Capslock Capslock => default;

    /// <summary>
    /// Whether the window's renderer can draw subpixel (LCD) text (Rust's <c>is_subpixel_rendering_supported</c>). GPUI
    /// only uses it on opaque windows.
    /// </summary>
    bool IsSubpixelRenderingSupported => false;

    /// <summary>Whether the window can hand a drag to the platform (Rust's <c>can_start_external_drag</c>).</summary>
    bool CanStartExternalDrag => false;

    /// <summary>
    /// Starts a native drag of <paramref name="payload"/> while the pointer button is held (Rust's
    /// <c>start_external_drag</c>); true if it started. The platform reports its end with a
    /// <see cref="FileDropEvent"/> in <see cref="FileDropPhase.Ended"/>.
    /// </summary>
    bool StartExternalDrag(ExternalDragPayload payload) => false;

    /// <summary>
    /// Renders <paramref name="scene"/> offscreen at the window's size without presenting it (Rust's <c>render_to_image</c>,
    /// for visual tests). Default: not supported.
    /// </summary>
    BgraImage RenderToImage(Scene scene) => throw new NotSupportedException("render_to_image not implemented for this platform");
}
