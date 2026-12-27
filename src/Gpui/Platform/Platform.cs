using Gpui.Scheduler;

namespace Gpui;

public readonly record struct WindowId(ulong Value);

public readonly record struct DisplayId(uint Value);

/// <summary>A typed handle to a window whose root view is <typeparamref name="TView"/>.</summary>
public readonly record struct WindowHandle<TView>(WindowId Id) where TView : class
{
    public TResult Update<TResult>(App app, Func<Window, App, TResult> update) => app.UpdateWindow(Id, update);

    public void Update(App app, Action<Window, App> update) => app.UpdateWindow(Id, (w, a) =>
    {
        update(w, a);
        return 0;
    });

    public Entity<TView> RootView(App app) => (app.GetWindow(Id) ?? throw new InvalidOperationException("Window closed.")).RootView.Entity.Downcast<TView>();
}

public interface IPlatformDisplay
{
    DisplayId Id { get; }

    /// <summary>Display bounds in global logical coordinates.</summary>
    Bounds<Pixels> Bounds { get; }

    /// <summary>Bounds excluding docks, taskbars and menu bars.</summary>
    Bounds<Pixels> VisibleBounds { get; }

    float ScaleFactor { get; }

    /// <summary>The display's refresh interval, or null where unknown (Rust's <c>refresh_interval</c>).</summary>
    TimeSpan? RefreshInterval => null;
}

public enum WindowKind : byte
{
    Normal,
    PopUp,

    /// <summary>
    /// A parent-anchored, platform-native popup for menus, comboboxes, context menus and tooltips (Rust's
    /// <c>WindowKind::AnchoredPopup</c>); set <see cref="WindowOptions.Popup"/>. Wayland only (<c>xdg_popup</c>): the other
    /// platforms fail with <see cref="Gpui.Popup.PopupNotSupportedException"/>, as Rust's do.
    /// </summary>
    AnchoredPopup,
    Floating,
    Dialog,

    /// <summary>
    /// A Wayland layer-shell surface (Rust's <c>WindowKind::LayerShell</c>), for docks, notifications, wallpapers;
    /// set <see cref="WindowOptions.LayerShell"/>. Wayland only: compositors without <c>zwlr_layer_shell_v1</c>
    /// fail with <see cref="Gpui.LayerShell.LayerShellNotSupportedException"/>; X11 and the other backends open a
    /// normal window, as Rust's X11 backend does.
    /// </summary>
    LayerShell,
}

public enum WindowBoundsKind : byte
{
    Windowed,
    Maximized,
    Fullscreen,
}

public readonly record struct WindowBounds(WindowBoundsKind Kind, Bounds<Pixels> Bounds)
{
    public static WindowBounds Windowed(Bounds<Pixels> bounds) => new(WindowBoundsKind.Windowed, bounds);

    public static WindowBounds Maximized(Bounds<Pixels> restoreBounds) => new(WindowBoundsKind.Maximized, restoreBounds);

    public static WindowBounds Fullscreen(Bounds<Pixels> restoreBounds) => new(WindowBoundsKind.Fullscreen, restoreBounds);
}

public enum WindowBackgroundAppearance : byte
{
    Opaque,
    Transparent,
    Blurred,
}

public enum WindowDecorations : byte
{
    Server,
    Client,
}

public sealed record TitlebarOptions(string? Title = null, bool AppearsTransparent = false, Point<Pixels>? TrafficLightPosition = null);

/// <summary>Options for <see cref="AppContextBase.OpenWindow{TView}"/>.</summary>
public sealed record WindowOptions
{
    public WindowBounds? WindowBounds { get; init; }
    public TitlebarOptions? Titlebar { get; init; } = new();
    public bool Focus { get; init; } = true;
    public bool Show { get; init; } = true;
    public WindowKind Kind { get; init; } = WindowKind.Normal;

    /// <summary>The placement of a <see cref="WindowKind.AnchoredPopup"/> window (required for that kind).</summary>
    public Gpui.Popup.PopupOptions? Popup { get; init; }

