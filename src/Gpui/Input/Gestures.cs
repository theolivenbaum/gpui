namespace Gpui;

/// <summary>
/// How free scrolling decelerates after a fling (Rust's <c>ScrollPhysics</c>). Deceleration only: bouncing, edge glow
/// and clamping are the scroll container's policy.
/// </summary>
public abstract record ScrollPhysics
{
    private ScrollPhysics()
    {
    }

    /// <summary>Exponential velocity decay, <c>UIScrollView</c>'s model: <c>velocity(t) = v₀ · decay_per_msᵐˢ</c>.</summary>
    /// <param name="DecayPerMs">Per-millisecond decay factor; <c>UIScrollView</c>'s normal deceleration rate is 0.998.</param>
    public sealed record Exponential(float DecayPerMs) : ScrollPhysics;

    /// <summary>
    /// The friction spline of Android's <c>OverScroller</c> (transcribed from AOSP's <c>SplineOverScroller</c>,
    /// Apache-2.0): fling duration and distance follow a logarithmic deceleration law, progress a cubic-Bezier ease-out.
    /// </summary>
    /// <param name="Friction">The scroll friction; <c>ViewConfiguration.getScrollFriction()</c> is 0.015.</param>
    /// <param name="PixelsPerInch">Pixels per physical inch in the coordinate space the fling runs in.</param>
    public sealed record FrictionSpline(float Friction, float PixelsPerInch) : ScrollPhysics;

    /// <summary>iOS scroll feel: <c>UIScrollView</c>'s normal deceleration rate.</summary>
    public static ScrollPhysics Ios { get; } = new Exponential(0.998f);

    /// <summary>
    /// Android scroll feel: <c>OverScroller</c> with stock friction at Android's nominal 160 density-independent pixels
    /// per inch, for flings in logical pixels.
    /// </summary>
    public static ScrollPhysics Android { get; } = new FrictionSpline(0.015f, 160f);

    /// <summary>How long a fling released at <paramref name="speed"/> pixels per second coasts.</summary>
    internal TimeSpan FlingDuration(float speed)
    {
        switch (this)
        {
            case Exponential exponential:
                if (speed <= TouchGestureRecognizer.MomentumStopVelocity)
                {
                    return TimeSpan.Zero;
                }
                float milliseconds = MathF.Log(TouchGestureRecognizer.MomentumStopVelocity / speed) / MathF.Log(exponential.DecayPerMs);
                return TimeSpan.FromSeconds(milliseconds / 1000f);
            case FrictionSpline spline:
                if (speed <= 0)
                {
                    return TimeSpan.Zero;
                }
                double deceleration = FrictionSplineModel.Deceleration(speed, spline.Friction, spline.PixelsPerInch);
                return TimeSpan.FromSeconds(Math.Exp(deceleration / (FrictionSplineModel.DecelerationRate - 1)));
            default:
                throw new InvalidOperationException("unknown scroll physics");
        }
    }

    /// <summary>
    /// Distance travelled <paramref name="elapsed"/> into a fling released at <paramref name="speed"/> pixels per second,
    /// in closed form so the trajectory doesn't depend on tick timing.
    /// </summary>
    internal float FlingDistance(float speed, TimeSpan elapsed)
    {
        TimeSpan duration = FlingDuration(speed);
        if (duration == TimeSpan.Zero)
        {
            return 0;
        }
        if (elapsed > duration)
        {
            elapsed = duration;
        }
        switch (this)
        {
            case Exponential exponential:
            {
                // ∫₀ᵗ v₀·kᵐˢ dms, with the speed in pixels per millisecond.
                float milliseconds = (float)elapsed.TotalSeconds * 1000f;
                return speed / 1000f * (MathF.Pow(exponential.DecayPerMs, milliseconds) - 1f) / MathF.Log(exponential.DecayPerMs);
            }
            case FrictionSpline spline:
            {
                double deceleration = FrictionSplineModel.Deceleration(speed, spline.Friction, spline.PixelsPerInch);
                double rate = FrictionSplineModel.DecelerationRate;
                double totalDistance = spline.Friction * FrictionSplineModel.PhysicalCoefficient(spline.PixelsPerInch)
                    * Math.Exp(rate / (rate - 1) * deceleration);
                double progress = elapsed.TotalSeconds / duration.TotalSeconds;
                return (float)totalDistance * FrictionSplineModel.DistanceCoefficient((float)progress);
            }
            default:
                throw new InvalidOperationException("unknown scroll physics");
        }
    }
}

/// <summary>The fling model of AOSP's <c>OverScroller.SplineOverScroller</c> (Apache-2.0), as Rust transcribes it.</summary>
internal static class FrictionSplineModel
{
    private const int Samples = 100;
    private const float Inflexion = 0.35f;
    private const float StartTension = 0.5f;
    private const float EndTension = 1.0f;
    private const float P1 = StartTension * Inflexion;
    private const float P2 = 1.0f - EndTension * (1.0f - Inflexion);

