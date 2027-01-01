using Gpui.Platform.Android.Input;

namespace Gpui.Platform.Android.Tests;

public sealed class TouchEventMapperTests
{
    private readonly TouchEventMapper _touch = new();
    private readonly List<PlatformInput> _events = [];

    private static TouchPointer P(int id, float x, float y) => new(id, new Point<Pixels>(x, y));

    private void Send(TouchAction action, int pointer, double ms, params TouchPointer[] pointers) =>
        _touch.Handle(action, pointer, pointers, TimeSpan.FromMilliseconds(ms), Modifiers.None, _events);

    [Fact]
    public void FingersBecomeRawTouchesWithFreshIds()
    {
        Send(TouchAction.Down, 0, 0, P(0, 10, 20));
        Send(TouchAction.Move, 0, 10, P(0, 12, 21));
        Send(TouchAction.Up, 0, 50, P(0, 12, 21));
        // Android reuses pointer id 0; GPUI's touch ids are never reused.
        Send(TouchAction.Down, 0, 100, P(0, 30, 30));

        TouchEvent[] touches = [.. _events.Cast<TouchEvent>()];
        Assert.Equal([TouchPhase.Started, TouchPhase.Moved, TouchPhase.Ended, TouchPhase.Started], touches.Select(t => t.Phase));
        Assert.Equal(new Point<Pixels>(12, 21), touches[2].Position);
        Assert.Equal(TimeSpan.FromMilliseconds(10), touches[1].Timestamp);
        Assert.Equal(touches[0].Id, touches[2].Id);
        Assert.NotEqual(touches[0].Id, touches[3].Id);
    }

    [Fact]
    public void ATouchThatStaysWithinTheSlopIsATap()
    {
        Send(TouchAction.Down, 0, 0, P(0, 10, 20));
        Send(TouchAction.Move, 0, 10, P(0, 15, 20));
        Send(TouchAction.Up, 0, 50, P(0, 15, 20));
        Assert.True(_touch.LastTouchWasTap);

        Send(TouchAction.Down, 0, 100, P(0, 10, 20));
        Send(TouchAction.Move, 0, 110, P(0, 10, 60));
        Send(TouchAction.Move, 0, 120, P(0, 10, 20)); // back where it started: still a pan
        Send(TouchAction.Up, 0, 150, P(0, 10, 20));
        Assert.False(_touch.LastTouchWasTap);
    }

    [Fact]
    public void EveryFingerIsARawTouchForTheWindowsRecognizer()
    {
        Send(TouchAction.Down, 0, 0, P(0, 100, 100));
        Send(TouchAction.PointerDown, 1, 10, P(0, 100, 100), P(1, 200, 100));
        Send(TouchAction.Move, 0, 20, P(0, 50, 100), P(1, 250, 100));
        Send(TouchAction.PointerUp, 1, 30, P(0, 50, 100), P(1, 250, 100));
        Send(TouchAction.Move, 0, 40, P(0, 10, 100));
        Send(TouchAction.Up, 0, 50, P(0, 10, 100));

        TouchEvent[] touches = [.. _events.Cast<TouchEvent>()];
        TouchId first = touches[0].Id, second = touches[1].Id;
        Assert.NotEqual(first, second);
        Assert.Equal(
            [(first, TouchPhase.Started), (second, TouchPhase.Started), (first, TouchPhase.Moved), (second, TouchPhase.Moved),
             (second, TouchPhase.Ended), (first, TouchPhase.Moved), (first, TouchPhase.Ended)],
            touches.Select(t => (t.Id, t.Phase)));
        Assert.Equal(new Point<Pixels>(250, 100), touches[3].Position);
        Assert.Equal(new Point<Pixels>(250, 100), touches[4].Position);
        // Two fingers are never a tap.
        Assert.False(_touch.LastTouchWasTap);
        Assert.False(_touch.IsActive);
    }

