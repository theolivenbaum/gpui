namespace Gpui;

/// <summary>
/// Identifies one touch (finger or stylus contact) for its lifetime, from <see cref="TouchPhase.Started"/> through
/// <see cref="TouchPhase.Ended"/> or <see cref="TouchPhase.Cancelled"/> (Rust's <c>TouchId</c>). Opaque and assigned by
/// the platform; a platform window must not reuse one for a later touch.
/// </summary>
public readonly record struct TouchId(ulong Value);

/// <summary>
/// A raw touch from the platform (Rust's <c>TouchEvent</c>). GPUI's portable recognizer
/// (<see cref="TouchGestureRecognizer"/>) turns touches into taps (synthesized mouse presses and releases, so click
/// listeners and text selection work), pans (<see cref="ScrollWheelEvent"/>s with <see cref="ScrollSource.Touch"/>,
/// with momentum after a fling), long presses (<see cref="LongPressEvent"/>) and touch drags
/// (<see cref="TouchDragEvent"/>).
/// </summary>
/// <param name="Id">Which touch this event belongs to.</param>
/// <param name="Phase">The phase of the touch.</param>
/// <param name="Position">The position of the touch in window coordinates.</param>
/// <param name="PredictedPosition">
/// Where the platform predicts the touch will be about one frame from now, for a <see cref="TouchPhase.Moved"/> event.
/// Best-effort latency compensation: it may move a recognized pan further within a frame, never hit testing, gesture
/// classification or velocity estimation (<see cref="Window.TouchPredictionEnabled"/> turns it off).
/// </param>
/// <param name="Force">Normalized touch force in 0..1, if the hardware reports it.</param>
/// <param name="Timestamp">
/// When the hardware sampled the contact, on the dispatcher's clock (<see cref="Gpui.Scheduler.IDispatcher.Now"/>);
/// null means the moment the event is dispatched. Release velocity is estimated from these times. A platform whose clock
/// differs converts by age: the sample's age on the platform clock, taken off the dispatcher's now. Set it on every
/// event of a touch or on none.
/// </param>
public sealed record TouchEvent(
    TouchId Id,
    TouchPhase Phase,
    Point<Pixels> Position,
    Point<Pixels>? PredictedPosition = null,
    float? Force = null,
    TimeSpan? Timestamp = null) : PlatformInput;

/// <summary>
/// A direct touch drag an element claimed before the touch became a tap, long press or pan (Rust's
/// <c>TouchDragEvent</c>). Every phase is hit-tested at <see cref="StartPosition"/>; a listener claims the drag by calling
/// <see cref="Window.PreventDefault"/> on the <see cref="TouchPhase.Started"/> event.
/// </summary>
/// <param name="Phase">The phase of the drag.</param>
/// <param name="StartPosition">Where the touch started.</param>
/// <param name="TouchPosition">The touch's current position (Rust's <c>position</c>).</param>
public sealed record TouchDragEvent(TouchPhase Phase, Point<Pixels> StartPosition, Point<Pixels> TouchPosition)
    : MouseEvent(StartPosition, Modifiers.None);

/// <summary>
/// A long press recognized from a touch (Rust's <c>LongPressEvent</c>). The started event is hit-tested where the touch
/// started and the later ones where it is; a listener claims the press by calling <see cref="Window.PreventDefault"/> on
/// the <see cref="TouchPhase.Started"/> event (and may <see cref="Window.CaptureLongPress"/>).
/// </summary>
/// <param name="Phase">The phase of the long press.</param>
/// <param name="StartPosition">Where the touch started.</param>
/// <param name="TouchPosition">The touch's current position (Rust's <c>position</c>).</param>
public sealed record LongPressEvent(TouchPhase Phase, Point<Pixels> StartPosition, Point<Pixels> TouchPosition)
    : MouseEvent(Phase == TouchPhase.Started ? StartPosition : TouchPosition, Modifiers.None);

/// <summary>The phase of a <see cref="BackGestureEvent"/> (Rust's <c>BackGesturePhase</c>).</summary>
public enum BackGesturePhase : byte
{
    /// <summary>The gesture began. Claiming it here routes the remaining phases to the same element.</summary>
    Started,
    /// <summary>The gesture moved; <see cref="BackGestureEvent.Progress"/> changed.</summary>
    Progressed,
    /// <summary>The gesture ended and the platform decided to go back.</summary>
    Committed,
    /// <summary>The gesture ended without going back.</summary>
    Cancelled,
}

/// <summary>
/// A back-navigation gesture, such as iOS's swipe from the leading screen edge (Rust's <c>BackGestureEvent</c>).
/// Elements receive it through <see cref="Div.OnBackGesture"/>: the innermost element under
/// <see cref="StartPosition"/> claims the whole gesture when it starts, and the platform cancels the gesture if none
/// does. Every phase is delivered at the start position.
/// </summary>
/// <param name="Phase">The phase of the gesture.</param>
/// <param name="StartPosition">Where the gesture started.</param>
/// <param name="Progress">How far the gesture has travelled toward going back, from 0 to 1.</param>
public sealed record BackGestureEvent(BackGesturePhase Phase, Point<Pixels> StartPosition, float Progress)
    : MouseEvent(StartPosition, Modifiers.None);

/// <summary>
/// Port-only: which of a platform's extra touch samples reach GPUI as <see cref="TouchEvent"/>s
/// (<see cref="Window.TouchSampleReplay"/>). Rust delivers only each touch's newest sample, so by default nothing more.
/// </summary>
[Flags]
public enum TouchSampleReplay : byte
{
    /// <summary>Only each touch's newest sample, as in Rust.</summary>
    None = 0,
    /// <summary>
    /// Every sample the hardware took since the last event (UIKit's <c>coalescedTouchesForTouch:</c>), in order, each as
    /// a <see cref="TouchPhase.Moved"/> event with its own time, before the newest: finer pans and fling velocities.
    /// </summary>
    Coalesced = 1 << 0,
    /// <summary>
    /// Where the platform predicts a moving touch is going (UIKit's <c>predictedTouchesForTouch:</c>), as the newest
    /// sample's <see cref="TouchEvent.PredictedPosition"/>; pans use it while <see cref="Window.TouchPredictionEnabled"/>.
    /// </summary>
    Predicted = 1 << 1,
    /// <summary>Both.</summary>
    All = Coalesced | Predicted,
}

/// <summary>Port-only: what stays hovered after a touch (<see cref="Window.TouchHover"/>).</summary>
public enum TouchHover : byte
{
    /// <summary>
    /// Rust GPUI's behaviour: a tap leaves GPUI's synthesized pointer where it landed, so whatever is under it is hovered,
    /// including content that scrolls or appears there later, until the pointer moves again.
    /// </summary>
    FollowsPointer,
    /// <summary>
    /// Chromium's on a phone: only the elements a tap (or long press, or claimed touch drag) landed on stay hovered,
    /// wherever they move, until the next touch begins; elements are told apart by their element ids (those without one
    /// follow the pointer as with <see cref="FollowsPointer"/>). Mouse input brings back <see cref="FollowsPointer"/>'s
    /// behaviour until the next touch.
    /// </summary>
    TappedElements,
}
