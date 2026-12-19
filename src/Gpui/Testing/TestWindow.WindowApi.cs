namespace Gpui.Testing;

// Window-level platform calls on the test window (Rust's TestWindow): visibility, app id, background
// appearance, edited state and the rest are recorded so tests can assert on them.
public sealed partial class TestWindow
{
    /// <summary>The platform that opened the window.</summary>
    internal TestPlatform? Platform { get; init; }

    /// <summary>The GPUI window this platform window belongs to.</summary>
    public WindowId Id { get; init; }
}