    /// <summary>Android's <c>DECELERATION_RATE</c>: <c>ln(0.78) / ln(0.9)</c>.</summary>
    public static readonly double DecelerationRate = Math.Log(0.78) / Math.Log(0.9);

    /// <summary><c>SPLINE_POSITION</c>: fractional fling distance at 101 evenly spaced fractions of the duration.</summary>
    public static readonly float[] SplinePosition = BuildSplinePosition();

    private static float[] BuildSplinePosition()
    {
        var positions = new float[Samples + 1];
        float xMin = 0;
        for (int i = 0; i < Samples; i++)
        {
            float alpha = i / (float)Samples;
            float xMax = 1;
            float x, coefficient;
            while (true)
            {
                x = xMin + (xMax - xMin) / 2;
                coefficient = 3 * x * (1 - x);
                float time = coefficient * ((1 - x) * P1 + x * P2) + x * x * x;
                if (MathF.Abs(time - alpha) < 1e-5f)
                {
                    break;
                }
                if (time > alpha)
                {
                    xMax = x;
                }
                else
                {
                    xMin = x;
                }
            }
            positions[i] = coefficient * ((1 - x) * StartTension + x) + x * x * x;
        }
        positions[Samples] = 1;
        return positions;
    }

    /// <summary>AOSP's <c>mPhysicalCoeff</c>: gravity in pixels times an empirical tuning factor.</summary>
    public static double PhysicalCoefficient(float pixelsPerInch) => 9.80665 * 39.37 * pixelsPerInch * 0.84;

    /// <summary>AOSP's <c>getSplineDeceleration</c>.</summary>
    public static double Deceleration(float speed, float friction, float pixelsPerInch) =>
        Math.Log(Inflexion * (double)speed / (friction * PhysicalCoefficient(pixelsPerInch)));

    /// <summary>The fraction of the fling's distance covered at fraction <paramref name="time"/> of its duration.</summary>
    public static float DistanceCoefficient(float time)
    {
        if (time >= 1)
        {
            return 1;
        }
        int index = Math.Min((int)(Samples * time), Samples - 1);
        float timeLower = index / (float)Samples;
        float timeUpper = (index + 1) / (float)Samples;
        float distanceLower = SplinePosition[index];
        float distanceUpper = SplinePosition[index + 1];
        float velocityCoefficient = (distanceUpper - distanceLower) / (timeUpper - timeLower);
        return distanceLower + (time - timeLower) * velocityCoefficient;
    }
}

/// <summary>
/// Feel constants for GPUI's portable gesture recognizers (Rust's <c>GestureTuning</c>), defaulting to GPUI's own
/// iOS-flavored values.
/// </summary>
/// <param name="TouchSlop">How far a touch may travel before it stops being a potential tap and becomes a pan or drag.</param>
/// <param name="MultiTapInterval">The longest interval between taps that still counts them together.</param>
/// <param name="MultiTapSlop">The farthest apart taps may be and still count together.</param>
/// <param name="LongPressDuration">How long a touch must stay within <paramref name="TouchSlop"/> to be a long press.</param>
/// <param name="ScrollPhysics">How scroll momentum decelerates after a fling.</param>
/// <param name="MinFlingVelocity">The slowest release, in pixels per second, that starts momentum.</param>
public sealed record GestureTuning(
    Pixels TouchSlop,
    TimeSpan MultiTapInterval,
    Pixels MultiTapSlop,
    TimeSpan LongPressDuration,
    ScrollPhysics ScrollPhysics,
    float MinFlingVelocity)
{
    /// <summary>GPUI's defaults: 8 px slop, 400 ms and 16 px between taps, 500 ms long press, iOS physics, 50 px/s.</summary>
    public static GestureTuning Default { get; } = new(
        new Pixels(8), TimeSpan.FromMilliseconds(400), new Pixels(16), TimeSpan.FromMilliseconds(500), ScrollPhysics.Ios, 50f);
}

/// <summary>Which gestures a platform recognizes natively instead of GPUI's portable recognizers (Rust's <c>GestureKinds</c>).</summary>
[Flags]
public enum GestureKinds : byte
{
    None = 0,
    /// <summary>Taps and multi-taps.</summary>
    Tap = 1 << 0,
    /// <summary>Long presses (<see cref="LongPressEvent"/>).</summary>
    LongPress = 1 << 1,
    /// <summary>Pans, with fling momentum.</summary>
    Pan = 1 << 2,
    /// <summary>Pinch to zoom.</summary>
    Pinch = 1 << 3,
    All = Tap | LongPress | Pan | Pinch,
}

/// <summary>A platform's gesture recognition services (Rust's <c>PlatformGestures</c>), from <see cref="IPlatform.Gestures"/>.</summary>
public interface IPlatformGestures
{
    /// <summary>Feel constants for the portable recognizers on this platform.</summary>
    GestureTuning Tuning => GestureTuning.Default;

