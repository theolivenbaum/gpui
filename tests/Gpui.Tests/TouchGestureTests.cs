using static Gpui.Elements;

namespace Gpui.Tests;

/// <summary>Ports of Rust's <c>gestures.rs</c> recognizer tests: taps, pans, flings, long presses and touch drags.</summary>
public sealed class TouchGestureRecognizerTests
{
    private static readonly TimeSpan T0 = TimeSpan.FromSeconds(10);

    private static TimeSpan Ms(double milliseconds) => T0 + TimeSpan.FromMilliseconds(milliseconds);

    private static TouchEvent Touch(ulong id, TouchPhase phase, float x, float y, Point<Pixels>? predicted = null) =>
        new(new TouchId(id), phase, new Point<Pixels>(x, y), predicted);

    private static TouchGestureRecognizer New() => new(GestureTuning.Default);

    private static Point<Pixels> P(float x, float y) => new(x, y);

    private static Point<Pixels> Delta(ScrollWheelEvent scroll) => scroll.Delta.PixelDelta(new Pixels(16));

    private static ScrollWheelEvent SingleScroll(List<RecognizedTouchGesture> recognized) =>
        Assert.IsType<RecognizedTouchGesture.Scroll>(Assert.Single(recognized)).Event;

    [Fact]
    public void TouchWithinSlopResolvesToTap()
    {
        TouchGestureRecognizer recognizer = New();
        Assert.Empty(recognizer.HandleEvent(Touch(1, TouchPhase.Started, 10, 10), T0));
        Assert.Empty(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 12, 11), Ms(20)));
        var tap = Assert.IsType<RecognizedTouchGesture.Tap>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 12, 11), Ms(60))));
        Assert.Equal(1, tap.Down.ClickCount);
        Assert.Equal(P(12, 11), tap.Down.Position);
        Assert.Equal(MouseButton.Left, tap.Down.Button);
        Assert.Equal(1, tap.Up.ClickCount);
    }

    [Fact]
    public void ConsecutiveTapsAccumulateTapCount()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 10, 10), T0);
        recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 10, 10), Ms(40));
        recognizer.HandleEvent(Touch(2, TouchPhase.Started, 14, 10), Ms(200));
        var second = Assert.IsType<RecognizedTouchGesture.Tap>(Assert.Single(recognizer.HandleEvent(Touch(2, TouchPhase.Ended, 14, 10), Ms(240))));
        Assert.Equal(2, second.Down.ClickCount);
        recognizer.HandleEvent(Touch(3, TouchPhase.Started, 14, 10), Ms(2200));
        var late = Assert.IsType<RecognizedTouchGesture.Tap>(Assert.Single(recognizer.HandleEvent(Touch(3, TouchPhase.Ended, 14, 10), Ms(2240))));
        Assert.Equal(1, late.Down.ClickCount);
    }

    [Fact]
    public void TouchBeyondSlopResolvesToPan()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        ScrollWheelEvent first = SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 120), Ms(16)));
        Assert.Equal(TouchPhase.Started, first.TouchPhase);
        Assert.Equal(ScrollSource.Touch, first.Source);
        Assert.Equal(P(100, 100), first.Position);
        // The first step carries the 20 px the finger moved, less the 8 px slop.
        Assert.Equal(P(0, 12), Delta(first));
        ScrollWheelEvent second = SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 135), Ms(32)));
        Assert.Equal(TouchPhase.Moved, second.TouchPhase);
        Assert.Equal(P(100, 100), second.Position);
        Assert.Equal(P(0, 15), Delta(second));
        Assert.Equal(TouchPhase.Ended, SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 100, 135), Ms(48))).TouchPhase);
    }

    [Fact]
    public void TouchPanStaysLockedToItsInitialDominantAxis()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        Assert.Equal(P(0, 12), Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 104, 120), Ms(16)))));
        Assert.Equal(P(0, 5), Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 134, 125), Ms(32)))));
    }

    [Fact]
    public void TouchPanLocksToHorizontalAxis()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        Assert.Equal(P(12, 0), Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 120, 104), Ms(16)))));
    }

    /// <summary>One finger down at the path's first point, through the rest 16 ms apart, up at the last: each scroll's phase and delta.</summary>
    private static List<(TouchPhase Phase, Point<Pixels> Delta)> PanDeltas(params (float X, float Y)[] path)
    {
        TouchGestureRecognizer recognizer = New();
        var steps = new List<(TouchPhase, Point<Pixels>)>();
        void Record(List<RecognizedTouchGesture> recognized)
        {
            foreach (RecognizedTouchGesture gesture in recognized)
            {
                ScrollWheelEvent scroll = Assert.IsType<RecognizedTouchGesture.Scroll>(gesture).Event;
                steps.Add((scroll.TouchPhase, Delta(scroll)));
            }
        }
        Record(recognizer.HandleEvent(Touch(1, TouchPhase.Started, path[0].X, path[0].Y), T0));
        for (int i = 1; i < path.Length; i++)
        {
            Record(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, path[i].X, path[i].Y), Ms(16 * i)));
        }
        Record(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, path[^1].X, path[^1].Y), Ms(16 * path.Length)));
        return steps;
    }

    private static Point<Pixels> Total(List<(TouchPhase Phase, Point<Pixels> Delta)> steps)
    {
        Point<Pixels> total = default;
        foreach ((_, Point<Pixels> delta) in steps)
        {
            total += delta;
        }
        return total;
    }

    [Theory]
    [InlineData(100, 100, 100, 120, 100, 135, 0, 12, 0, 15, 0, 27)]
    [InlineData(100, 200, 100, 180, 100, 165, 0, -12, 0, -15, 0, -27)]
    [InlineData(100, 100, 120, 100, 135, 100, 12, 0, 15, 0, 27, 0)]
    [InlineData(200, 100, 180, 100, 165, 100, -12, 0, -15, 0, -27, 0)]
    public void TheFirstPanStepCarriesOnlyTheMovementBeyondTheSlop(
        float x0, float y0, float x1, float y1, float x2, float y2,
        float firstX, float firstY, float secondX, float secondY, float totalX, float totalY)
    {
        Assert.Equal(new Pixels(8), GestureTuning.Default.TouchSlop);
        List<(TouchPhase Phase, Point<Pixels> Delta)> steps = PanDeltas((x0, y0), (x1, y1), (x2, y2));
        Assert.Equal(3, steps.Count);
        Assert.Equal((TouchPhase.Started, P(firstX, firstY)), steps[0]);
        Assert.Equal((TouchPhase.Moved, P(secondX, secondY)), steps[1]);
        // The release adds nothing: the finger had stopped.
        Assert.Equal((TouchPhase.Ended, default(Point<Pixels>)), steps[2]);
        Assert.Equal(P(totalX, totalY), Total(steps));
    }

    [Fact]
    public void ADiagonalFirstMoveUnderTheSlopOnItsAxisStartsWithAZeroDelta()
    {
        List<(TouchPhase Phase, Point<Pixels> Delta)> steps = PanDeltas((100, 100), (106, 106), (106, 120), (106, 135));
        Assert.Equal(4, steps.Count);
        Assert.Equal((TouchPhase.Started, default(Point<Pixels>)), steps[0]);
        Assert.Equal((TouchPhase.Moved, P(0, 14)), steps[1]);
        Assert.Equal((TouchPhase.Moved, P(0, 15)), steps[2]);
        Assert.Equal((TouchPhase.Ended, default(Point<Pixels>)), steps[3]);
        Assert.Equal(P(0, 35 - 6), Total(steps));

        steps = PanDeltas((200, 200), (194, 194), (194, 180), (194, 165));
        Assert.Equal((TouchPhase.Started, default(Point<Pixels>)), steps[0]);
        Assert.Equal((TouchPhase.Moved, P(0, -14)), steps[1]);
        Assert.Equal((TouchPhase.Moved, P(0, -15)), steps[2]);
        Assert.Equal(P(0, -(35 - 6)), Total(steps));

        steps = PanDeltas((100, 100), (109, 110), (109, 125));
        Assert.Equal((TouchPhase.Started, P(0, 2)), steps[0]);
        Assert.Equal((TouchPhase.Moved, P(0, 15)), steps[1]);
        Assert.Equal(P(0, 25 - 8), Total(steps));
    }

    /// <summary>A fast upward fling from (100, 300) to (100, 200), released at 64 ms.</summary>
    private static TouchGestureRecognizer Flinging(float stepX = 0, float stepY = -33, int steps = 3)
    {
        TouchGestureRecognizer recognizer = New();
        float startX = stepX < 0 ? 300 : 100;
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, startX, 300), T0);
        for (int step = 1; step <= steps; step++)
        {
            recognizer.HandleEvent(Touch(1, TouchPhase.Moved, startX + step * stepX, 300 + step * stepY), Ms(step * 16));
        }
        recognizer.HandleEvent(Touch(1, TouchPhase.Ended, stepX < 0 ? 200 : 100, stepY < 0 ? 200 : 300), Ms(64));
        Assert.True(recognizer.HasMomentum);
        return recognizer;
    }

    [Fact]
    public void ATouchThatCatchesAFlingPansFromItsFirstPixelWithNoSlopHeldBack()
    {
        TouchGestureRecognizer recognizer = Flinging();
        List<RecognizedTouchGesture> recognized = recognizer.HandleEvent(Touch(2, TouchPhase.Started, 100, 200), Ms(200));
        Assert.Equal(2, recognized.Count);
        Assert.Equal(TouchPhase.Started, Assert.IsType<RecognizedTouchGesture.Scroll>(recognized[1]).Event.TouchPhase);
        Point<Pixels> total = default;
        foreach ((int index, float y, float expected) in new[] { (1, 180f, -20f), (2, 165f, -15f) })
        {
            ScrollWheelEvent scroll = SingleScroll(recognizer.HandleEvent(Touch(2, TouchPhase.Moved, 100, y), Ms(200 + 16 * index)));
            Assert.Equal(TouchPhase.Moved, scroll.TouchPhase);
            Assert.Equal(P(0, expected), Delta(scroll));
            total += Delta(scroll);
        }
        ScrollWheelEvent ended = SingleScroll(recognizer.HandleEvent(Touch(2, TouchPhase.Ended, 100, 165), Ms(248)));
        Assert.Equal(TouchPhase.Ended, ended.TouchPhase);
        total += Delta(ended);
        Assert.Equal(P(0, -35), total);
    }

    [Fact]
    public void PredictedPositionsLeadThePanButTotalsConvergeOnRelease()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        Assert.Equal(P(0, 20), Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 120, P(106, 128)), Ms(16)))));
        Assert.Equal(P(0, 6), Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 130, P(104, 134)), Ms(32)))));
        ScrollWheelEvent ended = SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 100, 130), Ms(120)));
        Assert.Equal(TouchPhase.Ended, ended.TouchPhase);
        Assert.False(recognizer.HasMomentum);
        Assert.Equal(P(0, -4), Delta(ended));
    }

    [Fact]
    public void PredictedPositionsDoNotEmitFalseReversals()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        Assert.Equal(P(0, 22), Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 120, P(100, 130)), Ms(16)))));
        Assert.Equal(default, Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 125, P(100, 127)), Ms(32)))));
        Assert.Equal(default, Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 125, P(100, 126)), Ms(40)))));
        Assert.Equal(P(0, 6), Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 132, P(100, 136)), Ms(48)))));
        Assert.Equal(P(0, -12), Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 124, P(100, 140)), Ms(64)))));
    }

    [Fact]
    public void FastReleaseStartsMomentumThatDecaysToAStop()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 300), T0);
        for (int step = 1; step <= 5; step++)
        {
            recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 300 - step * 20), Ms(step * 16));
        }
        recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 100, 200), Ms(96));
        Assert.True(recognizer.HasMomentum);
        TimeSpan time = Ms(112);
        ScrollWheelEvent first = Assert.IsType<RecognizedTouchGesture.Scroll>(recognizer.TickMomentum(time)).Event;
        Assert.Equal(TouchPhase.Moved, first.TouchPhase);
        Assert.Equal(P(100, 300), first.Position);
        Assert.True(Delta(first).Y.Value < 0, "momentum continues upward");
        Assert.True(MathF.Abs(Delta(first).X.Value) < 0.001f);
        TouchPhase last = TouchPhase.Moved;
        int ticks = 0;
        while (recognizer.HasMomentum)
        {
            time += TimeSpan.FromMilliseconds(16);
            Assert.True(++ticks < 1000, "momentum never stopped");
            if (recognizer.TickMomentum(time) is RecognizedTouchGesture.Scroll scroll)
            {
                last = scroll.Event.TouchPhase;
            }
        }
        Assert.Equal(TouchPhase.Ended, last);
        Assert.Null(recognizer.TickMomentum(time));
    }

    [Fact]
    public void DiagonalReleaseFlingsOnlyOnTheLockedAxis()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 300), T0);
        for (int step = 1; step <= 5; step++)
        {
            Assert.Equal(0, Delta(SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100 + step * 3, 300 - step * 20), Ms(step * 16)))).X.Value);
        }
        recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 115, 200), Ms(96));
        Assert.True(recognizer.HasMomentum);
        TimeSpan time = Ms(96);
        while (recognizer.HasMomentum)
        {
            time += TimeSpan.FromMilliseconds(16);
            if (recognizer.TickMomentum(time) is RecognizedTouchGesture.Scroll scroll)
            {
                Assert.Equal(0, Delta(scroll.Event).X.Value);
                Assert.True(Delta(scroll.Event).Y.Value <= 0);
            }
        }
    }

    [Fact]
    public void SlowReleaseDoesNotStartMomentum()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 300), T0);
        recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 280), Ms(16));
        recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 279), Ms(500));
        recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 100, 279), Ms(600));
        Assert.False(recognizer.HasMomentum);
    }

    [Fact]
    public void NewTouchInterruptsMomentum()
    {
        TouchGestureRecognizer recognizer = Flinging();
        List<RecognizedTouchGesture> recognized = recognizer.HandleEvent(Touch(2, TouchPhase.Started, 100, 200), Ms(200));
        Assert.False(recognizer.HasMomentum);
        Assert.Equal(2, recognized.Count);
        ScrollWheelEvent closing = Assert.IsType<RecognizedTouchGesture.Scroll>(recognized[0]).Event;
        ScrollWheelEvent opening = Assert.IsType<RecognizedTouchGesture.Scroll>(recognized[1]).Event;
        Assert.Equal((TouchPhase.Ended, default(Point<Pixels>)), (closing.TouchPhase, Delta(closing)));
        Assert.Equal((TouchPhase.Started, default(Point<Pixels>)), (opening.TouchPhase, Delta(opening)));
    }

    [Fact]
    public void CatchingAFlingPansImmediatelyAndNeverTaps()
    {
        TouchGestureRecognizer recognizer = Flinging();
        recognizer.HandleEvent(Touch(2, TouchPhase.Started, 100, 200), Ms(200));
        ScrollWheelEvent moved = SingleScroll(recognizer.HandleEvent(Touch(2, TouchPhase.Moved, 100, 197), Ms(216)));
        Assert.Equal((TouchPhase.Moved, P(0, -3)), (moved.TouchPhase, Delta(moved)));
        Assert.Equal(TouchPhase.Ended, SingleScroll(recognizer.HandleEvent(Touch(2, TouchPhase.Ended, 100, 197), Ms(232))).TouchPhase);
    }

    [Fact]
    public void CatchingAFlingTakesTheAxisFromTheNewTouch()
    {
        TouchGestureRecognizer recognizer = Flinging(stepX: -33, stepY: 0);
        recognizer.HandleEvent(Touch(2, TouchPhase.Started, 200, 300), Ms(200));
        Assert.Equal(P(0, -20), Delta(SingleScroll(recognizer.HandleEvent(Touch(2, TouchPhase.Moved, 201, 280), Ms(216)))));
        Assert.Equal(P(0, -20), Delta(SingleScroll(recognizer.HandleEvent(Touch(2, TouchPhase.Moved, 205, 260), Ms(232)))));
    }

    [Fact]
    public void CancelledPanEmitsCancelledScrollAndNoTap()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 150), Ms(16));
        Assert.Equal(TouchPhase.Cancelled, SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Cancelled, 100, 150), Ms(32))).TouchPhase);
        Assert.False(recognizer.HasMomentum);

        recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        Assert.Empty(recognizer.HandleEvent(Touch(1, TouchPhase.Cancelled, 100, 102), Ms(16)));
    }

    [Fact]
    public void ConcurrentTouchesAreIgnoredWhileOneIsActive()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Started, 200, 200), Ms(8)));
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Moved, 260, 260), Ms(16)));
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Ended, 260, 260), Ms(24)));
        Assert.IsType<RecognizedTouchGesture.Tap>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 100, 100), Ms(32))));
    }

    [Fact]
    public void SplinePositionTableIsMonotonicFromZeroToOne()
    {
        float[] table = FrictionSplineModel.SplinePosition;
        Assert.Equal(101, table.Length);
        Assert.Equal(0, table[0], 3);
        Assert.Equal(1, table[100]);
        for (int i = 1; i < table.Length; i++)
        {
            Assert.True(table[i] >= table[i - 1], $"sample {i} decreases");
        }
    }

    [Fact]
    public void FlingCurvesAreSaneForBothPhysics()
    {
        foreach (ScrollPhysics physics in new[] { ScrollPhysics.Ios, ScrollPhysics.Android })
        {
            TimeSpan slow = physics.FlingDuration(500), fast = physics.FlingDuration(3000);
            Assert.True(fast > slow && slow > TimeSpan.Zero, $"{physics}: faster flings coast longer");
            float total = physics.FlingDistance(3000, fast);
            Assert.True(physics.FlingDistance(3000, fast / 2) < total);
            Assert.Equal(total, physics.FlingDistance(3000, fast * 2), 3);
            Assert.True(total > physics.FlingDistance(500, slow));
        }
        Assert.Equal(TimeSpan.Zero, ScrollPhysics.Ios.FlingDuration(5));
    }

    [Fact]
    public void MomentumIsFrameRateIndependent()
    {
        float Run(double frameMs)
        {
            TouchGestureRecognizer recognizer = Flinging();
            float total = 0;
            TimeSpan time = Ms(64);
            while (recognizer.HasMomentum)
            {
                time += TimeSpan.FromMilliseconds(frameMs);
                if (recognizer.TickMomentum(time) is RecognizedTouchGesture.Scroll scroll)
                {
                    total += Delta(scroll.Event).Y.Value;
                }
            }
            return total;
        }
        float at60 = Run(16.667), at120 = Run(8.333), stalled = Run(100);
        Assert.Equal(at60, at120, 1);
        Assert.Equal(at60, stalled, 1);
    }

    [Fact]
    public void ReleaseVelocityFollowsSampleTimesNotArrival()
    {
        // Samples taken 16 ms apart that all arrive at once (a slow frame) fling like ones that arrived on time.
        TouchGestureRecognizer onTime = New(), batched = New();
        foreach (TouchGestureRecognizer recognizer in new[] { onTime, batched })
        {
            bool batch = recognizer == batched;
            recognizer.HandleEvent(new TouchEvent(new TouchId(1), TouchPhase.Started, P(100, 300), Timestamp: T0), T0);
            for (int step = 1; step <= 4; step++)
            {
                recognizer.HandleEvent(new TouchEvent(new TouchId(1), TouchPhase.Moved, P(100, 300 - step * 20), Timestamp: Ms(step * 16)), batch ? Ms(70) : Ms(step * 16));
            }
            recognizer.HandleEvent(new TouchEvent(new TouchId(1), TouchPhase.Ended, P(100, 220), Timestamp: Ms(70)), Ms(70));
        }
        float First(TouchGestureRecognizer r) => Delta(Assert.IsType<RecognizedTouchGesture.Scroll>(r.TickMomentum(Ms(86))).Event).Y.Value;
        Assert.Equal(First(onTime), First(batched), 3);
    }

    [Fact]
    public void ClaimedTouchDragEmitsAPhasedStreamWithoutPanOrTap()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 10, 20), T0);
        TouchDragEvent started = Assert.IsType<RecognizedTouchGesture.TouchDrag>(recognizer.OfferTouchDrag(new TouchId(1))).Event;
        Assert.Equal((TouchPhase.Started, P(10, 20)), (started.Phase, started.StartPosition));
        recognizer.ResolveTouchDrag(true);
        TouchDragEvent moved = Assert.IsType<RecognizedTouchGesture.TouchDrag>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 40, 50), Ms(10)))).Event;
        Assert.Equal((TouchPhase.Moved, P(40, 50)), (moved.Phase, moved.TouchPosition));
        TouchDragEvent ended = Assert.IsType<RecognizedTouchGesture.TouchDrag>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 45, 55), Ms(20)))).Event;
        Assert.Equal((TouchPhase.Ended, P(45, 55)), (ended.Phase, ended.TouchPosition));
    }

    [Fact]
    public void UnclaimedTouchDragRemainsAPanCandidate()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 0, 0), T0);
        Assert.NotNull(recognizer.OfferTouchDrag(new TouchId(1)));
        recognizer.ResolveTouchDrag(false);
        Assert.Equal(TouchPhase.Started, SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 20, 0), Ms(10))).TouchPhase);
    }

    [Fact]
    public void ClaimedLongPressEmitsAPhasedStreamWithoutTap()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 10, 20), T0);
        Assert.Equal((new TouchId(1), TimeSpan.FromMilliseconds(500)), recognizer.PendingLongPress(T0));
        LongPressEvent started = Assert.IsType<RecognizedTouchGesture.LongPress>(recognizer.OfferLongPress(new TouchId(1))).Event;
        Assert.Equal((TouchPhase.Started, P(10, 20)), (started.Phase, started.StartPosition));
        recognizer.ResolveLongPress(true);
        Assert.Equal(TouchPhase.Moved, Assert.IsType<RecognizedTouchGesture.LongPress>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 12, 21), Ms(510)))).Event.Phase);
        Assert.Equal(TouchPhase.Ended, Assert.IsType<RecognizedTouchGesture.LongPress>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 12, 21), Ms(520)))).Event.Phase);
    }

    [Fact]
    public void UnclaimedLongPressRemainsATapOrPanCandidate()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 10, 20), T0);
        Assert.NotNull(recognizer.OfferLongPress(new TouchId(1)));
        recognizer.ResolveLongPress(false);
        Assert.IsType<RecognizedTouchGesture.Tap>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 10, 20), Ms(510))));

        recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 0, 0), T0);
        Assert.NotNull(recognizer.OfferLongPress(new TouchId(1)));
        recognizer.ResolveLongPress(false);
        Assert.Equal(TouchPhase.Started, SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 20, 0), Ms(510))).TouchPhase);
    }

    [Fact]
    public void LongPressOfferIsOneShotAndSpecificToThePendingTouch()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 0, 0), T0);
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Moved, 20, 0), T0));
        Assert.Null(recognizer.OfferLongPress(new TouchId(2)));
        Assert.NotNull(recognizer.OfferLongPress(new TouchId(1)));
        Assert.Null(recognizer.OfferLongPress(new TouchId(1)));
        Assert.Null(recognizer.PendingLongPress(T0));
    }

    [Theory]
    [InlineData(TouchPhase.Ended)]
    [InlineData(TouchPhase.Cancelled)]
    [InlineData(TouchPhase.Moved)]
    public void LongPressCannotBeOfferedAfterThePendingTouchResolves(TouchPhase phase)
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 0, 0), T0);
        recognizer.HandleEvent(Touch(1, phase, phase == TouchPhase.Moved ? 20 : 0, 0), Ms(10));
        Assert.Null(recognizer.OfferLongPress(new TouchId(1)));
    }

    [Fact]
    public void ClaimedLongPressEmitsCancelledForItsTouchOnly()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 4, 5), T0);
        Assert.NotNull(recognizer.OfferLongPress(new TouchId(1)));
        recognizer.ResolveLongPress(true);
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Cancelled, 9, 9), T0));
        LongPressEvent cancelled = Assert.IsType<RecognizedTouchGesture.LongPress>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Cancelled, 6, 7), T0))).Event;
        Assert.Equal((TouchPhase.Cancelled, P(4, 5), P(6, 7)), (cancelled.Phase, cancelled.StartPosition, cancelled.TouchPosition));
    }

    [Theory]
    [InlineData(TouchPhase.Ended)]
    [InlineData(TouchPhase.Cancelled)]
    public void AnUnrelatedTouchCannotEndOrCancelThePendingTouch(TouchPhase phase)
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 4, 5), T0);
        Assert.Empty(recognizer.HandleEvent(Touch(2, phase, 9, 9), T0));
        Assert.NotNull(recognizer.OfferLongPress(new TouchId(1)));
    }

    [Fact]
    public void ACompletedTouchIdCannotClaimAReplacementTouch()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 0, 0), T0);
        recognizer.HandleEvent(Touch(1, TouchPhase.Cancelled, 0, 0), T0);
        recognizer.HandleEvent(Touch(2, TouchPhase.Started, 5, 5), T0);
        Assert.Null(recognizer.OfferLongPress(new TouchId(1)));
        Assert.NotNull(recognizer.OfferLongPress(new TouchId(2)));
    }

    // ---- Port-only pinch (Rust's recognizer has none) ---------------------------------------------------------------

    private static PinchEvent[] Pinches(List<RecognizedTouchGesture> recognized) =>
        [.. recognized.OfType<RecognizedTouchGesture.Pinch>().Select(p => p.Event)];

    [Fact]
    public void ASecondFingerIsIgnoredWithoutPinch()
    {
        // Rust: other touches are ignored while one is tracked; the first still taps.
        TouchGestureRecognizer recognizer = New();
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 10, 10), T0);
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Started, 100, 10), Ms(10)));
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Moved, 200, 10), Ms(20)));
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Ended, 200, 10), Ms(30)));
        Assert.IsType<RecognizedTouchGesture.Tap>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 10, 10), Ms(40))));
    }

    [Fact]
    public void TwoFingersPinchByTheirDistanceAtTheirMidpoint()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.PinchEnabled = true;
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        PinchEvent started = Assert.Single(Pinches(recognizer.HandleEvent(Touch(2, TouchPhase.Started, 200, 100), Ms(10))));
        Assert.Equal((TouchPhase.Started, 0f, P(150, 100)), (started.Phase, started.Delta, started.Position));
        // The pending touch is no longer a tap or long-press candidate.
        Assert.Null(recognizer.PendingLongPress(Ms(10)));
        // 100 -> 200 apart: twice the scale; then 200 -> 150: three quarters.
        PinchEvent spread = Assert.Single(Pinches(recognizer.HandleEvent(Touch(2, TouchPhase.Moved, 300, 100), Ms(20))));
        Assert.Equal((TouchPhase.Moved, 1f, P(200, 100)), (spread.Phase, spread.Delta, spread.Position));
        PinchEvent closer = Assert.Single(Pinches(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 150, 100), Ms(30))));
        Assert.Equal(-0.25f, closer.Delta, 4);
        Assert.Equal(P(225, 100), closer.Position);
        // A move that keeps the distance is no step.
        Assert.Empty(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 150, 100), Ms(35)));
        // A third finger is ignored; either finger lifting ends the pinch, and the other is ignored until it lifts.
        Assert.Empty(recognizer.HandleEvent(Touch(3, TouchPhase.Started, 10, 10), Ms(40)));
        PinchEvent ended = Assert.Single(Pinches(recognizer.HandleEvent(Touch(1, TouchPhase.Ended, 150, 100), Ms(50))));
        Assert.Equal(TouchPhase.Ended, ended.Phase);
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Moved, 250, 100), Ms(60)));
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Ended, 250, 100), Ms(70)));
    }

    [Fact]
    public void APinchCancelsThePanTheFirstFingerBegan()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.PinchEnabled = true;
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 100, 100), T0);
        Assert.Equal(TouchPhase.Started, SingleScroll(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 100, 140), Ms(16))).TouchPhase);
        List<RecognizedTouchGesture> recognized = recognizer.HandleEvent(Touch(2, TouchPhase.Started, 100, 240), Ms(32));
        Assert.Equal(2, recognized.Count);
        Assert.Equal(TouchPhase.Cancelled, Assert.IsType<RecognizedTouchGesture.Scroll>(recognized[0]).Event.TouchPhase);
        PinchEvent started = Assert.IsType<RecognizedTouchGesture.Pinch>(recognized[1]).Event;
        // Measured from where the first finger is now, not where it started.
        Assert.Equal(P(100, 190), started.Position);
        // Lifting leaves no fling behind.
        recognizer.HandleEvent(Touch(1, TouchPhase.Cancelled, 100, 140), Ms(40));
        Assert.False(recognizer.HasMomentum);
    }

    [Fact]
    public void AClaimedLongPressKeepsItsTouchWhenASecondFingerLands()
    {
        TouchGestureRecognizer recognizer = New();
        recognizer.PinchEnabled = true;
        recognizer.HandleEvent(Touch(1, TouchPhase.Started, 10, 10), T0);
        Assert.NotNull(recognizer.OfferLongPress(new TouchId(1)));
        recognizer.ResolveLongPress(true);
        Assert.Empty(recognizer.HandleEvent(Touch(2, TouchPhase.Started, 100, 10), Ms(510)));
        Assert.Equal(TouchPhase.Moved, Assert.IsType<RecognizedTouchGesture.LongPress>(Assert.Single(recognizer.HandleEvent(Touch(1, TouchPhase.Moved, 12, 10), Ms(520)))).Event.Phase);
    }
}

