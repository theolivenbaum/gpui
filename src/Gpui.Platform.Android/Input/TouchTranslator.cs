namespace Gpui.Platform.Android.Input;

/// <summary>What a <c>MotionEvent</c> from a touch screen reports (its <c>getActionMasked()</c>).</summary>
public enum TouchAction : byte
{
    /// <summary><c>ACTION_DOWN</c>: the first finger touched.</summary>
    Down,
    /// <summary><c>ACTION_POINTER_DOWN</c>: another finger touched.</summary>
    PointerDown,
    /// <summary><c>ACTION_MOVE</c>.</summary>
    Move,
    /// <summary><c>ACTION_POINTER_UP</c>: a finger lifted while others stay down.</summary>
    PointerUp,
    /// <summary><c>ACTION_UP</c>: the last finger lifted.</summary>
    Up,
    /// <summary><c>ACTION_CANCEL</c>: the system took the gesture.</summary>
    Cancel,
}

/// <summary>One finger of a touch sample, in logical pixels relative to the window.</summary>
public readonly record struct TouchPointer(int Id, Point<Pixels> Position);

/// <summary>
/// Gesture thresholds, in logical pixels and time, from Android's <c>ViewConfiguration</c> (its defaults here).
/// </summary>
public sealed record TouchSettings
{
    /// <summary>How far a finger travels before a press becomes a scroll (<c>getScaledTouchSlop</c>: 8dp).</summary>
    public Pixels TouchSlop { get; init; } = new(8);