    /// <summary>The gestures this platform recognizes natively.</summary>
    GestureKinds NativeRecognizers => GestureKinds.None;

    /// <summary>
    /// Port-only: whether windows on this platform start with <see cref="Window.TouchPinchEnabled"/> on, so a second
    /// finger turns a touch into a pinch recognized by GPUI's portable recognizer. Off by default, as in Rust (whose
    /// recognizer ignores other fingers); Android turns it on.
    /// </summary>
    bool TouchPinchEnabledByDefault => false;
}

/// <summary>A semantic event recognized from raw touches, dispatched through the window's input paths.</summary>
internal abstract record RecognizedTouchGesture
{
    private RecognizedTouchGesture()
    {
    }

    /// <summary>One step of a pan or of its momentum, delivered to scroll listeners at the pan's start.</summary>
    public sealed record Scroll(ScrollWheelEvent Event) : RecognizedTouchGesture;

    /// <summary>A tap, delivered as a synthesized left mouse press and release.</summary>
    public sealed record Tap(MouseDownEvent Down, MouseUpEvent Up) : RecognizedTouchGesture;

    public sealed record TouchDrag(TouchDragEvent Event) : RecognizedTouchGesture;

    public sealed record LongPress(LongPressEvent Event) : RecognizedTouchGesture;

    /// <summary>Port-only: one step of a two-finger pinch (<see cref="TouchGestureRecognizer.PinchEnabled"/>).</summary>
    public sealed record Pinch(PinchEvent Event) : RecognizedTouchGesture;
}

/// <summary>
/// GPUI's portable recognizer behind raw touch input (Rust's <c>TouchGestureRecognizer</c>): it follows one touch at a
/// time and resolves it into a tap, a pan (continuing into momentum when it lifts at speed; the window drives that with
/// <see cref="TickMomentum"/>), a long press or a touch drag. Taps are synthesized mouse presses, so every mouse-driven
/// behavior works on touch. Other touches are ignored while one is tracked, as in Rust, unless the port-only
/// <see cref="PinchEnabled"/> is on: then a second finger that lands while the first is still unclaimed (pending, panning
/// or catching a fling) cancels what the first began and the two pinch until either lifts. Times are on the dispatcher's
/// clock, passed in, so tests drive it deterministically.
/// </summary>
internal sealed class TouchGestureRecognizer(GestureTuning tuning)
{
    /// <summary>Ceiling on recognized fling velocity, in pixels per second (Flutter's <c>kMaxFlingVelocity</c>).</summary>
    internal const float MaxFlingVelocity = 8000f;

    /// <summary>Momentum below this speed (px/s) is imperceptible; the exponential model ends the fling there.</summary>
    internal const float MomentumStopVelocity = 10f;

    /// <summary>How far back the release-velocity estimate looks.</summary>
    internal static readonly TimeSpan VelocityWindow = TimeSpan.FromMilliseconds(100);

    /// <summary>A pause between samples longer than this means the finger stopped (Flutter's <c>kAssumePointerMoveStoppedMilliseconds</c>).</summary>
    internal static readonly TimeSpan VelocityAssumeStoppedGap = TimeSpan.FromMilliseconds(40);

    internal const int VelocityMaxSamples = 20;

    private enum Kind : byte
    {
        Idle,
        /// <summary>Still within the slop of where it started: can still become a tap or a pan.</summary>
        Pending,
        /// <summary>Past the slop: a pan until it ends.</summary>
        Panning,
        /// <summary>Caught a fling: a pan from its first pixel, never a tap, with an axis of its own.</summary>
        Caught,
        LongPressing,
        TouchDragging,
        /// <summary>Port-only: two fingers pinching (the tracked touch and <see cref="_pinchPartner"/>).</summary>
        Pinching,
    }

    private sealed class ActiveTouch(TouchId id, Point<Pixels> start)
    {
        public TouchId Id { get; } = id;
        public Point<Pixels> StartPosition { get; } = start;
        /// <summary>The latest raw position.</summary>
        public Point<Pixels> LastPosition { get; set; } = start;
        /// <summary>Where pan output has scrolled to (may run ahead of the raw touch by its prediction).</summary>
        public Point<Pixels> EmittedPosition { get; set; } = start;
        /// <summary>Kept across stationary samples so prediction corrections can't reverse a pan.</summary>
        public Point<Pixels> LastMovement { get; set; }
        public VelocityTracker Velocity { get; } = new();
    }

    private sealed record CompletedTap(Point<Pixels> Position, TimeSpan Time, int Count);

    /// <summary>A fling in progress: a closed-form curve of elapsed time, so ticks are frame-rate independent.</summary>
    private sealed class Momentum
    {
        public Point<Pixels> Position;
        public float DirectionX;
        public float DirectionY;
        public float Speed;
        public TimeSpan StartedAt;
        public TimeSpan Duration;
        public float EmittedDistance;
    }

