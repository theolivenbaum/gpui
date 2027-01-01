namespace Gpui.Platform.iOS.Tests;

/// <summary>UIKit's touch, scroll and back-gesture values mapped into GPUI as Rust's <c>events.rs</c> does.</summary>
public sealed class IosEventsTests
{
    [Theory]
    [InlineData(UIKit.UITouchPhaseBegan, TouchPhase.Started)]
    [InlineData(UIKit.UITouchPhaseMoved, TouchPhase.Moved)]
    [InlineData(UIKit.UITouchPhaseStationary, TouchPhase.Moved)]
    [InlineData(UIKit.UITouchPhaseEnded, TouchPhase.Ended)]
    [InlineData(UIKit.UITouchPhaseCancelled, TouchPhase.Cancelled)]
    [InlineData(5, TouchPhase.Cancelled)] // UITouchPhaseRegionEntered (pointer hover) and later phases
    public void TouchPhasesMapAsInRust(long native, TouchPhase expected) => Assert.Equal(expected, IosEvents.TouchPhaseFromNative(native));

    [Fact]
    public void ATouchIdIsTheTouchsAddress() => Assert.Equal(new TouchId(0x1234_5678_9abcUL), IosEvents.TouchIdFromNative(unchecked((nint)0x1234_5678_9abc)));

    [Fact]
    public void ForceIsNormalizedAndAbsentWithoutHardwareSupport()
    {
        Assert.Null(IosEvents.TouchForce(1, 0));
        Assert.Equal(0.5f, IosEvents.TouchForce(3, 6));
        Assert.Equal(1f, IosEvents.TouchForce(9, 6));
    }

    [Fact]
    public void ATouchTimestampIsItsAgeTakenOffNow()
    {
        TimeSpan now = TimeSpan.FromSeconds(100);
        Assert.Equal(TimeSpan.FromSeconds(99.75), IosEvents.TouchTimestamp(5000.5, 5000.25, now));
        // A sample stamped after now (clock skew) is now.
        Assert.Equal(now, IosEvents.TouchTimestamp(5000, 5001, now));
        Assert.Equal(TimeSpan.Zero, IosEvents.TouchTimestamp(5000, 4000, now));
    }

    private static TouchSample S(float y, double ms) => new(new Point<Pixels>(10, y), TimeSpan.FromMilliseconds(ms), null);

    private static List<TouchEvent> Samples(TouchPhase phase, TouchSampleReplay replay)
    {
        var output = new List<TouchEvent>();
        // UIKit lists coalesced samples oldest first, ending with the touch's newest state.
        TouchSample[] coalesced = [S(20, 4), S(30, 8), S(40, 12)];
        TouchSample[] predicted = [S(45, 16), S(50, 20)];
        IosEvents.AppendTouchSamples(new TouchId(7), phase, coalesced[^1], coalesced, predicted, replay, output);
        return output;
    }

    [Fact]
    public void OnlyTheNewestSampleIsDeliveredByDefaultAsInRust()
    {
        TouchEvent only = Assert.Single(Samples(TouchPhase.Moved, TouchSampleReplay.None));
        Assert.Equal(new TouchEvent(new TouchId(7), TouchPhase.Moved, new Point<Pixels>(10, 40), Timestamp: TimeSpan.FromMilliseconds(12)), only);
    }

    [Fact]
    public void CoalescedSamplesComeFirstAsMovesWithTheirOwnTimes()
    {
        List<TouchEvent> moved = Samples(TouchPhase.Moved, TouchSampleReplay.Coalesced);
        Assert.Equal([(TouchPhase.Moved, 20f, 4.0), (TouchPhase.Moved, 30f, 8.0), (TouchPhase.Moved, 40f, 12.0)],
            moved.Select(e => (e.Phase, e.Position.Y.Value, e.Timestamp!.Value.TotalMilliseconds)));
        Assert.All(moved, e => Assert.Null(e.PredictedPosition));
        // A lifting touch replays its last moves before it ends; a new one has nothing to replay.
        Assert.Equal([TouchPhase.Moved, TouchPhase.Moved, TouchPhase.Ended], Samples(TouchPhase.Ended, TouchSampleReplay.Coalesced).Select(e => e.Phase));
        Assert.Single(Samples(TouchPhase.Started, TouchSampleReplay.All));
    }

    [Fact]
    public void TheNewestSampleOfAMovingTouchCarriesTheFurthestPrediction()
    {
        List<TouchEvent> all = Samples(TouchPhase.Moved, TouchSampleReplay.All);
        Assert.Equal(3, all.Count);
        Assert.Equal(new Point<Pixels>(10, 50), all[^1].PredictedPosition);
        Assert.Equal(new Point<Pixels>(10, 50), Assert.Single(Samples(TouchPhase.Moved, TouchSampleReplay.Predicted)).PredictedPosition);
        Assert.Null(Assert.Single(Samples(TouchPhase.Ended, TouchSampleReplay.Predicted)).PredictedPosition);
    }

