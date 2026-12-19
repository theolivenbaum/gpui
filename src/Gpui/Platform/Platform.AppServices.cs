namespace Gpui;

/// <summary>Credentials stored in the platform keychain (Rust's <c>(String, Vec&lt;u8&gt;)</c> from <c>read_credentials</c>).</summary>
public sealed record Credentials(string Username, byte[] Password);

/// <summary>When GPUI hides the mouse cursor in response to keyboard input (Rust's <c>CursorHideMode</c>).</summary>
public enum CursorHideMode : byte
{
    /// <summary>Never hide the cursor automatically.</summary>
    Never,

    /// <summary>Hide on character-producing key presses and text input, including IME composition.</summary>
    OnTyping,

    /// <summary>Hide as for <see cref="OnTyping"/>, and when a key binding resolves to an action that consumes the keystroke.</summary>
    OnTypingAndAction,
}

/// <summary>The text rendering mode used for drawing glyphs (Rust's <c>TextRenderingMode</c>).</summary>
public enum TextRenderingMode : byte
{
    /// <summary>The platform's default text rendering mode.</summary>
    PlatformDefault,

    /// <summary>Subpixel (ClearType-style) text rendering.</summary>
    Subpixel,

    /// <summary>Grayscale text rendering.</summary>
    Grayscale,
}

// App-level platform services ported from platform.rs's `Platform` trait. Defaults are what Rust's platforms do
// where they don't implement a call (macOS-only calls are no-ops elsewhere).
public partial interface IPlatform
{
    /// <summary>Hides the application (Rust's <c>hide</c>; macOS only).</summary>
    void Hide()
    {
    }

    /// <summary>Hides the other applications (Rust's <c>hide_other_apps</c>; macOS only).</summary>
    void HideOtherApps()
    {
    }

    /// <summary>Shows the other applications again (Rust's <c>unhide_other_apps</c>; macOS only).</summary>
    void UnhideOtherApps()
    {
    }

    /// <summary>
    /// Relaunches the app once this process exits, then quits (Rust's <c>restart</c>): the binary is
    /// <paramref name="binaryPath"/>, else <see cref="AppPath"/>. Default: nothing happens.
    /// </summary>
    void Restart(string? binaryPath, IReadOnlyList<string> arguments)
    {
    }

    /// <summary>The path of the running app (Rust's <c>app_path</c>): the executable, or the bundle on macOS.</summary>
    string AppPath() => Environment.ProcessPath ?? throw new InvalidOperationException("the path of the current executable is unknown");

    /// <summary>Writes credentials to the platform keychain (Rust's <c>write_credentials</c>).</summary>
    Task WriteCredentials(string key, string username, byte[] password) =>
        Task.FromException(new NotSupportedException("this platform has no credential store"));

    /// <summary>
    /// Writes credentials unless an item with this key and username exists, atomically; true if written
    /// (Rust's <c>write_credentials_if_not_exists</c>). Fails where the store can't create atomically (all but macOS/iOS).
    /// </summary>
    Task<bool> WriteCredentialsIfNotExists(string key, string username, byte[] password) =>
        Task.FromException<bool>(new NotSupportedException("this platform does not support atomic credential writes"));

    /// <summary>Reads the credentials written under <paramref name="key"/>, or null (Rust's <c>read_credentials</c>).</summary>
    Task<Credentials?> ReadCredentials(string key) =>
        Task.FromException<Credentials?>(new NotSupportedException("this platform has no credential store"));

    /// <summary>Deletes the credentials written under <paramref name="key"/> (Rust's <c>delete_credentials</c>).</summary>
    Task DeleteCredentials(string key) =>
        Task.FromException(new NotSupportedException("this platform has no credential store"));

    /// <summary>Registers this app as the handler of <paramref name="scheme"/> URLs (Rust's <c>register_url_scheme</c>).</summary>
    Task RegisterUrlScheme(string scheme) => Task.FromException(new NotSupportedException("register_url_scheme unimplemented"));

    /// <summary>Called once at startup; the platform calls <paramref name="callback"/> when the OS asks the app to open URLs.</summary>
    void OnOpenUrls(Action<IReadOnlyList<string>> callback)
    {
    }

    /// <summary>Reads the primary selection (Rust's <c>read_from_primary</c>; Linux only).</summary>
    ClipboardItem? ReadFromPrimary() => null;

    /// <summary>Writes the primary selection (Rust's <c>write_to_primary</c>; Linux only).</summary>
    void WriteToPrimary(ClipboardItem item)
    {
    }

    /// <summary>Hides the pointer over the hovered window until the mouse moves (Rust's <c>hide_cursor_until_mouse_moves</c>).</summary>
    void HideCursorUntilMouseMoves()
    {
    }

    /// <summary>False while <see cref="HideCursorUntilMouseMoves"/> is in effect (Rust's <c>is_cursor_visible</c>).</summary>
    bool IsCursorVisible => true;

    /// <summary>Whether the user configured scrollbars to auto-hide (Rust's <c>should_auto_hide_scrollbars</c>).</summary>
    bool ShouldAutoHideScrollbars => false;

    /// <summary>The app's windows front to back, or null where the platform can't tell (Rust's <c>window_stack</c>).</summary>
    IReadOnlyList<WindowId>? WindowStack => null;

    /// <summary>Forces light or dark window chrome, or follows the system for null (Rust's <c>set_window_appearance</c>; Windows only).</summary>
    void SetWindowAppearance(WindowAppearance? appearance)
    {
    }
}