    private readonly GestureTuning _tuning = tuning;
    private Kind _kind;
    private ActiveTouch? _touch;
    private Axis _axis;
    private TimeSpan _deadline;
    private bool _longPressOffered;
    private bool _touchDragOffered;
    private Momentum? _momentum;
    private CompletedTap? _lastTap;
    private TouchId _pinchPartner;
    private Point<Pixels> _pinchFirst;
    private Point<Pixels> _pinchSecond;
    private float _pinchDistance;

    public GestureTuning Tuning => _tuning;

    /// <summary>
    /// Port-only: whether a second finger turns the tracked touch into a pinch (<see cref="RecognizedTouchGesture.Pinch"/>).
    /// Off by default, as Rust's recognizer, which has no pinch and ignores other fingers.
    /// </summary>
    public bool PinchEnabled { get; set; }

    public bool HasMomentum => _momentum is not null;

    private void SetIdle()
    {
        _kind = Kind.Idle;
        _touch = null;
    }

    /// <summary>Feeds one raw touch at dispatch time <paramref name="now"/>; returns what it recognized, in order.</summary>
    public List<RecognizedTouchGesture> HandleEvent(TouchEvent touchEvent, TimeSpan now)
    {
        var recognized = new List<RecognizedTouchGesture>(2);
        HandleEvent(touchEvent, now, recognized);
        return recognized;
    }

    /// <summary>Like <see cref="HandleEvent(TouchEvent, TimeSpan)"/>, appending to <paramref name="recognized"/> (the window reuses one list).</summary>
    public void HandleEvent(TouchEvent e, TimeSpan now, List<RecognizedTouchGesture> recognized)
    {
        // The sample time is the platform's, clamped so a skewed clock can't put it in the future; the rest of the state
        // machine (long-press deadlines, tap timing, momentum start) runs on dispatch time.
        TimeSpan sampledAt = e.Timestamp is { } timestamp && timestamp < now ? timestamp : now;
        bool owns = _touch is { } current && current.Id == e.Id;
        if (_kind == Kind.Pinching && (owns || e.Id == _pinchPartner))
        {
            Pinch(e, owns, recognized);
            return;
        }
        switch (e.Phase)
        {
            case TouchPhase.Started:
            {
                bool caughtFling = false;
                if (_momentum is { } momentum)
                {
                    _momentum = null;
                    recognized.Add(new RecognizedTouchGesture.Scroll(ScrollEvent(momentum.Position, default, TouchPhase.Ended)));
                    caughtFling = true;
                }
                if (_kind == Kind.Idle)
                {
                    var touch = new ActiveTouch(e.Id, e.Position);
                    touch.Velocity.Push(sampledAt, e.Position);
                    _touch = touch;
                    if (caughtFling)
                    {
                        // A touch that catches a fling drags from the first pixel (waiting out the slop would freeze the
                        // content, then jump) and is never a tap; its first movement picks its axis.
                        recognized.Add(new RecognizedTouchGesture.Scroll(ScrollEvent(touch.StartPosition, default, TouchPhase.Started)));
                        _kind = Kind.Caught;
                    }
                    else
                    {
                        _kind = Kind.Pending;
                        _deadline = now + _tuning.LongPressDuration;
                        _longPressOffered = false;
                        _touchDragOffered = false;
                    }
                }
                else if (PinchEnabled && _kind is Kind.Pending or Kind.Panning or Kind.Caught && !owns)
                {
                    StartPinch(e, recognized);
                }
                break;
            }
            case TouchPhase.Moved when owns:
                Moved(e, now, sampledAt, recognized);
                break;
            case TouchPhase.Ended when owns:
                Ended(e, now, sampledAt, recognized);
                break;
            case TouchPhase.Cancelled when owns:
                Cancelled(e, recognized);
                break;
            case TouchPhase.Moved or TouchPhase.Ended or TouchPhase.Cancelled:
                break;
        }
    }