    [Fact]
    public void ModifierFlagsMapToGpuiModifiers()
    {
        Assert.Equal(Modifiers.None, IosEvents.ModifiersFromNative(UIKit.UIKeyModifierAlphaShift));
        Assert.Equal(Modifiers.Control | Modifiers.Alt | Modifiers.Shift | Modifiers.Platform,
            IosEvents.ModifiersFromNative(UIKit.UIKeyModifierControl | UIKit.UIKeyModifierAlternate | UIKit.UIKeyModifierShift | UIKit.UIKeyModifierCommand));
    }

    [Fact]
    public void ScrollStepsCarryTheirPhaseAndThePointerSource()
    {
        Assert.Null(IosEvents.ScrollEvent(UIKit.UIGestureRecognizerStatePossible, default, default, 0));
        ScrollWheelEvent scroll = IosEvents.ScrollEvent(UIKit.UIGestureRecognizerStateChanged, new CGPoint(3, -4), new CGPoint(10, 20), UIKit.UIKeyModifierShift)!;
        Assert.Equal(TouchPhase.Moved, scroll.TouchPhase);
        Assert.Equal(ScrollSource.Pointer, scroll.Source);
        Assert.Equal(new Point<Pixels>(10, 20), scroll.Position);
        Assert.Equal(new Point<Pixels>(3, -4), scroll.Delta.PixelDelta(new Pixels(16)));
        Assert.Equal(Modifiers.Shift, scroll.Modifiers);
        Assert.Equal(TouchPhase.Started, IosEvents.ScrollPhase(UIKit.UIGestureRecognizerStateBegan));
        Assert.Equal(TouchPhase.Ended, IosEvents.ScrollPhase(UIKit.UIGestureRecognizerStateEnded));
        Assert.Equal(TouchPhase.Cancelled, IosEvents.ScrollPhase(UIKit.UIGestureRecognizerStateFailed));
    }

    private static readonly Point<Pixels> Start = new(2, 300);

    [Fact]
    public void ABackGestureProgressesWithItsTravelAcrossTheView()
    {
        BackGestureEvent step = IosEvents.BackEvent(UIKit.UIGestureRecognizerStateChanged, false, 400, 100, 0, Start)!;
        Assert.Equal((BackGesturePhase.Progressed, 0.25f, Start), (step.Phase, step.Progress, step.StartPosition));
        Assert.Equal(0f, IosEvents.BackEvent(UIKit.UIGestureRecognizerStateChanged, false, 400, -50, 0, Start)!.Progress);
        Assert.Equal(1f, IosEvents.BackEvent(UIKit.UIGestureRecognizerStateChanged, false, 400, 900, 0, Start)!.Progress);
        Assert.Null(IosEvents.BackEvent(UIKit.UIGestureRecognizerStatePossible, false, 400, 0, 0, Start));
    }

    [Theory]
    // Past halfway without flicking back commits; a fast flick commits from anywhere; flicking back cancels.
    [InlineData(250, 0, BackGesturePhase.Committed)]
    [InlineData(250, -299, BackGesturePhase.Committed)]
    [InlineData(250, -301, BackGesturePhase.Cancelled)]
    [InlineData(100, 0, BackGesturePhase.Cancelled)]
    [InlineData(100, 301, BackGesturePhase.Committed)]
    [InlineData(200, 0, BackGesturePhase.Cancelled)]
    [InlineData(220, 0, BackGesturePhase.Committed)]
    public void AReleaseCommitsLikeUINavigationController(double translation, double velocity, BackGesturePhase expected) =>
        Assert.Equal(expected, IosEvents.BackEvent(UIKit.UIGestureRecognizerStateEnded, false, 400, translation, velocity, Start)!.Phase);

    [Fact]
    public void ARightToLeftBackGestureMovesContentLeftward()
    {
        Assert.Equal(0.25f, IosEvents.BackEvent(UIKit.UIGestureRecognizerStateChanged, true, 400, -100, 0, Start)!.Progress);
        Assert.Equal(BackGesturePhase.Committed, IosEvents.BackEvent(UIKit.UIGestureRecognizerStateEnded, true, 400, -10, -400, Start)!.Phase);
        Assert.Equal(BackGesturePhase.Cancelled, IosEvents.BackEvent(UIKit.UIGestureRecognizerStateCancelled, true, 400, -300, -400, Start)!.Phase);
    }
}
