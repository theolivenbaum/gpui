namespace Gpui;

// Mobile window services (Rust's visual_viewport_bounds, fully_visible_bounds, request_virtual_keyboard, the text input
// configuration and state notifications).
public sealed partial class Window
{
    private FocusId? _focusedTextInput;
    private TextInputConfiguration? _lastTextInputConfiguration;

    /// <summary>
    /// The platform's visible viewport in window-local logical pixels (Rust's <c>visual_viewport_bounds</c>): unlike
    /// <see cref="ViewportSize"/>, it can shrink or move when the keyboard opens.
    /// </summary>
    public Bounds<Pixels> VisualViewportBounds => PlatformWindow.VisualViewportBounds;

    /// <summary>
    /// A conservative rectangle avoiding what the platform knows to be obscured (Rust's <c>fully_visible_bounds</c>): the
    /// visual viewport intersected with the layout area inset by the safe area and the keyboard.
    /// </summary>
    public Bounds<Pixels> FullyVisibleBounds
    {
        get
        {
            Edges<Pixels> insets = PlatformWindow.Insets.Effective;
            Size<Pixels> viewport = ViewportSize;
            float left = Math.Min(Math.Max(insets.Left.Value, 0), viewport.Width.Value);
            float top = Math.Min(Math.Max(insets.Top.Value, 0), viewport.Height.Value);
            float right = Math.Max(viewport.Width.Value - Math.Max(insets.Right.Value, 0), left);
            float bottom = Math.Max(viewport.Height.Value - Math.Max(insets.Bottom.Value, 0), top);
            Bounds<Pixels> visual = VisualViewportBounds;
            float x0 = Math.Max(left, visual.Origin.X.Value);
            float y0 = Math.Max(top, visual.Origin.Y.Value);
            float x1 = Math.Min(right, visual.Origin.X.Value + visual.Size.Width.Value);
            float y1 = Math.Min(bottom, visual.Origin.Y.Value + visual.Size.Height.Value);
            return new Bounds<Pixels>(new Point<Pixels>(x0, y0), new Size<Pixels>(Math.Max(x1 - x0, 0), Math.Max(y1 - y0, 0)));
        }
    }

    /// <summary>
    /// Asks for the virtual keyboard for the focused text input (Rust's <c>request_virtual_keyboard</c>). Call it from a
    /// user gesture where the platform requires one; the platform may decline. Focus and layout don't change.
    /// </summary>
    public void RequestVirtualKeyboard() => PlatformWindow.ShowSoftKeyboard();

    /// <summary>Asks to dismiss the virtual keyboard without changing GPUI focus (Rust's <c>dismiss_virtual_keyboard</c>).</summary>
    public void DismissVirtualKeyboard() => PlatformWindow.HideSoftKeyboard();

    /// <summary>
    /// Tells native text services the focused component's text changed (Rust's <c>notify_text_input_changed</c>): text
    /// components call it after edits the app made, as well as notifying. Unfocused or unregistered components are ignored.
    /// </summary>
    public void NotifyTextInputChanged(FocusHandle focus)
    {
        if (_focusedTextInput == focus.Id && focus.IsFocused(this))
        {
            NoteTextInputActivity();
            PlatformWindow.TextInputStateChanged(TextInputStateChange.ContentChanged);
        }
    }

    /// <summary>Tells native text services the focused component's selection changed (Rust's <c>notify_text_selection_changed</c>).</summary>
    public void NotifyTextSelectionChanged(FocusHandle focus)
    {
        if (_focusedTextInput == focus.Id && focus.IsFocused(this))
        {
            NoteTextInputActivity();
            PlatformWindow.TextInputStateChanged(TextInputStateChange.SelectionChanged);
        }
    }

    /// <summary>
    /// After each frame (Rust's end of <c>draw</c>): forwards the focused handler's text input configuration when it
    /// changed (the default with no handler, so a field's preferences don't outlive its focus), and tells the platform
    /// when the window gains or loses a focused text input.
    /// </summary>
    private void SyncTextInputState(IInputHandler? handler)
    {
        FocusId? focusedTextInput = handler is not null && handler.AcceptsTextInput(this, _app) ? _focusedId : null;
        TextInputConfiguration configuration = handler?.TextInputConfiguration(this, _app) ?? default;
        if (_lastTextInputConfiguration != configuration)
        {
            _lastTextInputConfiguration = configuration;
            PlatformWindow.SetTextInputConfiguration(configuration);
        }
        FocusId? previous = _focusedTextInput;
        _focusedTextInput = focusedTextInput;
        if (previous.HasValue != focusedTextInput.HasValue)
        {
            PlatformWindow.TextInputStateChanged(focusedTextInput.HasValue ? TextInputStateChange.FocusGained : TextInputStateChange.FocusLost);
        }
    }
}