    private void Moved(TouchEvent e, TimeSpan now, TimeSpan sampledAt, List<RecognizedTouchGesture> recognized)
    {
        ActiveTouch touch = _touch!;
        switch (_kind)
        {
            case Kind.Pending:
            {
                touch.Velocity.Push(sampledAt, e.Position);
                touch.LastPosition = e.Position;
                Point<Pixels> accumulated = e.Position - touch.StartPosition;
                if (accumulated.Magnitude() > _tuning.TouchSlop.Value)
                {
                    Point<Pixels> target = e.PredictedPosition ?? e.Position;
                    Axis axis = DominantAxis(accumulated);
                    Point<Pixels> delta = LockToAxis(target - touch.StartPosition, axis);
                    touch.LastMovement = LockToAxis(accumulated, axis);
                    if (MovementsOppose(delta, touch.LastMovement))
                    {
                        target = e.Position;
                        delta = LockToAxis(accumulated, axis);
                    }
                    touch.EmittedPosition = target;
                    // The first step carries only the movement beyond the slop (as Android's scroll views do), so the
                    // content doesn't jump by the slop; later steps are measured from EmittedPosition.
                    delta = new Point<Pixels>(BeyondSlop(delta.X, _tuning.TouchSlop), BeyondSlop(delta.Y, _tuning.TouchSlop));
                    recognized.Add(new RecognizedTouchGesture.Scroll(ScrollEvent(touch.StartPosition, delta, TouchPhase.Started)));
                    _kind = Kind.Panning;
                    _axis = axis;
                }
                break;
            }
            case Kind.Caught:
            {
                Point<Pixels> accumulated = e.Position - touch.StartPosition;
                if (accumulated != default)
                {
                    // The first movement picks the axis; from here on it is an ordinary pan.
                    _kind = Kind.Panning;
                    _axis = DominantAxis(accumulated);
                    Moved(e, now, sampledAt, recognized);
                }
                break;
            }
            case Kind.Panning:
            {
                Point<Pixels> rawDelta = LockToAxis(e.Position - touch.LastPosition, _axis);
                if (rawDelta != default)
                {
                    touch.LastMovement = rawDelta;
                }
                touch.Velocity.Push(sampledAt, e.Position);
                touch.LastPosition = e.Position;
                Point<Pixels> target = e.PredictedPosition ?? e.Position;
                Point<Pixels> delta = LockToAxis(target - touch.EmittedPosition, _axis);
                // Prediction error must not reverse content while the raw touch still advances; fall back to the raw
                // position, so a real reversal stays responsive.
                if (MovementsOppose(delta, touch.LastMovement))
                {
                    target = e.Position;
                    delta = LockToAxis(target - touch.EmittedPosition, _axis);
                    if (MovementsOppose(delta, touch.LastMovement))
                    {
                        target = touch.EmittedPosition;
                        delta = default;
                    }
                }
                touch.EmittedPosition = target;
                recognized.Add(new RecognizedTouchGesture.Scroll(ScrollEvent(touch.StartPosition, delta, TouchPhase.Moved)));
                break;
            }
            case Kind.LongPressing:
                touch.LastPosition = e.Position;
                recognized.Add(new RecognizedTouchGesture.LongPress(new LongPressEvent(TouchPhase.Moved, touch.StartPosition, e.Position)));
                break;
            case Kind.TouchDragging:
                touch.LastPosition = e.Position;
                recognized.Add(new RecognizedTouchGesture.TouchDrag(new TouchDragEvent(TouchPhase.Moved, touch.StartPosition, e.Position)));
                break;
            case Kind.Idle or Kind.Pinching:
                break;
        }
    }

    /// <summary>A second finger landed on an unclaimed touch: unwind what the first began and start pinching.</summary>
    private void StartPinch(TouchEvent second, List<RecognizedTouchGesture> recognized)
    {
        ActiveTouch touch = _touch!;
        if (_kind is Kind.Panning or Kind.Caught)
        {
            recognized.Add(new RecognizedTouchGesture.Scroll(ScrollEvent(touch.StartPosition, default, TouchPhase.Cancelled)));
        }
        _kind = Kind.Pinching;
        _pinchPartner = second.Id;
        _pinchFirst = touch.LastPosition;
        _pinchSecond = second.Position;
        _pinchDistance = Distance(_pinchFirst, _pinchSecond);
        recognized.Add(new RecognizedTouchGesture.Pinch(new PinchEvent(Midpoint(_pinchFirst, _pinchSecond), 0, Modifiers.None, TouchPhase.Started)));
    }

    /// <summary>
    /// A pinching finger moved or lifted: each change of the fingers' distance is a step whose delta is the scale change
    /// since the last one (<c>distance / previous - 1</c>, like a trackpad's magnification); either finger lifting ends it,
    /// and the other is ignored until it lifts too.
    /// </summary>
    private void Pinch(TouchEvent e, bool first, List<RecognizedTouchGesture> recognized)
    {
        if (first)
        {
            _pinchFirst = e.Position;
        }
        else
        {
            _pinchSecond = e.Position;
        }
        Point<Pixels> center = Midpoint(_pinchFirst, _pinchSecond);
        switch (e.Phase)
        {
            case TouchPhase.Moved:
            {
                float distance = Distance(_pinchFirst, _pinchSecond);
                if (_pinchDistance > 0 && distance > 0 && distance != _pinchDistance)
                {
                    recognized.Add(new RecognizedTouchGesture.Pinch(new PinchEvent(center, (distance / _pinchDistance) - 1, Modifiers.None, TouchPhase.Moved)));
                }
                _pinchDistance = distance;
                break;
            }
            case TouchPhase.Ended or TouchPhase.Cancelled:
                SetIdle();
                recognized.Add(new RecognizedTouchGesture.Pinch(new PinchEvent(center, 0, Modifiers.None, TouchPhase.Ended)));
                break;
            case TouchPhase.Started:
                break;
        }
    }