    /// <summary>The layer-shell options of a <see cref="WindowKind.LayerShell"/> window (defaults when null).</summary>
    public Gpui.LayerShell.LayerShellOptions? LayerShell { get; init; }
    /// <summary>
    /// Whether the user can move the window (Rust's <c>is_movable</c>): on macOS <c>NSWindow.isMovable</c>, on Windows
    /// the caption hit test, <c>SC_MOVE</c> and <see cref="IPlatformWindow.StartWindowMove"/>. Programmatic moves still
    /// work. Ignored on Linux, as in Rust.
    /// </summary>
    public bool IsMovable { get; init; } = true;

    /// <summary>
    /// Whether the app, rather than AppKit, drags its custom titlebar (Rust's <c>app_owns_titlebar_drag</c>): the
    /// window moves only through <see cref="Window.StartWindowMove"/>. Independent of <see cref="IsMovable"/>. Only
    /// has an effect on macOS.
    /// </summary>
    public bool AppOwnsTitlebarDrag { get; init; }
    public bool IsResizable { get; init; } = true;
    public bool IsMinimizable { get; init; } = true;
    public DisplayId? DisplayId { get; init; }
    public WindowBackgroundAppearance WindowBackground { get; init; } = WindowBackgroundAppearance.Opaque;
    public string? AppId { get; init; }
    public Size<Pixels>? WindowMinSize { get; init; }
    public WindowDecorations? WindowDecorations { get; init; }

    /// <summary>The window's icon (X11 <c>_NET_WM_ICON</c>; the first frame is used). Ignored where the platform takes icons from the app bundle.</summary>
    public RenderImage? Icon { get; init; }

    public static Bounds<Pixels> DefaultBounds => new(new Point<Pixels>(0, 0), new Size<Pixels>(1024, 700));
}

/// <summary>What the platform needs to create a native window.</summary>
public sealed record WindowParams(Bounds<Pixels> Bounds, WindowOptions Options);

public enum WindowAppearance : byte
{
    Light,
    VibrantLight,
    Dark,
    VibrantDark,
}

/// <summary>
/// A clipboard provided by the operating system (Rust's <c>ClipboardKind</c>). Rust declares <see cref="Primary"/> and
/// <see cref="Find"/> only on the targets that have them; here every variant exists everywhere, and a platform without
/// one reads null from it and ignores writes to it.
/// </summary>
public enum ClipboardKind : byte
{
    /// <summary>The clipboard used by explicit cut, copy and paste commands.</summary>
    Standard,

    /// <summary>The primary selection (Linux): the most recently selected text, usually pasted with a middle click.</summary>
    Primary,

    /// <summary>macOS's find pasteboard, which shares the current search string between apps.</summary>
    Find,
}

/// <summary>
/// Clipboard contents: text, or an image (Rust's <c>ClipboardItem</c> with a <c>ClipboardEntry::Image</c>).
/// An image-only item has empty <see cref="Text"/>.
/// </summary>
public sealed record ClipboardItem(string Text)
{
    /// <summary>An encoded image on the clipboard, if any.</summary>
    public Image? Image { get; init; }

    public static ClipboardItem FromImage(Image image) => new("") { Image = image };
}

/// <summary>
/// What a platform asks of a frame (Rust's <c>RequestFrameOptions</c>). Not ported: <c>require_presentation</c> (the
/// port presents whenever it draws) and the profiler's request timestamps.
/// </summary>
public readonly record struct RequestFrameOptions
{
    /// <summary>
    /// Render everything again, cached views included, even when nothing changed: the renderer lost its GPU device and
    /// recreated it with an empty atlas, so reused output would point at sprites that no longer exist.
    /// </summary>
    public bool ForceRender { get; init; }

    /// <summary>
    /// Deliver the frame even to an inactive window that a platform would otherwise throttle (Rust's
    /// <c>bypass_inactive_throttling</c>); the test platform's scheduled ticks set it. Off for ordinary pacing.
    /// </summary>
    public bool BypassInactiveThrottling { get; init; }

    /// <summary>Present the frame even if nothing was redrawn (Rust's <c>require_presentation</c>).</summary>
    public bool RequirePresentation { get; init; }
}

