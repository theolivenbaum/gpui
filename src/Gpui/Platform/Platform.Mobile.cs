namespace Gpui;

/// <summary>
/// The application's lifecycle phase as the operating system reports it (Rust's <c>AppLifecyclePhase</c>).
/// <see cref="Inactive"/> means visible but not receiving input (a system dialog on top); <see cref="Background"/> means
/// not visible, with the process liable to be killed at any time after.
/// <list type="table">
/// <listheader><term>Phase</term><description>iOS / Android</description></listheader>
/// <item><term><see cref="Active"/></term><description><c>didBecomeActive</c> / <c>onResume</c></description></item>
/// <item><term><see cref="Inactive"/></term><description><c>willResignActive</c> / <c>onPause</c></description></item>
/// <item><term><see cref="Background"/></term><description><c>didEnterBackground</c> / <c>onStop</c></description></item>
/// <item><term><see cref="Foreground"/></term><description><c>willEnterForeground</c> / <c>onStart</c></description></item>
/// </list>
/// </summary>
public enum AppLifecyclePhase : byte
{
    /// <summary>Foreground and receiving input.</summary>
    Active,
    /// <summary>Foreground (visible) but not receiving input.</summary>
    Inactive,
    /// <summary>Not visible. The GPU surface may be destroyed and the process may be killed without further notice.</summary>
    Background,
    /// <summary>Becoming visible again, before input is restored.</summary>
    Foreground,
    /// <summary>
    /// The native scene disconnected; its windows may reconnect later. Not a termination notice, nor a guaranteed last
    /// chance to save state.
    /// </summary>
    Disconnected,
}

/// <summary>A change in the state of the focused text input (Rust's <c>TextInputStateChange</c>).</summary>
public enum TextInputStateChange : byte
{
    /// <summary>The window went from no active text input to one.</summary>
    FocusGained,
    /// <summary>The window no longer has an active text input.</summary>
    FocusLost,
    /// <summary>The selection or caret moved.</summary>
    SelectionChanged,
    /// <summary>The document changed outside platform-initiated edits.</summary>
    ContentChanged,
}

/// <summary>Automatic capitalization applied by software keyboards (Rust's <c>Autocapitalize</c>).</summary>
public enum Autocapitalize : byte
{
    /// <summary>No automatic capitalization.</summary>
    None,
    /// <summary>Capitalize the first letter of each word.</summary>
    Words,
    /// <summary>Capitalize the first letter of each sentence.</summary>
    Sentences,
    /// <summary>Capitalize every letter.</summary>
    Characters,
}

/// <summary>
/// The action a software keyboard advertises on its confirm ("enter") key (Rust's <c>TextInputAction</c>): HTML's
/// <c>enterkeyhint</c> values, which also map onto Android's <c>IME_ACTION_*</c> and iOS's <c>UIReturnKeyType</c>.
/// Only the key's presentation changes; pressing it is still ordinary input.
/// </summary>
public enum TextInputAction : byte
{
    /// <summary>Let the platform choose (emit no hint).</summary>
    Unspecified,
    /// <summary>Inserting a line break.</summary>
    Enter,
    /// <summary>Committing the field's value.</summary>
    Done,
    /// <summary>Navigating to the typed target.</summary>
    Go,
    /// <summary>Moving to the next field.</summary>
    Next,
    /// <summary>Moving to the previous field.</summary>
    Previous,
    /// <summary>Executing a search.</summary>
    Search,
    /// <summary>Sending a message.</summary>
    Send,
}

/// <summary>
/// Text-assistance preferences of the focused text region (Rust's <c>TextInputConfiguration</c>), from
/// <see cref="IInputHandler.TextInputConfiguration"/>, forwarded to the platform when they change. The default turns all
/// assistance off and asks for no particular action key.
/// </summary>
/// <param name="Autocorrect">Whether the platform may correct entered text.</param>
/// <param name="Autocapitalize">How software keyboards capitalize entered text.</param>
/// <param name="Suggestions">Whether software keyboards may offer word suggestions and spellcheck.</param>
/// <param name="InputAction">The action advertised on the keyboard's confirm key.</param>
public readonly record struct TextInputConfiguration(
    bool Autocorrect = false,
    Autocapitalize Autocapitalize = Autocapitalize.None,
    bool Suggestions = false,
    TextInputAction InputAction = TextInputAction.Unspecified);

// Mobile lifecycle notifications from platform.rs's `Platform` trait, with Rust's defaults (desktops never call them).
public partial interface IPlatform
{
    /// <summary>Registers the callback for OS-managed lifecycle transitions (Rust's <c>on_app_lifecycle</c>).</summary>
    void OnAppLifecycle(Action<AppLifecyclePhase> callback)
    {
    }

    /// <summary>Registers the callback for the OS's memory-pressure warnings (Rust's <c>on_memory_warning</c>).</summary>
    void OnMemoryWarning(Action callback)
    {
    }
}

// Mobile window calls from platform.rs's `PlatformWindow`, with Rust's defaults.
public partial interface IPlatformWindow
{
    /// <summary>
    /// The visible viewport in logical pixels relative to the content origin (Rust's <c>visual_viewport_bounds</c>): smaller
    /// or offset where a keyboard or zoom obscures content, without changing the layout size.
    /// </summary>
    Bounds<Pixels> VisualViewportBounds => new(default, ContentSize);

    /// <summary>Asks the platform to show the soft keyboard (Rust's <c>show_soft_keyboard</c>).</summary>
    void ShowSoftKeyboard()
    {
    }

    /// <summary>Asks the platform to hide the soft keyboard (Rust's <c>hide_soft_keyboard</c>).</summary>
    void HideSoftKeyboard()
    {
    }

    /// <summary>
    /// Applies the focused text region's configuration to the platform's input session (Rust's
    /// <c>set_text_input_configuration</c>); called only when it changes, since reconfiguring can restart the IME.
    /// </summary>
    void SetTextInputConfiguration(TextInputConfiguration configuration)
    {
    }

    /// <summary>Tells the platform's text services that the text input state changed (Rust's <c>text_input_state_changed</c>).</summary>
    void TextInputStateChanged(TextInputStateChange change)
    {
    }

    /// <summary>
    /// Port-only: which extra touch samples the platform should deliver (<see cref="Window.TouchSampleReplay"/>). Platforms
    /// without coalesced or predicted touches ignore it.
    /// </summary>
    void SetTouchSampleReplay(TouchSampleReplay replay)
    {
    }
}