    private static float Distance(Point<Pixels> a, Point<Pixels> b) => (a - b).Magnitude();

    private static Point<Pixels> Midpoint(Point<Pixels> a, Point<Pixels> b) => new((a.X.Value + b.X.Value) / 2, (a.Y.Value + b.Y.Value) / 2);

    private void Ended(TouchEvent e, TimeSpan now, TimeSpan sampledAt, List<RecognizedTouchGesture> recognized)
    {
        ActiveTouch touch = _touch!;
        Kind kind = _kind;
        SetIdle();
        switch (kind)
        {
            case Kind.Pending:
            {
                int count = _lastTap is { } tap
                    && now - tap.Time <= _tuning.MultiTapInterval
                    && (e.Position - tap.Position).Magnitude() <= _tuning.MultiTapSlop.Value
                    ? tap.Count + 1
                    : 1;
                _lastTap = new CompletedTap(e.Position, now, count);
                recognized.Add(new RecognizedTouchGesture.Tap(
                    new MouseDownEvent(MouseButton.Left, e.Position, Modifiers.None, count),
                    new MouseUpEvent(MouseButton.Left, e.Position, Modifiers.None, count)));
                break;
            }
            case Kind.Caught:
                // Never moved: the content it stopped stays where it is.
                recognized.Add(new RecognizedTouchGesture.Scroll(ScrollEvent(touch.StartPosition, default, TouchPhase.Ended)));
                break;
            case Kind.Panning:
            {
                // The release adds no velocity sample (it usually repeats the last position later, diluting the
                // estimate), but a release long after the last movement means the finger had stopped: no fling.
                bool fingerStopped = touch.Velocity.LatestSampleTime is not { } latest || sampledAt - latest > VelocityAssumeStoppedGap;
                (float vx, float vy) = fingerStopped ? (0f, 0f) : touch.Velocity.Velocity();
                if (_axis == Axis.Vertical)
                {
                    vx = 0;
                }
                else
                {
                    vy = 0;
                }
                float speed = MathF.Sqrt(vx * vx + vy * vy);
                Point<Pixels> releaseDelta = LockToAxis(e.Position - touch.EmittedPosition, _axis);
                if (speed >= _tuning.MinFlingVelocity)
                {
                    float dx = vx / speed, dy = vy / speed;
                    speed = MathF.Min(speed, MaxFlingVelocity);
                    TimeSpan duration = _tuning.ScrollPhysics.FlingDuration(speed);
                    if (duration != TimeSpan.Zero)
                    {
                        float totalDistance = _tuning.ScrollPhysics.FlingDistance(speed, duration);
                        // Prediction may have left the content ahead of the release: fold that correction into the
                        // fling (start its curve advanced by the overshoot) instead of snapping back as it launches.
                        float overshoot = -(releaseDelta.X.Value * dx + releaseDelta.Y.Value * dy);
                        float emitted = 0;
                        if (overshoot > 0 && overshoot < totalDistance)
                        {
                            releaseDelta += new Point<Pixels>(dx * overshoot, dy * overshoot);
                            emitted = overshoot;
                        }
                        _momentum = new Momentum
                        {
                            Position = touch.StartPosition,
                            DirectionX = dx,
                            DirectionY = dy,
                            Speed = speed,
                            StartedAt = now,
                            Duration = duration,
                            EmittedDistance = emitted,
                        };
                    }
                }
                recognized.Add(new RecognizedTouchGesture.Scroll(ScrollEvent(touch.StartPosition, releaseDelta, TouchPhase.Ended)));
                break;
            }
            case Kind.LongPressing:
                recognized.Add(new RecognizedTouchGesture.LongPress(new LongPressEvent(TouchPhase.Ended, touch.StartPosition, e.Position)));
                break;
            case Kind.TouchDragging:
                recognized.Add(new RecognizedTouchGesture.TouchDrag(new TouchDragEvent(TouchPhase.Ended, touch.StartPosition, e.Position)));
                break;
            case Kind.Idle or Kind.Pinching:
                break;
        }
    }

    private void Cancelled(TouchEvent e, List<RecognizedTouchGesture> recognized)
    {
        ActiveTouch touch = _touch!;
        Kind kind = _kind;
        SetIdle();
        switch (kind)
        {
            case Kind.Panning or Kind.Caught:
                recognized.Add(new RecognizedTouchGesture.Scroll(ScrollEvent(touch.StartPosition, default, TouchPhase.Cancelled)));
                break;
            case Kind.LongPressing:
                recognized.Add(new RecognizedTouchGesture.LongPress(new LongPressEvent(TouchPhase.Cancelled, touch.StartPosition, e.Position)));
                break;
            case Kind.TouchDragging:
                recognized.Add(new RecognizedTouchGesture.TouchDrag(new TouchDragEvent(TouchPhase.Cancelled, touch.StartPosition, e.Position)));
                break;
            case Kind.Pending or Kind.Idle or Kind.Pinching:
                break;
        }
    }