/// <summary>Touches through a window: taps click, pans scroll, long presses and back gestures reach their listeners.</summary>
public sealed class WindowTouchTests
{
    private sealed class TouchView : IRender<TouchView>
    {
        public readonly List<string> Log = [];

        public IIntoElement Render(Window window, Context<TouchView> cx) =>
            Div().SizeFull()
                .OnBackGesture((e, _, _) => Log.Add($"outer back {e.Phase}"))
                .Child(Div().WithId("button").W(Px(100)).H(Px(50)).OnClick((e, _, _) => Log.Add($"click {e.ClickCount}"))
                    .OnBackGesture((e, _, _) => Log.Add($"inner back {e.Phase} {e.Progress}")));
    }

    private static TouchEvent Touch(ulong id, TouchPhase phase, float x, float y) => new(new TouchId(id), phase, new Point<Pixels>(x, y));

    [Fact]
    public void ATapClicksTheElementUnderIt()
    {
        var cx = new TestAppContext(0);
        TouchView? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new TouchView()));
        window.SimulateInput(Touch(1, TouchPhase.Started, 20, 20));
        Assert.Empty(view!.Log);
        window.SimulateInput(Touch(1, TouchPhase.Ended, 21, 21));
        Assert.Equal(["click 1"], view.Log);
        Assert.True(window.Window.LastInputWasTouch);
        // A touch outside the element doesn't click it.
        window.SimulateInput(Touch(2, TouchPhase.Started, 300, 300));
        window.SimulateInput(Touch(2, TouchPhase.Ended, 300, 300));
        Assert.Equal(["click 1"], view.Log);
    }

    [Fact]
    public void BackGesturesAreClaimedByTheInnermostListener()
    {
        var cx = new TestAppContext(0);
        TouchView? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new TouchView()));
        DispatchEventResult inner = window.Window.DispatchEvent(new BackGestureEvent(BackGesturePhase.Started, new Point<Pixels>(10, 10), 0));
        Assert.True(inner.DefaultPrevented);
        window.Window.DispatchEvent(new BackGestureEvent(BackGesturePhase.Progressed, new Point<Pixels>(10, 10), 0.5f));
        DispatchEventResult outer = window.Window.DispatchEvent(new BackGestureEvent(BackGesturePhase.Started, new Point<Pixels>(200, 200), 0));
        Assert.True(outer.DefaultPrevented);
        Assert.Equal(["inner back Started 0", "inner back Progressed 0.5", "outer back Started"], view!.Log);
    }

    private sealed class LongPressView : IRender<LongPressView>
    {
        public readonly List<string> Log = [];
        public bool Claim = true;

        public IIntoElement Render(Window window, Context<LongPressView> cx) =>
            new Canvas((bounds, w, _) =>
            {
                w.OnMouseEvent<LongPressEvent>((e, phase, w2, _) =>
                {
                    if (phase == DispatchPhase.Bubble)
                    {
                        Log.Add($"long press {e.Phase} {e.Position.X.Value}");
                        if (Claim && e.Phase == TouchPhase.Started)
                        {
                            w2.PreventDefault();
                        }
                    }
                });
                w.OnMouseEvent<MouseUpEvent>((e, phase, _, _) =>
                {
                    if (phase == DispatchPhase.Bubble)
                    {
                        Log.Add("mouse up");
                    }
                });
            }).SizeFull();
    }

    [Fact]
    public void ALongPressFiresAfterItsDurationOnTheDispatcherClock()
    {
        var cx = new TestAppContext(0);
        LongPressView? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new LongPressView()));
        window.SimulateInput(Touch(1, TouchPhase.Started, 30, 30));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(499));
        cx.RunUntilParked();
        Assert.Empty(view!.Log);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        cx.RunUntilParked();
        Assert.Equal(["long press Started 30"], view.Log);
        // Claimed: the touch continues as a long press and never taps.
        window.SimulateInput(Touch(1, TouchPhase.Moved, 32, 31));
        window.SimulateInput(Touch(1, TouchPhase.Ended, 32, 31));
        Assert.Equal(["long press Started 30", "long press Moved 32", "long press Ended 32"], view.Log);
    }

    [Fact]
    public void AnUnclaimedLongPressStillTapsAndAReleasedTouchCancelsTheTimer()
    {
        var cx = new TestAppContext(0);
        LongPressView? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new LongPressView { Claim = false }));
        window.SimulateInput(Touch(1, TouchPhase.Started, 30, 30));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(600));
        cx.RunUntilParked();
        window.SimulateInput(Touch(1, TouchPhase.Ended, 30, 30));
        Assert.Equal(["long press Started 30", "mouse up"], view!.Log);

        view.Log.Clear();
        window.SimulateInput(Touch(2, TouchPhase.Started, 40, 40));
        window.SimulateInput(Touch(2, TouchPhase.Ended, 40, 40));
        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        cx.RunUntilParked();
        Assert.Equal(["mouse up"], view.Log);
    }

    [Fact]
    public void TouchSampleReplayIsOffByDefaultAndForwardedToThePlatform()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new TouchView()));
        Assert.Equal(TouchSampleReplay.None, window.Window.TouchSampleReplay);
        window.Window.TouchSampleReplay = TouchSampleReplay.All;
        Assert.Equal(TouchSampleReplay.All, window.PlatformWindow.TouchSampleReplay);
    }

    private sealed class PinchView : IRender<PinchView>
    {
        public readonly List<string> Log = [];

        public IIntoElement Render(Window window, Context<PinchView> cx) =>
            Div().Size(Px(400))
                .Child(Div().WithId("zoom").W(Px(400)).H(Px(200)).OnPinch((e, _, _) => Log.Add($"pinch {e.Phase} {e.Delta} {e.Position.X.Value},{e.Position.Y.Value}"))
                    .OnClick((_, _, _) => Log.Add("click")));
    }

    [Fact]
    public void TwoFingersPinchOnlyWhenTouchPinchIsEnabled()
    {
        var cx = new TestAppContext(0);
        PinchView? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new PinchView()));
        // Off by default, as in Rust: the second finger is ignored and the first still taps.
        Assert.False(window.Window.TouchPinchEnabled);
        window.SimulateInput(Touch(1, TouchPhase.Started, 100, 100));
        window.SimulateInput(Touch(2, TouchPhase.Started, 200, 100));
        window.SimulateInput(Touch(2, TouchPhase.Moved, 300, 100));
        window.SimulateInput(Touch(2, TouchPhase.Ended, 300, 100));
        window.SimulateInput(Touch(1, TouchPhase.Ended, 100, 100));
        Assert.Equal(["click"], view!.Log);

        view.Log.Clear();
        window.Window.TouchPinchEnabled = true;
        window.SimulateInput(Touch(3, TouchPhase.Started, 100, 100));
        window.SimulateInput(Touch(4, TouchPhase.Started, 200, 100));
        window.SimulateInput(Touch(4, TouchPhase.Moved, 300, 100));
        window.SimulateInput(Touch(3, TouchPhase.Ended, 100, 100));
        window.SimulateInput(Touch(4, TouchPhase.Ended, 300, 100));
        Assert.Equal(["pinch Started 0 150,100", "pinch Moved 1 200,100", "pinch Ended 0 200,100"], view.Log);
    }

    [Fact]
    public void PinchesReachTheirElementWhenTouchHoverKeepsHoverOnTappedElements()
    {
        var cx = new TestAppContext(0);
        PinchView? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new PinchView()));
        window.Window.TouchPinchEnabled = true;
        window.Window.TouchHover = TouchHover.TappedElements;
        window.SimulateInput(Touch(1, TouchPhase.Started, 100, 100));
        window.SimulateInput(Touch(2, TouchPhase.Started, 200, 100));
        window.SimulateInput(Touch(2, TouchPhase.Moved, 300, 100));
        window.SimulateInput(Touch(1, TouchPhase.Ended, 100, 100));
        Assert.Equal(["pinch Started 0 150,100", "pinch Moved 1 200,100", "pinch Ended 0 200,100"], view!.Log);
    }

    private sealed class ScrollView : IRender<ScrollView>
    {
        public readonly ScrollHandle Handle = new();

        public IIntoElement Render(Window window, Context<ScrollView> cx) =>
            Div().Size(Px(400)).Child(Div().WithId("rows").W(Px(100)).H(Px(100)).Flex().FlexCol().OverflowYScroll().TrackScroll(Handle)
                .Children(Enumerable.Range(0, 20).Select(i => Div().H(Px(50)).Flex().FlexShrink0().Child($"{i}"))));
    }

    [Fact]
    public void APanScrollsTheContainerItStartedOnAndAFlingKeepsGoingOnFrames()
    {
        var cx = new TestAppContext(0);
        ScrollView? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new ScrollView()));
        window.SimulateInput(Touch(1, TouchPhase.Started, 50, 90));
        cx.AdvanceClock(TimeSpan.FromMilliseconds(16));
        window.SimulateInput(Touch(1, TouchPhase.Moved, 50, 70));
        window.DrawIfDirty();
        // 20 px up, less the 8 px slop: the content scrolls 12 px.
        Assert.Equal(-12, view!.Handle.Offset.Y.Value, 3);
        for (int step = 1; step <= 3; step++)
        {
            cx.AdvanceClock(TimeSpan.FromMilliseconds(16));
            window.SimulateInput(Touch(1, TouchPhase.Moved, 50, 70 - step * 20));
        }
        cx.AdvanceClock(TimeSpan.FromMilliseconds(8));
        window.SimulateInput(Touch(1, TouchPhase.Ended, 50, 10));
        window.DrawIfDirty();
        float released = view.Handle.Offset.Y.Value;
        Assert.Equal(-72, released, 3);
        // Momentum advances on each frame after the release.
        for (int frame = 0; frame < 5; frame++)
        {
            cx.AdvanceClock(TimeSpan.FromMilliseconds(16));
            window.DrawIfDirty();
        }
        Assert.True(view.Handle.Offset.Y.Value < released, $"momentum moved the content further ({view.Handle.Offset.Y.Value} vs {released})");
    }
}
