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
/// Turns touch-screen <c>MotionEvent</c>s into GPUI's raw <see cref="TouchEvent"/>s, one touch per finger, which the
/// window's portable gesture recognizer turns into taps, pans with momentum, long presses, touch drags and (with
/// <see cref="Window.TouchPinchEnabled"/>, on by default here: <see cref="AndroidGestures.TouchPinchEnabledByDefault"/>)
/// two-finger pinches. Android reuses pointer ids, GPUI's <see cref="TouchId"/>s must not be reused, so each finger gets
/// a fresh one.
/// </summary>
public sealed class TouchEventMapper
{
    private const int MaxFingers = 10;

    private ulong _lastId;
    private readonly (int Pointer, TouchId Id)[] _fingers = new (int, TouchId)[MaxFingers];
    private int _count;
    private int _first = -1;
    private Point<Pixels> _start;
    private float _travel;
    private bool _multiFinger;

    /// <summary>The slop within which a touch that ends is a tap (<see cref="LastTouchWasTap"/>).</summary>
    public Pixels TapSlop { get; set; } = new(8);

    /// <summary>Whether the last touch that ended was one finger that stayed within <see cref="TapSlop"/>: a tap.</summary>
    public bool LastTouchWasTap { get; private set; }

    /// <summary>Whether a finger is down.</summary>
    public bool IsActive => _count > 0;

    /// <summary>
    /// Translates one sample. <paramref name="actionPointer"/> is the finger that went down or up (for the pointer
    /// actions); <paramref name="pointers"/> are every finger's position. <paramref name="timestamp"/> is when it was
    /// sampled on the dispatcher's clock. Touches carry no modifiers (<paramref name="modifiers"/> is unused): the window
    /// gives recognized gestures the keyboard's.
    /// </summary>
    public void Handle(TouchAction action, int actionPointer, ReadOnlySpan<TouchPointer> pointers, TimeSpan? timestamp, Modifiers modifiers, List<PlatformInput> output)
    {
        switch (action)
        {
            case TouchAction.Down:
                // A new gesture: forget fingers from one whose end never came.
                _count = 0;
                _multiFinger = false;
                _first = actionPointer;
                _travel = 0;
                if (TryFind(pointers, actionPointer, out Point<Pixels> down))
                {
                    _start = down;
                    Start(actionPointer, down, timestamp, output);
                }
                break;

            case TouchAction.PointerDown:
                _multiFinger = true;
                if (TryFind(pointers, actionPointer, out Point<Pixels> added))
                {
                    Start(actionPointer, added, timestamp, output);
                }
                break;

            case TouchAction.Move:
                for (int i = 0; i < _count; i++)
                {
                    if (TryFind(pointers, _fingers[i].Pointer, out Point<Pixels> moved))
                    {
                        if (_fingers[i].Pointer == _first)
                        {
                            _travel = MathF.Max(_travel, Distance(moved, _start));
                        }
                        output.Add(new TouchEvent(_fingers[i].Id, TouchPhase.Moved, moved, Timestamp: timestamp));
                    }
                }
                break;

            case TouchAction.PointerUp:
                End(actionPointer, TouchPhase.Ended, pointers, timestamp, output);
                break;

            case TouchAction.Up:
            case TouchAction.Cancel:
                TouchPhase phase = action == TouchAction.Cancel ? TouchPhase.Cancelled : TouchPhase.Ended;
                if (_count > 0 && TryFind(pointers, _first, out Point<Pixels> last))
                {
                    _travel = MathF.Max(_travel, Distance(last, _start));
                }
                bool tracked = _count > 0;
                while (_count > 0)
                {
                    End(_fingers[_count - 1].Pointer, phase, pointers, timestamp, output);
                }
                LastTouchWasTap = tracked && phase == TouchPhase.Ended && !_multiFinger && _travel <= TapSlop.Value;
                _first = -1;
                break;
        }
    }

    private void Start(int pointer, Point<Pixels> position, TimeSpan? timestamp, List<PlatformInput> output)
    {
        if (_count == MaxFingers)
        {
            return;
        }
        var id = new TouchId(++_lastId);
        _fingers[_count++] = (pointer, id);
        output.Add(new TouchEvent(id, TouchPhase.Started, position, Timestamp: timestamp));
    }

    private void End(int pointer, TouchPhase phase, ReadOnlySpan<TouchPointer> pointers, TimeSpan? timestamp, List<PlatformInput> output)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_fingers[i].Pointer != pointer)
            {
                continue;
            }
            Point<Pixels> position = TryFind(pointers, pointer, out Point<Pixels> found) ? found : _start;
            output.Add(new TouchEvent(_fingers[i].Id, phase, position, Timestamp: timestamp));
            _fingers[i] = _fingers[--_count];
            return;
        }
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
}

/// <summary>
/// Android's gesture feel for GPUI's portable recognizers (Rust's <c>PlatformGestures</c>): the device's
/// <c>ViewConfiguration</c> thresholds and Android's fling deceleration (<see cref="ScrollPhysics.Android"/>, as
/// <c>OverScroller</c>). Two-finger pinches come from GPUI's portable recognizer, on by default here (port-only: Rust has
/// no Android backend, and this keeps the pinch Android had when it recognized pinches itself).
/// </summary>
public sealed class AndroidGestures(GestureTuning tuning) : IPlatformGestures
{
    /// <summary>Android's defaults: 8dp slop, 300 ms and 100dp between taps, 400 ms long press, 50dp/s fling.</summary>
    public static GestureTuning DefaultTuning { get; } = new(
        new Pixels(8), TimeSpan.FromMilliseconds(300), new Pixels(100), TimeSpan.FromMilliseconds(400), ScrollPhysics.Android, 50f);

    public GestureTuning Tuning { get; } = tuning;

    public bool TouchPinchEnabledByDefault => true;
}