    /// <summary>The touch that may become a long press and how long until it does, if one is pending and not yet offered.</summary>
    public (TouchId Id, TimeSpan Remaining)? PendingLongPress(TimeSpan now) =>
        _kind == Kind.Pending && !_longPressOffered && _touch is { } touch
            ? (touch.Id, _deadline > now ? _deadline - now : TimeSpan.Zero)
            : null;

    /// <summary>The long press to offer listeners when the touch's timer fires; null if it is no longer pending.</summary>
    public RecognizedTouchGesture? OfferLongPress(TouchId id)
    {
        if (_kind != Kind.Pending || _touch is not { } touch || touch.Id != id || _longPressOffered)
        {
            return null;
        }
        _longPressOffered = true;
        return new RecognizedTouchGesture.LongPress(new LongPressEvent(TouchPhase.Started, touch.StartPosition, touch.LastPosition));
    }

    /// <summary>A listener claimed (or didn't claim) the offered long press.</summary>
    public void ResolveLongPress(bool claimed)
    {
        if (claimed && _kind == Kind.Pending && _longPressOffered)
        {
            _kind = Kind.LongPressing;
        }
    }

    /// <summary>The touch drag to offer listeners as the touch starts; null if it was offered already.</summary>
    public RecognizedTouchGesture? OfferTouchDrag(TouchId id)
    {
        if (_kind != Kind.Pending || _touch is not { } touch || touch.Id != id || _touchDragOffered)
        {
            return null;
        }
        _touchDragOffered = true;
        return new RecognizedTouchGesture.TouchDrag(new TouchDragEvent(TouchPhase.Started, touch.StartPosition, touch.LastPosition));
    }

    /// <summary>A listener claimed (or didn't claim) the offered touch drag.</summary>
    public void ResolveTouchDrag(bool claimed)
    {
        if (claimed && _kind == Kind.Pending && _touchDragOffered)
        {
            _kind = Kind.TouchDragging;
        }
    }

    /// <summary>
    /// Advances fling momentum to <paramref name="now"/>, returning the scroll step to dispatch, or null without
    /// momentum. The last step is <see cref="TouchPhase.Ended"/>.
    /// </summary>
    public RecognizedTouchGesture? TickMomentum(TimeSpan now)
    {
        if (_momentum is not { } momentum)
        {
            return null;
        }
        TimeSpan elapsed = now - momentum.StartedAt;
        float distance = _tuning.ScrollPhysics.FlingDistance(momentum.Speed, elapsed);
        // A prediction overshoot can start momentum ahead of its curve: hold until the curve catches up.
        float step = MathF.Max(distance - momentum.EmittedDistance, 0);
        momentum.EmittedDistance = MathF.Max(momentum.EmittedDistance, distance);
        var delta = new Point<Pixels>(momentum.DirectionX * step, momentum.DirectionY * step);
        if (elapsed >= momentum.Duration)
        {
            _momentum = null;
            return new RecognizedTouchGesture.Scroll(ScrollEvent(momentum.Position, delta, TouchPhase.Ended));
        }
        return new RecognizedTouchGesture.Scroll(ScrollEvent(momentum.Position, delta, TouchPhase.Moved));
    }

    private static ScrollWheelEvent ScrollEvent(Point<Pixels> position, Point<Pixels> delta, TouchPhase phase) =>
        new(position, ScrollDelta.FromPixels(delta), Modifiers.None, phase, ScrollSource.Touch);

    internal static Axis DominantAxis(Point<Pixels> delta) => MathF.Abs(delta.X.Value) <= MathF.Abs(delta.Y.Value) ? Axis.Vertical : Axis.Horizontal;

    internal static Point<Pixels> LockToAxis(Point<Pixels> delta, Axis axis) => axis switch
    {
        Axis.Vertical => delta with { X = Pixels.Zero },
        Axis.Horizontal => delta with { Y = Pixels.Zero },
    };

    internal static bool MovementsOppose(Point<Pixels> left, Point<Pixels> right) =>
        left.X.Value * right.X.Value + left.Y.Value * right.Y.Value < 0;

    /// <summary>What is left of <paramref name="movement"/> once <paramref name="slop"/> is taken off, keeping its sign.</summary>
    internal static Pixels BeyondSlop(Pixels movement, Pixels slop)
    {
        float beyond = MathF.Abs(movement.Value) - slop.Value;
        return beyond > 0 ? new Pixels(beyond * MathF.Sign(movement.Value)) : Pixels.Zero;
    }
}

