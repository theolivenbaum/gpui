namespace Gpui.Platform.iOS;

/// <summary>
/// Conversions from UIKit's events to GPUI's (Rust's <c>events.rs</c>), on plain values so they are tested without
/// UIKit; <see cref="IosWindow"/> reads the values from the touches and recognizers.
/// </summary>
internal static class IosEvents
{
    /// <summary>A release faster than this toward going back, in points per second, commits a back gesture however far it went.</summary>
    public const double BackCommitVelocity = 300;

    /// <summary>GPUI's phase for a <c>UITouchPhase</c> (Rust's <c>touch_phase</c>): stationary touches are moves, unknown phases cancel.</summary>
    public static TouchPhase TouchPhaseFromNative(long phase) => phase switch
    {
        UIKit.UITouchPhaseBegan => TouchPhase.Started,
        UIKit.UITouchPhaseMoved or UIKit.UITouchPhaseStationary => TouchPhase.Moved,
        UIKit.UITouchPhaseEnded => TouchPhase.Ended,
        _ => TouchPhase.Cancelled,
    };

    /// <summary>A touch's id: the <c>UITouch</c>'s address, which UIKit keeps for the touch's lifetime (Rust's <c>touch_id</c>).</summary>
    public static TouchId TouchIdFromNative(nint touch) => new((ulong)touch);

    /// <summary>Normalized force in 0..1, or null when the hardware reports none (Rust's <c>touch_force</c>).</summary>
    public static float? TouchForce(double force, double maximumPossibleForce) =>
        maximumPossibleForce <= 0 ? null : (float)Math.Clamp(force / maximumPossibleForce, 0, 1);

    /// <summary>
    /// When UIKit sampled a touch, on the dispatcher's clock (Rust's <c>touch_sampled_at</c>): <c>UITouch.timestamp</c>
    /// counts from boot like <c>NSProcessInfo.systemUptime</c>, so their difference is the sample's age, taken off now.
    /// </summary>
    public static TimeSpan TouchTimestamp(double systemUptime, double touchTimestamp, TimeSpan now)
    {
        TimeSpan age = TimeSpan.FromSeconds(Math.Max(systemUptime - touchTimestamp, 0));
        return age < now ? now - age : TimeSpan.Zero;
    }

    /// <summary>GPUI's modifiers for <c>UIKeyModifierFlags</c> (Rust's <c>modifiers</c>).</summary>
    public static Modifiers ModifiersFromNative(long flags)
    {
        Modifiers modifiers = Modifiers.None;
        if ((flags & UIKit.UIKeyModifierControl) != 0)
        {
            modifiers |= Modifiers.Control;
        }
        if ((flags & UIKit.UIKeyModifierAlternate) != 0)
        {
            modifiers |= Modifiers.Alt;
        }
        if ((flags & UIKit.UIKeyModifierShift) != 0)
        {
            modifiers |= Modifiers.Shift;
        }
        if ((flags & UIKit.UIKeyModifierCommand) != 0)
        {
            modifiers |= Modifiers.Platform;
        }
        return modifiers;
    }

    /// <summary>The touch phase of a scroll recognizer's state (Rust's <c>scroll_event</c>); null for states that carry no scroll.</summary>
    public static TouchPhase? ScrollPhase(long recognizerState) => recognizerState switch
    {
        UIKit.UIGestureRecognizerStateBegan => TouchPhase.Started,
        UIKit.UIGestureRecognizerStateChanged => TouchPhase.Moved,
        UIKit.UIGestureRecognizerStateEnded => TouchPhase.Ended,
        UIKit.UIGestureRecognizerStateCancelled or UIKit.UIGestureRecognizerStateFailed => TouchPhase.Cancelled,
        _ => null,
    };

    /// <summary>
    /// One step of a trackpad or mouse-wheel scroll (Rust's <c>scroll_event</c>). The recognizer's translation is reset
    /// after each step, so the event carries the movement since the last one, in the direction content moves.
    /// </summary>
    public static ScrollWheelEvent? ScrollEvent(long recognizerState, CGPoint translation, CGPoint location, long modifierFlags) =>
        ScrollPhase(recognizerState) is { } phase
            ? new ScrollWheelEvent(
                new Point<Pixels>((float)location.X, (float)location.Y),
                ScrollDelta.FromPixels(new Point<Pixels>((float)translation.X, (float)translation.Y)),
                ModifiersFromNative(modifierFlags),
                phase,
                ScrollSource.Pointer)
            : null;

    /// <summary>
    /// A step of the screen-edge back gesture, whose start was delivered when the recognizer asked to begin (Rust's
    /// <c>back_event</c>). Like <c>UINavigationController</c>, a release commits past halfway unless flicked back, or
    /// when flicked forward fast. Null for states that carry no step.
    /// </summary>
    /// <param name="recognizerState">The recognizer's <c>UIGestureRecognizerState</c>.</param>
    /// <param name="fromRightEdge">The gesture comes from the right edge (right-to-left layouts), moving content leftward.</param>
    /// <param name="viewWidth">The view's width in points.</param>
    /// <param name="translationX">The recognizer's horizontal translation in the view.</param>
    /// <param name="velocityX">The recognizer's horizontal velocity in the view, in points per second.</param>
    /// <param name="startPosition">Where the gesture started.</param>
    public static BackGestureEvent? BackEvent(long recognizerState, bool fromRightEdge, double viewWidth, double translationX, double velocityX, Point<Pixels> startPosition)
    {
        double direction = fromRightEdge ? -1 : 1;
        double width = Math.Max(viewWidth, 1);
        double progress = Math.Clamp(translationX * direction / width, 0, 1);
        BackGesturePhase? phase = recognizerState switch
        {
            UIKit.UIGestureRecognizerStateBegan or UIKit.UIGestureRecognizerStateChanged => BackGesturePhase.Progressed,
            UIKit.UIGestureRecognizerStateEnded =>
                velocityX * direction > BackCommitVelocity || (progress > 0.5 && velocityX * direction > -BackCommitVelocity)
                    ? BackGesturePhase.Committed
                    : BackGesturePhase.Cancelled,
            UIKit.UIGestureRecognizerStateCancelled or UIKit.UIGestureRecognizerStateFailed => BackGesturePhase.Cancelled,
            _ => null,
        };
        return phase is { } p ? new BackGestureEvent(p, startPosition, (float)progress) : null;
    }
}
