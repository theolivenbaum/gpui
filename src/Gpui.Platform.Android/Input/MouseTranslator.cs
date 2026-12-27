namespace Gpui.Platform.Android.Input;

/// <summary>What a <c>MotionEvent</c> from a mouse or touchpad reports.</summary>
public enum MouseAction : byte
{
    /// <summary><c>ACTION_HOVER_ENTER</c>/<c>ACTION_HOVER_MOVE</c>: moved with no button held.</summary>
    Hover,
    /// <summary><c>ACTION_HOVER_EXIT</c>: left the window.</summary>
    Exit,
    /// <summary><c>ACTION_BUTTON_PRESS</c>.</summary>
    Press,
    /// <summary><c>ACTION_BUTTON_RELEASE</c>.</summary>
    Release,
    /// <summary><c>ACTION_MOVE</c> with a button held.</summary>
    Drag,
    /// <summary><c>ACTION_SCROLL</c>: a wheel turned (<c>AXIS_VSCROLL</c>, <c>AXIS_HSCROLL</c>).</summary>
    Scroll,
}

/// <summary>Android <c>MotionEvent.BUTTON_*</c> flags.</summary>
[Flags]
public enum AndroidButtons
{
    None = 0,
    Primary = 1,
    Secondary = 2,
    Tertiary = 4,
    Back = 8,
    Forward = 16,
    StylusPrimary = 32,
    StylusSecondary = 64,
}

/// <summary>Turns mouse samples (a mouse or touchpad attached to the device) into GPUI's pointer events.</summary>
public sealed class MouseTranslator(TouchSettings settings)
{
    private TimeSpan? _lastPressTime;
    private MouseButton _lastPressButton;
    private Point<Pixels> _lastPressPosition;
    private int _clickCount;

    /// <param name="action">What happened.</param>
    /// <param name="actionButton">The button pressed or released (<c>getActionButton</c>).</param>
    /// <param name="buttons">The buttons held (<c>getButtonState</c>).</param>
    /// <param name="scrollX"><c>AXIS_HSCROLL</c>: positive to the right.</param>
    /// <param name="scrollY"><c>AXIS_VSCROLL</c>: positive away from the user.</param>
    public PlatformInput? Translate(MouseAction action, AndroidButtons actionButton, AndroidButtons buttons, Point<Pixels> position,
        float scrollX, float scrollY, TimeSpan time, Modifiers modifiers)
    {
        switch (action)
        {
            case MouseAction.Hover:
                return new MouseMoveEvent(position, null, modifiers);
            case MouseAction.Exit:
                return new MouseExitEvent(position, Pressed(buttons), modifiers);
            case MouseAction.Drag:
                return new MouseMoveEvent(position, Pressed(buttons), modifiers);
            case MouseAction.Press when Button(actionButton) is { } pressed:
                bool repeat = pressed == _lastPressButton && _lastPressTime is { } lastPress && time - lastPress <= settings.DoubleTapTimeout
                    && MathF.Abs(position.X.Value - _lastPressPosition.X.Value) <= settings.TouchSlop.Value
                    && MathF.Abs(position.Y.Value - _lastPressPosition.Y.Value) <= settings.TouchSlop.Value;
                _clickCount = repeat ? _clickCount + 1 : 1;
                (_lastPressTime, _lastPressButton, _lastPressPosition) = (time, pressed, position);
                return new MouseDownEvent(pressed, position, modifiers, _clickCount);
            case MouseAction.Release when Button(actionButton) is { } released:
                return new MouseUpEvent(released, position, modifiers, released == _lastPressButton ? _clickCount : 1);
            case MouseAction.Scroll when scrollX != 0 || scrollY != 0:
                // Same signs as Windows' WM_MOUSEWHEEL/WM_MOUSEHWHEEL mapping: away from the user scrolls content down.
                return new ScrollWheelEvent(position, ScrollDelta.FromLines(-scrollX, scrollY), modifiers);
            case MouseAction.Press:
            case MouseAction.Release:
            case MouseAction.Scroll:
                return null;
        }
        return null;
    }

    private static MouseButton? Pressed(AndroidButtons buttons) =>
        (buttons & (AndroidButtons.Primary | AndroidButtons.StylusPrimary)) != 0 ? MouseButton.Left
        : (buttons & (AndroidButtons.Secondary | AndroidButtons.StylusSecondary)) != 0 ? MouseButton.Right
        : (buttons & AndroidButtons.Tertiary) != 0 ? MouseButton.Middle
        : null;

    private static MouseButton? Button(AndroidButtons button) => button switch
    {
        AndroidButtons.Primary or AndroidButtons.StylusPrimary => MouseButton.Left,
        AndroidButtons.Secondary or AndroidButtons.StylusSecondary => MouseButton.Right,
        AndroidButtons.Tertiary => MouseButton.Middle,
        AndroidButtons.Back => MouseButton.Back,
        AndroidButtons.Forward => MouseButton.Forward,
        _ => null,
    };
}
