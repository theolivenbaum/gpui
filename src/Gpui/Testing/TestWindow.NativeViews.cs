namespace Gpui.Testing;

// Native views on the test window, which attaches them like Rust's test platform does.
public sealed partial class TestWindow
{
    private Func<Point<Pixels>, NativeViewId?>? _hitTestNativeView;
    private Action<NativeViewId>? _nativeViewFocused;
    private Func<KeyDownEvent, bool>? _keyDownBeforeNativeView;

    /// <summary>Whether this window composites native views (true, as Rust's test window; false acts like Linux).</summary>
    public bool SupportsNativeViews { get; set; } = true;

    /// <summary>How many native views are attached.</summary>
    public int AttachedNativeViews { get; private set; }

    /// <summary>The native view that has keyboard input, if any.</summary>
    public NativeViewId? FocusedNativeView { get; private set; }

    public IDisposable? AttachNativeView(NativeViewId id, nint view)
    {
        if (!SupportsNativeViews)
        {
            return null;
        }
        AttachedNativeViews++;
        return new Attachment(this);
    }

    private sealed class Attachment(TestWindow window) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                window.AttachedNativeViews--;
            }
        }
    }

    public void SetFocusedNativeView(NativeViewId? id) => FocusedNativeView = id;

    public void OnHitTestNativeView(Func<Point<Pixels>, NativeViewId?> callback) => _hitTestNativeView = callback;

    public void OnNativeViewFocused(Action<NativeViewId> callback) => _nativeViewFocused = callback;

    public void OnKeyDownBeforeNativeView(Func<KeyDownEvent, bool> callback) => _keyDownBeforeNativeView = callback;

    /// <summary>The native view a mouse event at <paramref name="position"/> would reach.</summary>
    public NativeViewId? HitTestNativeView(Point<Pixels> position) => _hitTestNativeView?.Invoke(position);

    /// <summary>Simulates the platform giving keyboard input to a native view, e.g. after a click in it.</summary>
    public void SimulateNativeViewFocused(NativeViewId id) => _nativeViewFocused?.Invoke(id);

    /// <summary>Offers a key to GPUI before the focused native view; returns whether GPUI used it.</summary>
    public bool SimulateKeyDownBeforeNativeView(KeyDownEvent keyDown) => _keyDownBeforeNativeView?.Invoke(keyDown) ?? false;
}