/// <summary>Callbacks a platform window invokes. All are called on the main thread.</summary>
public sealed class PlatformWindowCallbacks
{
    public Action<RequestFrameOptions>? RequestFrame;
    public Func<PlatformInput, DispatchEventResult>? Input;
    public Action<bool>? ActiveStatusChange;
    public Action<bool>? HoverStatusChange;
    public Action<Size<Pixels>, float>? Resize;
    public Action? Moved;
    public Func<bool>? ShouldClose;
    public Action? Close;
    public Action? AppearanceChanged;

    /// <summary>
    /// The desktop's text antialiasing changed (Rust redraws every window on <c>set_system_rendering_mode</c>); the window
    /// renders every view again, so cached views don't keep glyphs drawn in the old mode.
    /// </summary>
    public Action? TextRenderingChanged;

    /// <summary>The window became visible or hidden (Rust's <c>on_visibility_change</c>); read <see cref="IPlatformWindow.Visibility"/>.</summary>
    public Action<WindowVisibility>? VisibilityChange;

    /// <summary>The window moved to another display, or its display changed (Rust's <c>on_display_changed</c>).</summary>
    public Action? DisplayChanged;

    /// <summary>Which window control (drag area, close, maximize, minimize) the app drew under the mouse, for native hit testing.</summary>
    public Func<WindowControlArea?>? HitTestWindowControl;

    /// <summary>
    /// The window's insets changed (Rust's <c>on_insets_changed</c>): continuously during animated transitions (the iOS
    /// keyboard, Android's inset animations), exactly at rest.
    /// </summary>
    public Action<WindowInsets>? InsetsChanged;

    /// <summary>The visible viewport may have changed (Rust's <c>on_visual_viewport_changed</c>); the window draws again.</summary>
    public Action? VisualViewportChanged;
}

/// <summary>A native window, as GPUI sees it.</summary>
public partial interface IPlatformWindow : IDisposable
{
    PlatformWindowCallbacks Callbacks { get; }

    Bounds<Pixels> Bounds { get; }

    WindowBounds WindowBounds { get; }

    Size<Pixels> ContentSize { get; }

    float ScaleFactor { get; }

    WindowAppearance Appearance { get; }

    Point<Pixels> MousePosition { get; }

    Modifiers Modifiers { get; }

    bool IsActive { get; }

    bool IsHovered { get; }

    IPlatformAtlas SpriteAtlas { get; }

    void SetTitle(string title);

    void Activate();

    void Minimize();

    void Zoom();

    void ToggleFullscreen();

    void Resize(Size<Pixels> size);

    /// <summary>
    /// Moves and resizes the window (Rust's <c>set_bounds</c>), in the terms of <see cref="Bounds"/>.
    /// Platforms that can't place windows only resize. Ignored while maximized or fullscreen.
    /// </summary>
    void SetBounds(Bounds<Pixels> bounds, DisplayId? displayId) => Resize(bounds.Size);

    void SetCursorStyle(CursorStyle style);

    /// <summary>Asks for <see cref="PlatformWindowCallbacks.RequestFrame"/> at the next vsync.</summary>
    void RequestFrame();

    /// <summary>Hands the current pointer press to the window system to move the window.</summary>
    void StartWindowMove()
    {
    }

    /// <summary>Hands the current pointer press to the window system to resize from <paramref name="edge"/>.</summary>
    void StartWindowResize(ResizeEdge edge)
    {
    }

    /// <summary>Opens the native window menu (Windows, Wayland, X11).</summary>
    void ShowWindowMenu(Point<Pixels> position)
    {
    }

    /// <summary>The width of the invisible client-side border used for resizing and shadows.</summary>
    void SetClientInset(Pixels inset)
    {
    }

    /// <summary>Asks for server- or client-side decorations (X11, Wayland).</summary>
    void RequestDecorations(WindowDecorations decorations)
    {
    }

    /// <summary>Who draws the decorations now, and which edges are tiled.</summary>
    Decorations Decorations => Decorations.Server;

    WindowControls WindowControls => WindowControls.All;