    [Fact]
    public void TheLastFingerUpEndsEveryTouchStillDown()
    {
        Send(TouchAction.Down, 0, 0, P(0, 10, 10));
        Send(TouchAction.PointerDown, 1, 10, P(0, 10, 10), P(1, 50, 50));
        Send(TouchAction.Cancel, 0, 20, P(0, 10, 10), P(1, 50, 50));
        Assert.Equal([TouchPhase.Cancelled, TouchPhase.Cancelled], _events.Cast<TouchEvent>().Skip(2).Select(t => t.Phase));
        Assert.False(_touch.IsActive);
    }

    [Fact]
    public void SystemCancelCancelsTheTouch()
    {
        Send(TouchAction.Down, 0, 0, P(0, 10, 10));
        Send(TouchAction.Cancel, 0, 20, P(0, 10, 10));
        Assert.Equal(TouchPhase.Cancelled, Assert.IsType<TouchEvent>(_events[^1]).Phase);
        Assert.False(_touch.LastTouchWasTap);
    }
}

public sealed class GestureTuningTests
{
    [Fact]
    public void AndroidUsesItsOwnFlingPhysicsAndGpuisPinch()
    {
        IPlatformGestures gestures = new AndroidGestures(AndroidGestures.DefaultTuning);
        Assert.Same(ScrollPhysics.Android, gestures.Tuning.ScrollPhysics);
        // Pinches come from GPUI's portable recognizer, turned on for Android's windows.
        Assert.Equal(GestureKinds.None, gestures.NativeRecognizers);
        Assert.True(gestures.TouchPinchEnabledByDefault);
    }
}

public sealed class MouseTranslatorTests
{
    private readonly MouseTranslator _mouse = new(AndroidGestures.DefaultTuning);

    private PlatformInput? Send(MouseAction action, AndroidButtons button, AndroidButtons held, double ms, float x = 5, float y = 5, float sx = 0, float sy = 0) =>
        _mouse.Translate(action, button, held, new Point<Pixels>(x, y), sx, sy, TimeSpan.FromMilliseconds(ms), Modifiers.None);

    [Fact]
    public void ButtonsAndClickCounts()
    {
        Assert.Equal(new MouseDownEvent(MouseButton.Left, new(5, 5), Modifiers.None, 1), Send(MouseAction.Press, AndroidButtons.Primary, AndroidButtons.Primary, 0));
        Assert.Equal(new MouseUpEvent(MouseButton.Left, new(5, 5), Modifiers.None, 1), Send(MouseAction.Release, AndroidButtons.Primary, AndroidButtons.None, 50));
        Assert.Equal(2, Assert.IsType<MouseDownEvent>(Send(MouseAction.Press, AndroidButtons.Primary, AndroidButtons.Primary, 100)).ClickCount);
        Assert.Equal(MouseButton.Right, Assert.IsType<MouseDownEvent>(Send(MouseAction.Press, AndroidButtons.Secondary, AndroidButtons.Secondary, 150)).Button);
        Assert.Equal(1, Assert.IsType<MouseDownEvent>(Send(MouseAction.Press, AndroidButtons.Secondary, AndroidButtons.Secondary, 1000)).ClickCount);
    }

    [Fact]
    public void HoverDragAndWheel()
    {
        Assert.Equal(new MouseMoveEvent(new(5, 5), null, Modifiers.None), Send(MouseAction.Hover, 0, 0, 0));
        Assert.Equal(new MouseMoveEvent(new(5, 5), MouseButton.Left, Modifiers.None), Send(MouseAction.Drag, 0, AndroidButtons.Primary, 0));
        // AXIS_VSCROLL > 0 is the wheel turned away from the user, like WM_MOUSEWHEEL's positive delta.
        ScrollWheelEvent wheel = Assert.IsType<ScrollWheelEvent>(Send(MouseAction.Scroll, 0, 0, 0, sx: 1, sy: 2));
        Assert.Equal(ScrollDelta.FromLines(-1, 2), wheel.Delta);
        Assert.Null(Send(MouseAction.Scroll, 0, 0, 0));
        Assert.IsType<MouseExitEvent>(Send(MouseAction.Exit, 0, 0, 0));
    }
}