/// <summary>Estimates the velocity a touch had at its newest sample (Rust's <c>VelocityTracker</c>).</summary>
internal sealed class VelocityTracker
{
    // A ring of the newest samples: _count of them, the newest at _head - 1.
    private readonly (TimeSpan Time, Point<Pixels> Position)[] _samples = new (TimeSpan, Point<Pixels>)[TouchGestureRecognizer.VelocityMaxSamples];
    private int _head;
    private int _count;

    /// <summary>Records a sample; a time before the newest sample's is taken as the newest's, so times never run backwards.</summary>
    public void Push(TimeSpan time, Point<Pixels> position)
    {
        if (LatestSampleTime is { } latest && time < latest)
        {
            time = latest;
        }
        _samples[_head] = (time, position);
        _head = (_head + 1) % _samples.Length;
        _count = Math.Min(_count + 1, _samples.Length);
    }

    /// <summary>The <paramref name="age"/>-th newest sample (0 is the newest).</summary>
    private (TimeSpan Time, Point<Pixels> Position) Newest(int age) => _samples[(_head - 1 - age + (2 * _samples.Length)) % _samples.Length];

    public TimeSpan? LatestSampleTime => _count > 0 ? Newest(0).Time : null;

    /// <summary>
    /// The velocity at the newest sample in pixels per second: a least-squares quadratic over the trailing
    /// <see cref="TouchGestureRecognizer.VelocityWindow"/>, differentiated at the newest sample (Flutter's tracker,
    /// Android's <c>lsq2</c>), so a flick still accelerating at lift-off isn't read as its average speed.
    /// </summary>
    public (float X, float Y) Velocity()
    {
        if (_count == 0)
        {
            return (0, 0);
        }
        Span<double> times = stackalloc double[TouchGestureRecognizer.VelocityMaxSamples];
        Span<double> horizontal = stackalloc double[TouchGestureRecognizer.VelocityMaxSamples];
        Span<double> vertical = stackalloc double[TouchGestureRecognizer.VelocityMaxSamples];
        TimeSpan newestTime = Newest(0).Time;
        TimeSpan previous = newestTime;
        int n = 0;
        for (int i = 0; i < _count; i++)
        {
            (TimeSpan time, Point<Pixels> position) = Newest(i);
            TimeSpan age = newestTime - time;
            if (age > TouchGestureRecognizer.VelocityWindow || previous - time > TouchGestureRecognizer.VelocityAssumeStoppedGap)
            {
                break;
            }
            previous = time;
            times[n] = -age.TotalSeconds;
            horizontal[n] = position.X.Value;
            vertical[n] = position.Y.Value;
            n++;
        }
        times = times[..n];
        horizontal = horizontal[..n];
        vertical = vertical[..n];
        if (n < 3)
        {
            return (Endpoint(times, horizontal), Endpoint(times, vertical));
        }
        return (
            QuadraticVelocityAtNewest(times, horizontal) is { } x ? (float)x : Endpoint(times, horizontal),
            QuadraticVelocityAtNewest(times, vertical) is { } y ? (float)y : Endpoint(times, vertical));
    }

    private static float Endpoint(ReadOnlySpan<double> times, ReadOnlySpan<double> values)
    {
        double elapsed = times.Length > 0 ? -times[^1] : 0;
        if (elapsed <= double.Epsilon)
        {
            return 0;
        }
        return (float)(((values.Length > 0 ? values[0] : 0) - (values.Length > 0 ? values[^1] : 0)) / elapsed);
    }

    /// <summary>
    /// Least-squares fit of <c>value = a0 + a1·t + a2·t²</c>, returning <c>a1</c> (the velocity at t = 0, the newest
    /// sample); null when the samples are too degenerate to fit.
    /// </summary>
    internal static double? QuadraticVelocityAtNewest(ReadOnlySpan<double> times, ReadOnlySpan<double> values)
    {
        double count = times.Length;
        double t1 = 0, t2 = 0, t3 = 0, t4 = 0, v = 0, vt = 0, vt2 = 0;
        for (int i = 0; i < times.Length; i++)
        {
            double time = times[i], value = values[i], squared = time * time;
            t1 += time;
            t2 += squared;
            t3 += squared * time;
            t4 += squared * squared;
            v += value;
            vt += value * time;
            vt2 += value * squared;
        }
        // Cramer's rule on the 3×3 normal equations, solved for the linear coefficient only.
        double determinant = count * (t2 * t4 - t3 * t3) - t1 * (t1 * t4 - t3 * t2) + t2 * (t1 * t3 - t2 * t2);
        if (Math.Abs(determinant) < 1e-12)
        {
            return null;
        }
        double linear = count * (vt * t4 - t3 * vt2) - v * (t1 * t4 - t3 * t2) + t2 * (t1 * vt2 - vt * t2);
        return linear / determinant;
    }
}
