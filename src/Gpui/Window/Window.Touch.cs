namespace Gpui;

// Touch input (Rust's dispatch_touch_event and friends): raw touches go through the portable gesture recognizer, whose
// taps, pans, long presses and touch drags are dispatched through the ordinary mouse-event path.
public sealed partial class Window
{
    private TouchGestureRecognizer? _touchGestures;
    private readonly List<RecognizedTouchGesture> _recognizedGestures = [];
    private int _longPressTimerGeneration;
    private bool _momentumTickScheduled;
    private EntityId? _longPressCapture;

    private TouchGestureRecognizer TouchGestures =>
        _touchGestures ??= new TouchGestureRecognizer(_app.PlatformCore.Gestures?.Tuning ?? GestureTuning.Default);

    private TimeSpan GestureClock => _app.PlatformCore.Dispatcher.Now;

    /// <summary>
    /// Whether recognized touch pans may use the platform's predicted touch positions
    /// (<see cref="TouchEvent.PredictedPosition"/>) to hide input latency (Rust's <c>touch_prediction_enabled</c>).
    /// Defaults to true; when false, pans track only raw touch positions.
    /// </summary>
    public bool TouchPredictionEnabled { get; set; } = true;

    private readonly HashSet<GlobalElementId> _touchHoverKeys = [];
    // Whether a touch began since the last mouse input under TouchHover.TappedElements: hover then follows _touchHoverKeys.
    private bool _touchHoverFrozen;

    /// <summary>
    /// Port-only: what stays hovered after a touch. <see cref="Gpui.TouchHover.FollowsPointer"/> (the default) is Rust's
    /// behaviour: a tap moves GPUI's pointer there and leaves it, so whatever ends up under it is hovered, including a
    /// row that scrolls or appears there later. <see cref="Gpui.TouchHover.TappedElements"/> is Chromium's on a phone:
    /// when a touch begins nothing stays hovered; a tap (or a long press, or a claimed touch drag) hovers the elements it
    /// landed on, wherever they move, until the next touch begins or the mouse is used.
    /// </summary>
    public TouchHover TouchHover
    {
        get => _touchHover;
        set
        {
            if (_touchHover != value)
            {
                _touchHover = value;
                _touchHoverFrozen = false;
                _touchHoverKeys.Clear();
                Refresh();
            }
        }
    }

    private TouchHover _touchHover;

    /// <summary>The elements that alone may be hovered under <see cref="TouchHover"/>'s tapped-elements mode, or null.</summary>
    private HashSet<GlobalElementId>? TouchHoveredElements =>
        _touchHover == TouchHover.TappedElements && _touchHoverFrozen && LastInputWasTouch ? _touchHoverKeys : null;

    /// <summary>A touch began (tapped-elements mode): nothing stays hovered until it taps.</summary>
    private void ClearTouchHover()
    {
        if (_touchHover != TouchHover.TappedElements)
        {
            return;
        }
        _touchHoverFrozen = true;
        _touchHoverKeys.Clear();
        RefreshTouchHover();
    }

    /// <summary>
    /// A tap, or a long press or touch drag being offered, at <paramref name="position"/> (tapped-elements mode): what it
    /// landed on is hovered, so listeners that check hover see it; an offer nobody claims clears it again.
    /// </summary>
    private void HoverTouchedElements(Point<Pixels> position)
    {
        if (_touchHover != TouchHover.TappedElements)
        {
            return;
        }
        _touchHoverFrozen = true;
        _touchHoverKeys.Clear();
        _renderedFrame.CollectHoveredKeys(position, _touchHoverKeys);
        RefreshTouchHover();
    }

    /// <summary>Recomputes hover on the presented frame, redrawing the views whose hover changed (as a mouse move does).</summary>
    private void RefreshTouchHover()
    {
        _previousHitTest.CopyFrom(_renderedFrame.HitTest);
        _renderedFrame.ComputeHitTest(MousePosition, TouchHoveredElements);
        if (!_previousHitTest.SameAs(_renderedFrame.HitTest))
        {
            MarkHoverChangedViews(_previousHitTest, _renderedFrame.HitTest);
            Invalidate();
        }
    }

    private TouchSampleReplay _touchSampleReplay;

