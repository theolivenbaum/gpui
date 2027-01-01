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
/// An older sample a <c>MotionEvent</c> batched with a move (<c>getHistoricalX</c>/<c>Y</c>), of its only finger, in
/// physical pixels, with how long ago it was sampled.
/// </summary>
public readonly record struct TouchHistorySample(Point<Pixels> Position, TimeSpan Age);

/// <summary>
/// Turns touch-screen <c>MotionEvent</c>s into GPUI's raw <see cref="TouchEvent"/>s, which the window's portable gesture
/// recognizer turns into taps, pans with momentum, long presses and touch drags. Android reuses pointer ids, GPUI's
/// <see cref="TouchId"/>s must not be reused, so each touch gets a fresh one. GPUI recognizes one touch at a time and no
/// pinches, so Android recognizes pinches itself (<see cref="AndroidGestures.NativeRecognizers"/>): a second finger
/// cancels the first finger's touch (unwinding whatever it began) and the two fingers pinch until they lift.
/// </summary>
public sealed class TouchEventMapper
{
    private ulong _lastId;
    private int _primary = -1;
    private TouchId _primaryId;
    private Point<Pixels> _start;
    private float _travel;
    private bool _pinching;
    private int _pinchA = -1;
    private int _pinchB = -1;
    private float _pinchDistance;
    private Point<Pixels> _pinchCenter;

    /// <summary>The slop within which a touch that ends is a tap (<see cref="LastTouchWasTap"/>).</summary>
    public Pixels TapSlop { get; set; } = new(8);

    /// <summary>Whether the last touch that ended stayed within <see cref="TapSlop"/> without pinching: a tap.</summary>
    public bool LastTouchWasTap { get; private set; }

    /// <summary>Whether a finger is down.</summary>
    public bool IsActive => _primary >= 0 || _pinching;

    /// <summary>
    /// Translates one sample. <paramref name="actionPointer"/> is the finger that went down or up (for the pointer
    /// actions); <paramref name="pointers"/> are every finger's position. <paramref name="timestamp"/> is when it was
    /// sampled on the dispatcher's clock.
    /// </summary>
    public void Handle(TouchAction action, int actionPointer, ReadOnlySpan<TouchPointer> pointers, TimeSpan? timestamp, Modifiers modifiers, List<PlatformInput> output)
    {
        switch (action)
        {
            case TouchAction.Down:
                Reset();
                if (TryFind(pointers, actionPointer, out Point<Pixels> down))
                {
                    _primary = actionPointer;
                    _primaryId = new TouchId(++_lastId);
                    _start = down;
                    _travel = 0;
                    output.Add(new TouchEvent(_primaryId, TouchPhase.Started, down, Timestamp: timestamp));
                }
                break;

            case TouchAction.PointerDown:
                if (!_pinching && _primary >= 0 && TryFind(pointers, _primary, out Point<Pixels> first) && TryFind(pointers, actionPointer, out Point<Pixels> second))
                {
                    output.Add(new TouchEvent(_primaryId, TouchPhase.Cancelled, first, Timestamp: timestamp));
                    (_pinching, _pinchA, _pinchB) = (true, _primary, actionPointer);
                    _primary = -1;
                    _pinchDistance = Distance(first, second);
                    _pinchCenter = Center(first, second);
                    output.Add(new PinchEvent(_pinchCenter, 0, modifiers, TouchPhase.Started));
                }
                break;

            case TouchAction.Move:
                if (_pinching)
                {
                    if (TryFind(pointers, _pinchA, out Point<Pixels> a) && TryFind(pointers, _pinchB, out Point<Pixels> b))
                    {
                        float distance = Distance(a, b);
                        _pinchCenter = Center(a, b);
                        if (_pinchDistance > 0 && distance > 0 && distance != _pinchDistance)
                        {
                            output.Add(new PinchEvent(_pinchCenter, (distance / _pinchDistance) - 1, modifiers, TouchPhase.Moved));
                        }
                        _pinchDistance = distance;
                    }
                }
                else if (_primary >= 0 && TryFind(pointers, _primary, out Point<Pixels> moved))
                {
                    _travel = MathF.Max(_travel, Distance(moved, _start));
                    output.Add(new TouchEvent(_primaryId, TouchPhase.Moved, moved, Timestamp: timestamp));
                }
                break;

            case TouchAction.PointerUp:
                if (_pinching && (actionPointer == _pinchA || actionPointer == _pinchB))
                {
                    EndPinch(modifiers, output);
                }
                else if (actionPointer == _primary && TryFind(pointers, _primary, out Point<Pixels> lifted))
                {
                    End(TouchPhase.Ended, lifted, timestamp, output);
                }
                break;

            case TouchAction.Up:
            case TouchAction.Cancel:
                bool cancelled = action == TouchAction.Cancel;
                if (_pinching)
                {
                    EndPinch(modifiers, output);
                    LastTouchWasTap = false;
                }
                else if (_primary >= 0)
                {
                    Point<Pixels> position = TryFind(pointers, _primary, out Point<Pixels> up) ? up : _start;
                    End(cancelled ? TouchPhase.Cancelled : TouchPhase.Ended, position, timestamp, output);
                }
                Reset();
                break;
        }
    }

    private void End(TouchPhase phase, Point<Pixels> position, TimeSpan? timestamp, List<PlatformInput> output)
    {
        _travel = MathF.Max(_travel, Distance(position, _start));
        output.Add(new TouchEvent(_primaryId, phase, position, Timestamp: timestamp));
        LastTouchWasTap = phase == TouchPhase.Ended && _travel <= TapSlop.Value;
        _primary = -1;
    }

    private void EndPinch(Modifiers modifiers, List<PlatformInput> output)
    {
        output.Add(new PinchEvent(_pinchCenter, 0, modifiers, TouchPhase.Ended));
        _pinching = false;
        _pinchA = _pinchB = -1;
    }

    private void Reset()
    {
        if (_pinching)
        {
            _pinching = false;
        }
        _primary = _pinchA = _pinchB = -1;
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

/// <summary>
/// Android's gesture feel for GPUI's portable recognizers (Rust's <c>PlatformGestures</c>): the device's
/// <c>ViewConfiguration</c> thresholds and Android's fling deceleration (<see cref="ScrollPhysics.Android"/>, as
/// <c>OverScroller</c>). Pinches are recognized natively (<see cref="TouchEventMapper"/>).
/// </summary>
public sealed class AndroidGestures(GestureTuning tuning) : IPlatformGestures
{
    /// <summary>Android's defaults: 8dp slop, 300 ms and 100dp between taps, 400 ms long press, 50dp/s fling.</summary>
    public static GestureTuning DefaultTuning { get; } = new(
        new Pixels(8), TimeSpan.FromMilliseconds(300), new Pixels(100), TimeSpan.FromMilliseconds(400), ScrollPhysics.Android, 50f);

    public GestureTuning Tuning { get; } = tuning;

    public GestureKinds NativeRecognizers => GestureKinds.Pinch;
}
