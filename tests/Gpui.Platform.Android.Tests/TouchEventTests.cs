using Gpui.Platform.Android.Input;

namespace Gpui.Platform.Android.Tests;

public sealed class TouchTranslatorTests
{
    private static readonly TouchSettings Settings = new();
    private readonly TouchTranslator _touch = new(Settings);
    private readonly List<PlatformInput> _events = [];

    private static TouchPointer P(int id, float x, float y) => new(id, new Point<Pixels>(x, y));

    private void Send(TouchAction action, int pointer, double ms, params TouchPointer[] pointers) =>
        _touch.Handle(action, pointer, pointers, TimeSpan.FromMilliseconds(ms), Modifiers.None, _events);

    [Fact]
    public void TapIsALeftClickAtTheTouchPointFollowedByAnExit()
    {
        Send(TouchAction.Down, 0, 0, P(0, 10, 20));
        Send(TouchAction.Move, 0, 10, P(0, 12, 21)); // within the slop
        Send(TouchAction.Up, 0, 50, P(0, 12, 21));

        Assert.Collection(_events,
            e => Assert.Equal(new MouseMoveEvent(new(10, 20), null, Modifiers.None), e),
            e => Assert.Equal(new MouseDownEvent(MouseButton.Left, new(10, 20), Modifiers.None, 1), e),
            e => Assert.Equal(new MouseUpEvent(MouseButton.Left, new(10, 20), Modifiers.None, 1), e),
            e => Assert.IsType<MouseExitEvent>(e));
        Assert.False(_touch.IsActive);
    }

    [Fact]
    public void QuickSecondTapNearbyIsADoubleClick()
    {
        Send(TouchAction.Down, 0, 0, P(0, 10, 20));
        Send(TouchAction.Up, 0, 50, P(0, 10, 20));
        Send(TouchAction.Down, 0, 200, P(0, 30, 25));
        Send(TouchAction.Up, 0, 250, P(0, 30, 25));
        Send(TouchAction.Down, 0, 2000, P(0, 30, 25));
        Send(TouchAction.Up, 0, 2050, P(0, 30, 25));

        int[] clicks = [.. _events.OfType<MouseDownEvent>().Select(e => e.ClickCount)];
        Assert.Equal([1, 2, 1], clicks);
    }

    [Fact]
    public void DragPastTheSlopScrollsWithTheFinger()
    {
        Send(TouchAction.Down, 0, 0, P(0, 100, 300));
        Send(TouchAction.Move, 0, 16, P(0, 100, 290)); // 10 > slop 8
        Send(TouchAction.Move, 0, 32, P(0, 100, 250));
        Send(TouchAction.Up, 0, 48, P(0, 100, 240));

        ScrollWheelEvent[] scrolls = [.. _events.OfType<ScrollWheelEvent>()];
        Assert.Equal([TouchPhase.Started, TouchPhase.Moved, TouchPhase.Moved, TouchPhase.Ended], scrolls.Select(s => s.TouchPhase));
        // Content follows the finger from where it grabbed it: deltas sum to the travel.
        Assert.Equal(-60f, scrolls.Sum(s => s.Delta.Y));
        Assert.All(scrolls, s => Assert.Equal(ScrollDeltaKind.Pixels, s.Delta.Kind));
        Assert.DoesNotContain(_events, e => e is MouseDownEvent or MouseUpEvent);
    }

    [Fact]
    public void LongPressPressesTheButtonAndMovesDrag()
    {
        Send(TouchAction.Down, 0, 0, P(0, 50, 50));
        Assert.Equal(TimeSpan.FromMilliseconds(400), _touch.LongPressDeadline);
        Assert.False(_touch.Tick(TimeSpan.FromMilliseconds(399), Modifiers.None, _events));
        Assert.True(_touch.Tick(TimeSpan.FromMilliseconds(400), Modifiers.None, _events));
        Assert.Null(_touch.LongPressDeadline);
        Send(TouchAction.Move, 0, 500, P(0, 80, 50));
        Send(TouchAction.Up, 0, 600, P(0, 90, 50));

        Assert.Collection(_events,
            e => Assert.IsType<MouseMoveEvent>(e),
            e => Assert.Equal(new MouseDownEvent(MouseButton.Left, new(50, 50), Modifiers.None, 1), e),
            e => Assert.Equal(new MouseMoveEvent(new(80, 50), MouseButton.Left, Modifiers.None), e),
            e => Assert.Equal(new MouseUpEvent(MouseButton.Left, new(90, 50), Modifiers.None, 1), e),
            e => Assert.IsType<MouseExitEvent>(e));
    }

    [Fact]
    public void ScrollingFingerNeverBecomesALongPress()
    {
        Send(TouchAction.Down, 0, 0, P(0, 50, 50));
        Send(TouchAction.Move, 0, 100, P(0, 50, 80));
        Assert.Null(_touch.LongPressDeadline);
        Assert.False(_touch.Tick(TimeSpan.FromSeconds(5), Modifiers.None, _events));
    }

    [Fact]
    public void TwoFingersPinch()
    {
        Send(TouchAction.Down, 0, 0, P(0, 100, 100));
        Send(TouchAction.PointerDown, 1, 10, P(0, 100, 100), P(1, 200, 100));
        Send(TouchAction.Move, 0, 20, P(0, 50, 100), P(1, 250, 100)); // 100 -> 200 apart
        Send(TouchAction.PointerUp, 1, 30, P(0, 50, 100), P(1, 250, 100));
        Send(TouchAction.Move, 0, 40, P(0, 10, 100)); // ignored until every finger is up
        Send(TouchAction.Up, 0, 50, P(0, 10, 100));

        PinchEvent[] pinches = [.. _events.OfType<PinchEvent>()];
        Assert.Equal([TouchPhase.Started, TouchPhase.Moved, TouchPhase.Ended], pinches.Select(p => p.Phase));
        Assert.Equal(1f, pinches[1].Delta, 3);
        Assert.Equal(new Point<Pixels>(150, 100), pinches[1].Position);
        Assert.DoesNotContain(_events, e => e is MouseDownEvent or ScrollWheelEvent);
    }

    [Fact]
    public void SecondFingerEndsAScrollBeforePinching()
    {
        Send(TouchAction.Down, 0, 0, P(0, 100, 100));
        Send(TouchAction.Move, 0, 10, P(0, 100, 130));
        Send(TouchAction.PointerDown, 1, 20, P(0, 100, 130), P(1, 200, 130));

        Assert.Equal(TouchPhase.Ended, _events.OfType<ScrollWheelEvent>().Last().TouchPhase);
        Assert.IsType<PinchEvent>(_events[^1]);
    }

    [Fact]
    public void CancelledTouchDoesNotClickButReleasesAPress()
    {
        Send(TouchAction.Down, 0, 0, P(0, 10, 10));
        Send(TouchAction.Cancel, 0, 20, P(0, 10, 10));
        Assert.DoesNotContain(_events, e => e is MouseDownEvent or MouseUpEvent);

        _events.Clear();
        Send(TouchAction.Down, 0, 1000, P(0, 10, 10));
        _touch.Tick(TimeSpan.FromMilliseconds(1400), Modifiers.None, _events);
        Send(TouchAction.Cancel, 0, 1500, P(0, 10, 10));
        Assert.Single(_events.OfType<MouseDownEvent>());
        Assert.Single(_events.OfType<MouseUpEvent>());
    }
}

public sealed class MouseTranslatorTests
{
    private readonly MouseTranslator _mouse = new(new TouchSettings());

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