    bool IsMaximized => false;

    /// <summary>Asks the window system to draw the user's attention to this window (urgency hint, taskbar flash) if it isn't active.</summary>
    void RequestAttention()
    {
    }

    /// <summary>Performs the platform's titlebar double-click action (zoom or minimize on macOS, maximize elsewhere).</summary>
    void TitlebarDoubleClick()
    {
    }

    /// <summary>
    /// Shows a native message dialog and completes with the index of the chosen answer, or returns null
    /// if the platform has none (GPUI then renders a prompt in the window).
    /// </summary>
    Task<int>? Prompt(PromptLevel level, string message, string? detail, IReadOnlyList<PromptButton> answers) => null;

    /// <summary>
    /// Limits where the window receives pointer input (Rust's <c>set_input_region</c>): null means the
    /// whole window, an empty list none of it. Rectangles are in window coordinates.
    /// </summary>
    void SetInputRegion(IReadOnlyList<Bounds<Pixels>>? region)
    {
    }

    /// <summary>Plays the desktop's alert sound for this window (Rust's <c>play_system_bell</c>).</summary>
    void PlaySystemBell()
    {
    }

    /// <summary>
    /// Adds a platform view beneath the window's content, hidden until a drawn scene has a <see cref="PaintNativeView"/>
    /// for it (Rust's <c>attach_native_view</c>); disposing the result removes it. Returns null where native views can't
    /// be composited: everywhere but macOS, as in Rust.
    /// </summary>
    IDisposable? AttachNativeView(NativeViewId id, nint view) => null;

    /// <summary>Gives keyboard input to the native view, or back to the window's own content for null.</summary>
    void SetFocusedNativeView(NativeViewId? id)
    {
    }

    /// <summary>Registers the callback that decides whether a mouse event at a position belongs to a native view.</summary>
    void OnHitTestNativeView(Func<Point<Pixels>, NativeViewId?> callback)
    {
    }

    /// <summary>Registers the callback for the platform moving keyboard input to a native view (e.g. a click in it).</summary>
    void OnNativeViewFocused(Action<NativeViewId> callback)
    {
    }

    /// <summary>Registers the callback offered each key before the focused native view; it returns whether it used the key.</summary>
    void OnKeyDownBeforeNativeView(Func<KeyDownEvent, bool> callback)
    {
    }

    /// <summary>Changes a layer-shell surface's exclusive zone (Rust's <c>set_exclusive_zone</c>; Wayland layer-shell windows only).</summary>
    void SetExclusiveZone(Pixels zone)
    {
    }

    /// <summary>Changes which anchored edge a layer-shell surface's exclusive zone applies to (Rust's <c>set_exclusive_edge</c>).</summary>
    void SetExclusiveEdge(Gpui.LayerShell.Anchor edge)
    {
    }

    /// <summary>Presents a finished scene.</summary>
    void Draw(Scene scene);

    /// <summary>
    /// Connects the window to the platform's accessibility adapter (gpui's <c>a11y_init</c>). The
    /// adapter calls <paramref name="callbacks"/> when assistive technology connects, disconnects or
    /// requests an action. Default: no adapter, the tree is never built.
    /// </summary>
    void A11yInit(A11yCallbacks callbacks)
    {
    }

    /// <summary>
    /// Hands the adapter the tree's changes since the last update, on the foreground thread while
    /// drawing. <paramref name="update"/> and its nodes are reused after the call: copy what you keep.
    /// </summary>
    void A11yTreeUpdate(A11yTreeUpdate update)
    {
    }

    /// <summary>Tells the adapter that the window moved or resized (gpui's <c>a11y_update_window_bounds</c>).</summary>
    void A11yUpdateWindowBounds()
    {
    }

    /// <summary>Sets where IME candidate windows appear and receives composed text.</summary>
    void SetInputHandler(IPlatformInputHandler? handler);
}

/// <summary>Receives text input and IME composition from the platform.</summary>
public interface IPlatformInputHandler
{
    void ReplaceTextInRange(Range? range, string text);

