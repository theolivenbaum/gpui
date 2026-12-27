namespace Gpui.Platform.iOS;

/// <summary>
/// The keyboard's part of a window's insets and the swipe-down that dismisses it (Rust's <c>set_keyboard_height</c>,
/// <c>handle_keyboard_dismiss_touch</c>, <c>current_insets</c>), on plain values so it is tested without UIKit.
/// </summary>
internal sealed class KeyboardInsets
{
    /// <summary>How far down a touch must travel, mostly vertically, to dismiss the keyboard.</summary>
    public static readonly Pixels DismissDistance = new(24);

    private (TouchId Id, Point<Pixels> Start)? _dismissTouch;

    /// <summary>The keyboard's height in points; 0 while it is hidden.</summary>
    public float KeyboardHeight { get; private set; }

    /// <summary>
    /// Records the keyboard's height from <c>UIKeyboardWillChangeFrameNotification</c> (0 when it hides); true when it
    /// changed by more than half a point, so the insets changed.
    /// </summary>
    public bool SetKeyboardHeight(float height)
    {
        height = Math.Max(height, 0);
        if (MathF.Abs(KeyboardHeight - height) <= 0.5f)
        {
            return false;
        }
        KeyboardHeight = height;
        if (height <= 0)
        {
            _dismissTouch = null;
        }
        return true;
    }

    /// <summary>
    /// Follows a touch while the keyboard shows; true when it swiped down far enough, mostly vertically, to dismiss the
    /// keyboard.
    /// </summary>
    public bool HandleDismissTouch(TouchEvent touch)
    {
        if (KeyboardHeight <= 0)
        {
            _dismissTouch = null;
            return false;
        }
        switch (touch.Phase)
        {
            case TouchPhase.Started:
                _dismissTouch ??= (touch.Id, touch.Position);
                return false;
            case TouchPhase.Moved:
                if (_dismissTouch is not { } tracked || tracked.Id != touch.Id)
                {
                    return false;
                }
                Point<Pixels> delta = touch.Position - tracked.Start;
                if (delta.Y.Value >= DismissDistance.Value && MathF.Abs(delta.Y.Value) > MathF.Abs(delta.X.Value) * 1.25f)
                {
                    _dismissTouch = null;
                    return true;
                }
                return false;
            case TouchPhase.Ended or TouchPhase.Cancelled:
                if (_dismissTouch is { } ended && ended.Id == touch.Id)
                {
                    _dismissTouch = null;
                }
                return false;
        }
        return false;
    }

    /// <summary>
    /// The window's insets (Rust's <c>current_insets</c>): the view's <c>safeAreaInsets</c>, the keyboard at the bottom,
    /// and the display's corner radii where UIKit reports them.
    /// </summary>
    public static WindowInsets Compose(UIEdgeInsets safeArea, float keyboardHeight, Corners<Pixels> cornerRadii) => new(
        new Edges<Pixels>((float)safeArea.Top, (float)safeArea.Right, (float)safeArea.Bottom, (float)safeArea.Left),
        new Edges<Pixels>(0, 0, keyboardHeight, 0),
        cornerRadii);

    /// <summary>Whether a layout pass changed the size or scale (Rust's <c>handle_layout_change</c> threshold).</summary>
    public static bool LayoutChanged(Size<Pixels> oldSize, float oldScale, Size<Pixels> newSize, float newScale) =>
        oldSize != newSize || MathF.Abs(oldScale - newScale) >= 0.01f;
}