    /// <summary>How long a still finger waits before it becomes a press that drags (<c>getLongPressTimeout</c>).</summary>
    public TimeSpan LongPressTimeout { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>The longest gap between taps of a double tap (<c>getDoubleTapTimeout</c>).</summary>
    public TimeSpan DoubleTapTimeout { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>How far apart the taps of a double tap may be (<c>getScaledDoubleTapSlop</c>: 100dp).</summary>
    public Pixels DoubleTapSlop { get; init; } = new(100);
}

/// <summary>
/// Turns touch-screen samples into the pointer events GPUI's core has today, as Rust's iOS backend did before GPUI had a
/// touch API: a tap is a left click at the touch point (two quick taps a double click), a drag past the touch slop
/// scrolls with pixel deltas that follow the finger (<see cref="ScrollWheelEvent"/> with touch phases), a finger held
/// still for the long-press timeout presses the left button so the next moves drag (text selection, drag and drop), and
/// two fingers pinch (<see cref="PinchEvent"/>). Every gesture ends with a <see cref="MouseExitEvent"/>, so hover styles
/// don't stick after the finger lifts. When the core gains touch events (Rust's <c>TouchEvent</c>, <c>TouchPhase</c>
/// with <c>Cancelled</c>, <c>LongPressEvent</c>), the window should deliver those instead (TODO.md, Android).
/// </summary>
public sealed class TouchTranslator(TouchSettings settings)
{
    private enum Gesture : byte
    {
        Idle,
        /// <summary>A finger is down and hasn't moved past the slop: a tap, a scroll or a long press.</summary>
        Pending,
        /// <summary>A long press: the left button is down and moves drag.</summary>
        Pressed,
        Scrolling,
        Pinching,
        /// <summary>The gesture ended early (e.g. one finger of a pinch lifted): ignore samples until every finger is up.</summary>
        Ignoring,
    }

    private Gesture _gesture;
    private int _primary;
    private int _secondary;
    private Point<Pixels> _start;
    private Point<Pixels> _last;
    private TimeSpan _downTime;
    private float _pinchDistance;
    private Point<Pixels> _pinchCenter;
    private TimeSpan? _lastTapTime;
    private Point<Pixels> _lastTapPosition;
    private int _lastTapCount;

    public TouchSettings Settings { get; } = settings;

    /// <summary>When a still finger becomes a press (call <see cref="Tick"/> then), or null when no finger waits.</summary>
    public TimeSpan? LongPressDeadline => _gesture == Gesture.Pending ? _downTime + Settings.LongPressTimeout : null;

    /// <summary>Whether a finger is down.</summary>
    public bool IsActive => _gesture != Gesture.Idle;

    /// <summary>
    /// Translates one sample. <paramref name="actionPointer"/> is the finger that went down or up (for the pointer
    /// actions); <paramref name="pointers"/> are every finger's current position. Events are appended to
    /// <paramref name="output"/>.
    /// </summary>
    public void Handle(TouchAction action, int actionPointer, ReadOnlySpan<TouchPointer> pointers, TimeSpan time, Modifiers modifiers, List<PlatformInput> output)
    {
        switch (action)
        {
            case TouchAction.Down:
                Reset();
                if (!TryFind(pointers, actionPointer, out Point<Pixels> down))
                {
                    return;
                }
                _gesture = Gesture.Pending;
                _primary = actionPointer;
                _start = _last = down;
                _downTime = time;
                output.Add(new MouseMoveEvent(down, null, modifiers));
                break;

            case TouchAction.PointerDown:
                if (_gesture is Gesture.Pending or Gesture.Scrolling && TryFind(pointers, _primary, out Point<Pixels> first)
                    && TryFind(pointers, actionPointer, out Point<Pixels> second))
                {
                    if (_gesture == Gesture.Scrolling)
                    {
                        output.Add(new ScrollWheelEvent(_last, ScrollDelta.FromPixels(default), modifiers, TouchPhase.Ended));
                    }
                    _gesture = Gesture.Pinching;
                    _secondary = actionPointer;
                    _pinchDistance = Distance(first, second);
                    _pinchCenter = Center(first, second);
                    output.Add(new PinchEvent(_pinchCenter, 0, modifiers, TouchPhase.Started));
                }
                break;

            case TouchAction.Move:
                Move(pointers, modifiers, output);
                break;

            case TouchAction.PointerUp:
                if (_gesture == Gesture.Pinching && (actionPointer == _primary || actionPointer == _secondary))
                {
                    output.Add(new PinchEvent(_pinchCenter, 0, modifiers, TouchPhase.Ended));
                    _gesture = Gesture.Ignoring;
                }
                else if (actionPointer == _primary && _gesture is Gesture.Pressed or Gesture.Scrolling or Gesture.Pending)
                {
                    TryFind(pointers, _primary, out Point<Pixels> lifted);
                    End(lifted, time, modifiers, output, cancelled: false);
                    _gesture = Gesture.Ignoring;
                }
                break;

            case TouchAction.Up:
            case TouchAction.Cancel:
                Point<Pixels> position = TryFind(pointers, _primary, out Point<Pixels> up) ? up : _last;
                End(position, time, modifiers, output, cancelled: action == TouchAction.Cancel);
                output.Add(new MouseExitEvent(position, null, modifiers));
                Reset();
                break;
        }
    }

    /// <summary>Turns a finger held still past <see cref="LongPressDeadline"/> into a press. True if it did.</summary>
    public bool Tick(TimeSpan now, Modifiers modifiers, List<PlatformInput> output)
    {
        if (_gesture != Gesture.Pending || now < _downTime + Settings.LongPressTimeout)
        {
            return false;
        }
        _gesture = Gesture.Pressed;
        output.Add(new MouseDownEvent(MouseButton.Left, _start, modifiers));
        return true;
    }

    private void Move(ReadOnlySpan<TouchPointer> pointers, Modifiers modifiers, List<PlatformInput> output)
    {
        switch (_gesture)
        {
            case Gesture.Pending:
                if (TryFind(pointers, _primary, out Point<Pixels> pending) && Distance(pending, _start) > Settings.TouchSlop.Value)
                {
                    // The content follows the finger from where it grabbed it.
                    _gesture = Gesture.Scrolling;
                    output.Add(new ScrollWheelEvent(_start, ScrollDelta.FromPixels(pending - _start), modifiers, TouchPhase.Started));
                    _last = pending;
                }
                break;
            case Gesture.Pressed:
                if (TryFind(pointers, _primary, out Point<Pixels> dragged) && dragged != _last)
                {
                    _last = dragged;
                    output.Add(new MouseMoveEvent(dragged, MouseButton.Left, modifiers));
                }
                break;
            case Gesture.Scrolling:
                if (TryFind(pointers, _primary, out Point<Pixels> scrolled) && scrolled != _last)
                {
                    output.Add(new ScrollWheelEvent(scrolled, ScrollDelta.FromPixels(scrolled - _last), modifiers, TouchPhase.Moved));
                    _last = scrolled;
                }
                break;
            case Gesture.Pinching:
                if (TryFind(pointers, _primary, out Point<Pixels> a) && TryFind(pointers, _secondary, out Point<Pixels> b))
                {
                    float distance = Distance(a, b);
                    _pinchCenter = Center(a, b);
                    if (_pinchDistance > 0 && distance > 0 && distance != _pinchDistance)
                    {
                        output.Add(new PinchEvent(_pinchCenter, (distance / _pinchDistance) - 1, modifiers, TouchPhase.Moved));
                    }
                    _pinchDistance = distance;
                }
                break;
            case Gesture.Idle:
            case Gesture.Ignoring:
                break;
        }
    }

    private void End(Point<Pixels> position, TimeSpan time, Modifiers modifiers, List<PlatformInput> output, bool cancelled)
    {
        switch (_gesture)
        {
            case Gesture.Pending when !cancelled:
                int clicks = _lastTapTime is { } lastTap && time - lastTap <= Settings.DoubleTapTimeout && Distance(_start, _lastTapPosition) <= Settings.DoubleTapSlop.Value
                    ? _lastTapCount + 1
                    : 1;
                output.Add(new MouseDownEvent(MouseButton.Left, _start, modifiers, clicks));
                output.Add(new MouseUpEvent(MouseButton.Left, _start, modifiers, clicks));
                (_lastTapTime, _lastTapPosition, _lastTapCount) = (time, _start, clicks);
                break;
            case Gesture.Pressed:
                // A cancelled press still releases the button, or GPUI would keep dragging.
                output.Add(new MouseUpEvent(MouseButton.Left, position, modifiers));
                break;
            case Gesture.Scrolling:
                if (position != _last && !cancelled)
                {
                    output.Add(new ScrollWheelEvent(position, ScrollDelta.FromPixels(position - _last), modifiers, TouchPhase.Moved));
                }
                output.Add(new ScrollWheelEvent(position, ScrollDelta.FromPixels(default), modifiers, TouchPhase.Ended));
                break;
            case Gesture.Pinching:
                output.Add(new PinchEvent(_pinchCenter, 0, modifiers, TouchPhase.Ended));
                break;
            case Gesture.Pending:
            case Gesture.Idle:
            case Gesture.Ignoring:
                break;
        }
        _last = position;
    }

    private void Reset()
    {
        _gesture = Gesture.Idle;
        _primary = _secondary = -1;
        _pinchDistance = 0;
    }

    private static bool TryFind(ReadOnlySpan<TouchPointer> pointers, int id, out Point<Pixels> position)
    {
        foreach (TouchPointer pointer in pointers)
        {
            if (pointer.Id == id)
            {
                position = pointer.Position;
                return true;
            }
        }
        position = default;
        return false;
    }

    private static float Distance(Point<Pixels> a, Point<Pixels> b)
    {
        float dx = a.X.Value - b.X.Value;
        float dy = a.Y.Value - b.Y.Value;
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    private static Point<Pixels> Center(Point<Pixels> a, Point<Pixels> b) =>
        new((a.X.Value + b.X.Value) / 2, (a.Y.Value + b.Y.Value) / 2);
}