    void ReplaceAndMarkTextInRange(Range? range, string text, Range? newSelectedRange);

    void UnmarkText();

    Bounds<Pixels>? BoundsForRange(Range range);

    Utf16Selection? SelectedTextRange();

    Range? MarkedTextRange();

    string? TextForRange(Range range);

    /// <summary>The text in <paramref name="range"/> clamped to the document, and the range it actually covers.</summary>
    string? TextForRange(Range range, out Range adjustedRange)
    {
        adjustedRange = range;
        return TextForRange(range);
    }

    int? CharacterIndexForPoint(Point<Pixels> point);

    /// <summary>The focus handle whose element registered this handler (Rust's <c>focus_id</c>); null if unknown.</summary>
    FocusId? FocusId => null;

    /// <summary>Moves the selection (Rust's <c>set_selected_text_range</c>).</summary>
    void SetSelectedTextRange(Range range)
    {
    }

    /// <summary>One rectangle per visual line of <paramref name="range"/> (Rust's <c>selection_bounds_for_range</c>).</summary>
    IReadOnlyList<Bounds<Pixels>> SelectionBoundsForRange(Range range) => [];

    /// <summary>The document's length in UTF-16 code units, if known (Rust's <c>text_length_utf16</c>).</summary>
    int? TextLengthUtf16() => null;

    /// <summary>The range platform text input may read and edit; null places no bound (Rust's <c>text_input_editable_range</c>).</summary>
    Range? TextInputEditableRange() => null;

    /// <summary>
    /// Whether the handler's element is still focused and accepts text now, even before the next frame (Rust's
    /// <c>query_accepts_focused_text_input</c>); fails closed.
    /// </summary>
    bool QueryAcceptsFocusedTextInput() => false;
}

/// <summary>The OS integration: run loop, windows, displays, clipboard, text system.</summary>
public partial interface IPlatform
{
    IDispatcher Dispatcher { get; }

    IPlatformTextSystem TextSystem { get; }

    /// <summary>Runs the platform's event loop, calling <paramref name="onFinishLaunching"/> once ready. Returns after <see cref="Quit"/>.</summary>
    void Run(Action onFinishLaunching);

    void Quit();

    /// <summary>
    /// Whether <see cref="QuitMode.Default"/> quits the application when its last window closes (Rust's
    /// <c>quits_after_last_window_by_default</c>): the backend's convention, not the build target's.
    /// </summary>
    bool QuitsAfterLastWindowByDefault { get; }

    void Activate(bool ignoringOtherApps);

    IReadOnlyList<IPlatformDisplay> Displays { get; }

    IPlatformDisplay? PrimaryDisplay { get; }

    IPlatformWindow OpenWindow(WindowId id, WindowParams options);

    WindowAppearance WindowAppearance { get; }

    /// <summary>
    /// Reads the current contents of the given clipboard (Rust's <c>read_clipboard</c>). A platform without that
    /// clipboard (<see cref="ClipboardKind.Primary"/> off Linux, <see cref="ClipboardKind.Find"/> off macOS) returns null.
    /// </summary>
    ClipboardItem? ReadClipboard(ClipboardKind kind);

    /// <summary>
    /// Replaces the contents of the given clipboard (Rust's <c>write_clipboard</c>). A platform without that clipboard
    /// ignores the write.
    /// </summary>
    void WriteClipboard(ClipboardKind kind, ClipboardItem item);

    /// <summary>
    /// Reads the given clipboard, completing once its contents are available (Rust's <c>read_clipboard_async</c>). Most
    /// platforms read synchronously and return a completed task; a platform whose clipboard access is asynchronous
    /// overrides this.
    /// </summary>
    Task<ClipboardItem?> ReadClipboardAsync(ClipboardKind kind) => Task.FromResult(ReadClipboard(kind));

    /// <summary>
    /// How clipboard reads rank the image representations a source offers (Rust's
    /// <c>set_clipboard_image_preferences</c>); unlisted formats stay eligible after the listed ones.
    /// </summary>
    void SetClipboardImagePreferences(ClipboardImagePreferences preferences)
    {
    }