    /// <summary>
    /// Port-only: which extra touch samples the platform delivers: <see cref="TouchSampleReplay.Coalesced"/> replays the
    /// samples the hardware took between events, <see cref="TouchSampleReplay.Predicted"/> sets
    /// <see cref="TouchEvent.PredictedPosition"/> (used while <see cref="TouchPredictionEnabled"/>). Defaults to
    /// <see cref="TouchSampleReplay.None"/>: Rust's iOS backend delivers each touch's newest sample only. iOS implements
    /// both; other platforms ignore it.
    /// </summary>
    public TouchSampleReplay TouchSampleReplay
    {
        get => _touchSampleReplay;
        set
        {
            if (_touchSampleReplay != value)
            {
                _touchSampleReplay = value;
                PlatformWindow.SetTouchSampleReplay(value);
            }
        }
    }

    private bool? _touchPinchEnabled;

    /// <summary>
    /// Port-only (Rust's recognizer has no pinch and ignores other fingers): whether a second finger that lands while a
    /// touch is still unclaimed (not yet a tap, or panning) cancels what that touch began and pinches with it, dispatched
    /// as <see cref="PinchEvent"/>s at the fingers' midpoint (<see cref="Div.OnPinch"/>). Defaults to the platform's
    /// <see cref="IPlatformGestures.TouchPinchEnabledByDefault"/>: off, as in Rust, except on Android. Ignored where the
    /// platform recognizes pinches natively (<see cref="IPlatformGestures.NativeRecognizers"/>).
    /// </summary>
    public bool TouchPinchEnabled
    {
        get => _touchPinchEnabled ?? _app.PlatformCore.Gestures?.TouchPinchEnabledByDefault ?? false;
        set => _touchPinchEnabled = value;
    }

    /// <summary>Whether the last input event came from a touch screen (Rust's <c>last_input_was_touch</c>).</summary>
    public bool LastInputWasTouch => _lastInputModality == InputModality.Touch;

    /// <summary>
    /// Captures the current long press for <paramref name="entity"/> (Rust's <c>capture_long_press</c>). The capture ends
    /// with the gesture, when it is cancelled, or when another touch begins. A listener must also call
    /// <see cref="PreventDefault"/> on the started event to claim the press.
    /// </summary>
    public void CaptureLongPress<T>(Entity<T> entity) where T : class => _longPressCapture = entity.EntityId;

    /// <summary>Whether <paramref name="entity"/> captured the current long press (Rust's <c>has_long_press_capture</c>).</summary>
    public bool HasLongPressCapture<T>(Entity<T> entity) where T : class => _longPressCapture == entity.EntityId;

    /// <summary>Runs the gesture recognizer over a raw touch and dispatches what it resolves.</summary>
    private void DispatchTouchEvent(TouchEvent touch)
    {
        if (!TouchPredictionEnabled && touch.PredictedPosition is not null)
        {
            touch = touch with { PredictedPosition = null };
        }
        TouchGestureRecognizer gestures = TouchGestures;
        gestures.PinchEnabled = TouchPinchEnabled
            && ((_app.PlatformCore.Gestures?.NativeRecognizers ?? GestureKinds.None) & GestureKinds.Pinch) == GestureKinds.None;
        TimeSpan now = GestureClock;
        if (touch.Phase == TouchPhase.Started)
        {
            ClearTouchHover();
        }
        _recognizedGestures.Clear();
        gestures.HandleEvent(touch, now, _recognizedGestures);
        if (touch.Phase == TouchPhase.Started && gestures.OfferTouchDrag(touch.Id) is { } touchDrag)
        {
            DispatchRecognizedTouchGesture(touchDrag);
        }
        if (touch.Phase == TouchPhase.Started && gestures.PendingLongPress(now) is not null)
        {
            _longPressCapture = null;
        }
        bool tapped = false;
        // Dispatching can't feed the recognizer again (only the platform does), so the list stays ours.
        foreach (RecognizedTouchGesture gesture in _recognizedGestures)
        {
            tapped |= gesture is RecognizedTouchGesture.Tap;
            DispatchRecognizedTouchGesture(gesture);
        }
        _recognizedGestures.Clear();
        if (touch.Phase == TouchPhase.Started)
        {
            ScheduleLongPressTimer();
        }
        else if (gestures.PendingLongPress(GestureClock) is null)
        {
            _longPressTimerGeneration++;
        }
        // The platform's touch-release handler may read the input handler as soon as this returns (to decide whether to
        // show the keyboard inside the user gesture); input handlers are registered while drawing, so draw now to make
        // them reflect a focus change the tap just caused.
        if (tapped && _dirty && !_drawing)
        {
            Draw();
        }
        if (gestures.HasMomentum)
        {
            ScheduleTouchMomentumTick();
        }
    }

