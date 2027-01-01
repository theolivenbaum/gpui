namespace Gpui.Testing;

// Mobile window calls on the test window: soft keyboard requests, text input configuration and state changes are
// recorded, and insets/visual viewport changes can be simulated.
public sealed partial class TestWindow
{
    /// <summary>Soft keyboard requests, in order: true for show, false for hide.</summary>
    public List<bool> SoftKeyboardRequests { get; } = [];

    /// <summary>Text input configurations GPUI forwarded, in order.</summary>
    public List<TextInputConfiguration> TextInputConfigurations { get; } = [];

    /// <summary>Text input state changes GPUI reported, in order.</summary>
    public List<TextInputStateChange> TextInputStateChanges { get; } = [];

    /// <summary>The visible viewport (the content area unless a test sets it).</summary>
    public Bounds<Pixels>? VisualViewport { get; set; }

    public Bounds<Pixels> VisualViewportBounds => VisualViewport ?? new Bounds<Pixels>(default, ContentSize);

    public void ShowSoftKeyboard() => SoftKeyboardRequests.Add(true);

    public void HideSoftKeyboard() => SoftKeyboardRequests.Add(false);

    public void SetTextInputConfiguration(TextInputConfiguration configuration) => TextInputConfigurations.Add(configuration);

    public void TextInputStateChanged(TextInputStateChange change) => TextInputStateChanges.Add(change);

    /// <summary>The extra touch samples GPUI last asked for (port-only <see cref="Window.TouchSampleReplay"/>).</summary>
    public TouchSampleReplay TouchSampleReplay { get; private set; }

    public void SetTouchSampleReplay(TouchSampleReplay replay) => TouchSampleReplay = replay;

    /// <summary>Changes the insets and tells GPUI, as a mobile platform does when the keyboard or safe area moves.</summary>
    public void SimulateInsetsChange(WindowInsets insets)
    {
        Insets = insets;
        Callbacks.InsetsChanged?.Invoke(insets);
    }

    /// <summary>Changes the visible viewport and tells GPUI.</summary>
    public void SimulateVisualViewportChange(Bounds<Pixels> viewport)
    {
        VisualViewport = viewport;
        Callbacks.VisualViewportChanged?.Invoke();
    }
}