    void OpenUrl(string url);

    /// <summary>Shows an open dialog. Returns null if cancelled.</summary>
    Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options);

    Task<string?> PromptForNewPath(string directory, string? suggestedName);

    /// <summary>Installs the application's menu bar on platforms with native menus.</summary>
    void InstallMenus(IReadOnlyList<Menu> menus, Keymap keymap)
    {
    }

    void SetDockMenu(IReadOnlyList<MenuItem> items, Keymap keymap)
    {
    }

    /// <summary>Called once at startup with the callbacks native menus use.</summary>
    void SetAppMenuCallbacks(AppMenuCallbacks callbacks)
    {
    }

    /// <summary>The active keyboard layout. Backends that can't query it report <see cref="KeyboardLayout.Unknown"/>.</summary>
    KeyboardLayout KeyboardLayout => KeyboardLayout.Unknown;

    /// <summary>Called once at startup; the platform calls <paramref name="callback"/> on the main thread after the keyboard layout changes.</summary>
    void OnKeyboardLayoutChange(Action callback)
    {
    }

    /// <summary>Shows <paramref name="path"/> in the file manager (Rust's <c>reveal_path</c>).</summary>
    void RevealPath(string path)
    {
    }

    /// <summary>Opens <paramref name="path"/> with the desktop's default application (Rust's <c>open_with_system</c>).</summary>
    void OpenWithSystem(string path)
    {
    }

    /// <summary>The desktop's titlebar button layout, or null for the platform default (Rust's <c>button_layout</c>).</summary>
    WindowButtonLayout? ButtonLayout => null;

    /// <summary>The desktop's text scaling factor (GNOME's <c>text-scaling-factor</c>; 1 elsewhere).</summary>
    float TextScaleFactor => 1f;

    /// <summary>Called once at startup; the platform calls <paramref name="callback"/> on the main thread after <see cref="TextScaleFactor"/> changes.</summary>
    void OnTextScaleFactorChange(Action callback)
    {
    }

    /// <summary>Called once at startup; the platform calls <paramref name="callback"/> on the main thread after <see cref="ButtonLayout"/> changes.</summary>
    void OnButtonLayoutChange(Action callback)
    {
    }

    /// <summary>Sets the windowing mode the platform starts in; called before <see cref="Run"/> (Rust's <c>set_initial_windowing</c>).</summary>
    void SetInitialWindowing(WindowingRequest request)
    {
    }

    /// <summary>Switches a capable platform between headless and windowed modes (see <see cref="App.RequestWindowing"/>).</summary>
    Task RequestWindowing(WindowingRequest request) =>
        Task.FromException(new NotSupportedException("this platform cannot switch between headless and windowed modes"));

    /// <summary>The environment of the display server a mode-switching platform is connected to; null while headless or when it can't switch.</summary>
    GraphicalEnvironment? GraphicalEnvironment => null;

    /// <summary>On Linux, the kind of display server in use; "" elsewhere.</summary>
    string CompositorName => "";

    /// <summary>Sets the app's identifier and user-visible name (Rust's <c>set_app_identity</c>).</summary>
    void SetAppIdentity(string identifier, string name)
    {
    }

    /// <summary>Posts a notification to the OS's notification center; a no-op where there is none.</summary>
    void ShowSystemNotification(SystemNotification notification)
    {
    }

    /// <summary>Removes the notification with this tag where the platform can. Completes once the platform calls return.</summary>
    Task DismissSystemNotification(string tag) => Task.CompletedTask;

    /// <summary>The platform calls <paramref name="callback"/> on the main thread when the user activates a notification.</summary>
    void OnSystemNotificationResponse(Action<SystemNotificationResponse> callback)
    {
    }
}

/// <summary>A keyboard layout (Rust's <c>PlatformKeyboardLayout</c>): a unique id and a display name.</summary>
public sealed record KeyboardLayout(string Id, string Name)
{
    public static KeyboardLayout Unknown { get; } = new("unknown", "unknown");
}

public sealed record PathPromptOptions(bool Files = true, bool Directories = false, bool Multiple = false, string? Prompt = null);
