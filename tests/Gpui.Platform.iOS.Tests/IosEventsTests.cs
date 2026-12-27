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