    private void DispatchRecognizedTouchGesture(RecognizedTouchGesture gesture)
    {
        switch (gesture)
        {
            case RecognizedTouchGesture.Scroll scroll:
                MousePosition = scroll.Event.Position;
                _app.Propagate();
                DispatchMouseEvent(scroll.Event);
                break;
            case RecognizedTouchGesture.Tap tap:
                MousePosition = tap.Up.Position;
                HoverTouchedElements(tap.Down.Position);
                _app.Propagate();
                DispatchMouseEvent(tap.Down);
                _app.Propagate();
                DispatchMouseEvent(tap.Up);
                break;
            case RecognizedTouchGesture.TouchDrag drag:
            {
                MousePosition = drag.Event.StartPosition;
                if (drag.Event.Phase == TouchPhase.Started)
                {
                    HoverTouchedElements(drag.Event.StartPosition);
                }
                _app.Propagate();
                _defaultPrevented = false;
                bool started = drag.Event.Phase == TouchPhase.Started;
                DispatchMouseEvent(drag.Event);
                if (started)
                {
                    TouchGestures.ResolveTouchDrag(_defaultPrevented);
                    if (!_defaultPrevented)
                    {
                        ClearTouchHover();
                    }
                }
                break;
            }
            case RecognizedTouchGesture.Pinch pinch:
                // As a platform's pinch: hit-tested at the fingers' midpoint, with the keyboard's modifiers.
                MousePosition = pinch.Event.Position;
                _app.Propagate();
                DispatchMouseEvent(pinch.Event with { Modifiers = Modifiers });
                break;
            case RecognizedTouchGesture.LongPress press:
            {
                MousePosition = press.Event.Position;
                if (press.Event.Phase == TouchPhase.Started)
                {
                    HoverTouchedElements(press.Event.StartPosition);
                }
                _app.Propagate();
                _defaultPrevented = false;
                TouchPhase phase = press.Event.Phase;
                DispatchMouseEvent(press.Event);
                if (phase == TouchPhase.Started)
                {
                    bool claimed = _defaultPrevented;
                    TouchGestures.ResolveLongPress(claimed);
                    if (!claimed)
                    {
                        _longPressCapture = null;
                        ClearTouchHover();
                    }
                }
                if (phase is TouchPhase.Ended or TouchPhase.Cancelled)
                {
                    _longPressCapture = null;
                }
                break;
            }
        }
    }

    /// <summary>Starts the timer that offers the pending touch as a long press; a later schedule or cancel supersedes it.</summary>
    private void ScheduleLongPressTimer()
    {
        int generation = ++_longPressTimerGeneration;
        if (TouchGestures.PendingLongPress(GestureClock) is not { } pending)
        {
            return;
        }
        _ = _app.ForegroundExecutorCore.Spawn(async () =>
        {
            await _app.ForegroundExecutorCore.Timer(pending.Remaining);
            if (generation != _longPressTimerGeneration || _disposed)
            {
                return;
            }
            _longPressTimerGeneration++;
            _app.Updating(() =>
            {
                if (TouchGestures.OfferLongPress(pending.Id) is { } longPress)
                {
                    DispatchRecognizedTouchGesture(longPress);
                }
            });
        });
    }

    /// <summary>Advances fling momentum once per frame until it ends.</summary>
    private void ScheduleTouchMomentumTick()
    {
        if (_momentumTickScheduled)
        {
            return;
        }
        _momentumTickScheduled = true;
        OnNextFrame(static (window, _) =>
        {
            window._momentumTickScheduled = false;
            if (window._disposed)
            {
                return;
            }
            if (window.TouchGestures.TickMomentum(window.GestureClock) is { } step)
            {
                window.DispatchRecognizedTouchGesture(step);
            }
            if (window.TouchGestures.HasMomentum)
            {
                window.ScheduleTouchMomentumTick();
            }
        });
    }
}
