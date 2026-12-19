namespace Gpui.Tests;

/// <summary>
/// Spring animations, synced repeats, reduced motion and timed SVG transformations; ports of the
/// tests in Rust's <c>elements/animation.rs</c>, <c>spring.rs</c> and <c>elements/svg.rs</c>.
/// </summary>
public class AnimationTests
{
    private const float Epsilon = 1e-4f;

    /// <summary>Draws the next frame if the last one asked for it (Rust's <c>simulate_next_frame</c>); 1 if it drew.</summary>
    private static int SimulateNextFrame<T>(TestWindowHandle<T> window, TestAppContext cx) where T : class
    {
        cx.RunUntilParked();
        if (!window.Window.IsDirty)
        {
            return 0;
        }
        window.Window.Draw();
        cx.RunUntilParked();
        return 1;
    }

    private static void Update<T>(TestWindowHandle<T> window, TestAppContext cx, Action<T> update) where T : class
    {
        cx.Update(app => window.RootView.Update(app, (view, vcx) =>
        {
            update(view);
            vcx.Notify();
        }));
        cx.RunUntilParked();
        window.DrawIfDirty();
    }

    // ---- Springs in elements -------------------------------------------------------------------

    private sealed class SpringView : IRender<SpringView>
    {
        public float Target;
        public float? Initial;
        public SpringPlayback Playback;
        public readonly List<float> Values = [];

        public IIntoElement Render(Window window, Context<SpringView> cx)
        {
            SpringAnimation<Pixels> animation = SpringAnimation.New(new SpringConfig(100, 2, 1)).To(Px(Target)).WithEpsilon(0.01f).WithPlayback(Playback);
            if (Initial is { } initial)
            {
                animation = animation.From(Px(initial));
            }
            return Div().WithSpring("spring-animation", animation, (div, value) =>
            {
                Values.Add(value.Value);
                return div.Left(value);
            });
        }
    }

    private static (TestAppContext Cx, TestWindowHandle<SpringView> Window, SpringView View) OpenSpring(float target, float? initial = null, Action<App>? init = null)
    {
        var cx = new TestAppContext(0);
        if (init is not null)
        {
            cx.Update(init);
        }
        var view = new SpringView { Target = target, Initial = initial };
        TestWindowHandle<SpringView> window = cx.OpenWindow((_, app) => app.New(() => view), new Size<Pixels>(100, 100));
        cx.RunUntilParked();
        return (cx, window, view);
    }

    [Fact]
    public void SpringPreservesVelocityWhenRetargeted()
    {
        (TestAppContext cx, TestWindowHandle<SpringView> window, SpringView view) = OpenSpring(0);
        Assert.Equal([0f], view.Values);

        Update(window, cx, v => v.Target = 100);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(50));
        Assert.True(SimulateNextFrame(window, cx) > 0);
        float before = view.Values[^1];
        Assert.InRange(before, 0.0001f, 99.999f);

        // Heading back to 0, the spring still carries its velocity toward 100 for a moment.
        Update(window, cx, v => v.Target = 0);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(5));
        Assert.True(SimulateNextFrame(window, cx) > 0);
        Assert.True(view.Values[^1] > before, $"{view.Values[^1]} should exceed {before}");
    }

    [Fact]
    public void PausedSpringResumesWithItsVelocity()
    {
        (TestAppContext cx, TestWindowHandle<SpringView> window, SpringView view) = OpenSpring(0);
        Update(window, cx, v => v.Target = 100);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(50));
        Assert.True(SimulateNextFrame(window, cx) > 0);

        Update(window, cx, v =>
        {
            v.Target = 0;
            v.Playback = SpringPlayback.Paused;
        });
        float paused = view.Values[^1];
        cx.AdvanceClock(TimeSpan.FromMilliseconds(500));
        window.Refresh();
        Assert.Equal(paused, view.Values[^1]);
        Assert.Equal(0, SimulateNextFrame(window, cx));

        Update(window, cx, v => v.Playback = SpringPlayback.Running);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(5));
        Assert.True(SimulateNextFrame(window, cx) > 0);
        Assert.True(view.Values[^1] > paused);
    }

    [Fact]
    public void StoppedSpringResumesWithoutVelocity()
    {
        (TestAppContext cx, TestWindowHandle<SpringView> window, SpringView view) = OpenSpring(0);
        Update(window, cx, v => v.Target = 1_000_000);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(50));
        Assert.True(SimulateNextFrame(window, cx) > 0);

        Update(window, cx, v =>
        {
            v.Target = 0;
            v.Playback = SpringPlayback.Stopped;
        });
        float stopped = view.Values[^1];
        cx.AdvanceClock(TimeSpan.FromMilliseconds(500));
        window.Refresh();
        Assert.Equal(stopped, view.Values[^1]);
        Assert.Equal(0, SimulateNextFrame(window, cx));

        // Running again at its own position, with no velocity left, it is already settled.
        Update(window, cx, v =>
        {
            v.Target = stopped;
            v.Playback = SpringPlayback.Running;
        });
        Assert.Equal(stopped, view.Values[^1]);
        Assert.Equal(0, SimulateNextFrame(window, cx));
    }

    [Fact]
    public void CancelledAndCompletedSpringsResolveTheirEndpoints()
    {
        (TestAppContext cx, TestWindowHandle<SpringView> window, SpringView view) = OpenSpring(100, initial: 20);
        Assert.Equal(20f, view.Values[0]);

        cx.AdvanceClock(TimeSpan.FromMilliseconds(50));
        Assert.True(SimulateNextFrame(window, cx) > 0);
        Assert.True(view.Values[^1] > 20);

        Update(window, cx, v => v.Playback = SpringPlayback.Cancelled);
        Assert.Equal(20f, view.Values[^1]);
        Assert.Equal(0, SimulateNextFrame(window, cx));

        Update(window, cx, v => v.Playback = SpringPlayback.Completed);
        Assert.Equal(100f, view.Values[^1]);
        Assert.Equal(0, SimulateNextFrame(window, cx));
    }

    [Fact]
    public void SpringRespectsReducedMotion()
    {
        (TestAppContext cx, TestWindowHandle<SpringView> window, SpringView view) = OpenSpring(100, initial: 0, init: app => app.SetReduceMotion(true));
        Assert.Equal([100f], view.Values);
        Assert.Equal(0, SimulateNextFrame(window, cx));
    }

    [Fact]
    public void SpringSettlesAndStopsRequestingFrames()
    {
        (TestAppContext cx, TestWindowHandle<SpringView> window, SpringView view) = OpenSpring(50, initial: 0);
        int frames = 0;
        while (SimulateNextFrame(window, cx) > 0)
        {
            cx.AdvanceClock(TimeSpan.FromMilliseconds(16));
            Assert.True(++frames < 1000, "the spring never settled");
        }
        Assert.Equal(50f, view.Values[^1]);
    }

    // ---- Synced repeats and reduced motion -----------------------------------------------------

    private sealed class DeltasView(Animation[] animations) : IRender<DeltasView>
    {
        public readonly List<float> Deltas = [];
        public readonly List<float> SecondDeltas = [];
        public bool ShowSecond;

        public IIntoElement Render(Window window, Context<DeltasView> cx)
        {
            Div root = Div().SizeFull().Child(Div().WithAnimations("first", animations, (div, _, delta) =>
            {
                Deltas.Add(delta);
                return div;
            }));
            if (ShowSecond)
            {
                root = root.Child(Div().WithAnimations("second", animations, (div, _, delta) =>
                {
                    SecondDeltas.Add(delta);
                    return div;
                }));
            }
            return root;
        }
    }

    private static (TestAppContext Cx, TestWindowHandle<DeltasView> Window, DeltasView View) OpenDeltas(Animation[] animations, Action<TestAppContext>? before = null)
    {
        var cx = new TestAppContext(0);
        before?.Invoke(cx);
        var view = new DeltasView(animations);
        TestWindowHandle<DeltasView> window = cx.OpenWindow((_, app) => app.New(() => view), new Size<Pixels>(100, 100));
        cx.RunUntilParked();
        return (cx, window, view);
    }

    private static Animation OneSecond => new(TimeSpan.FromSeconds(1));

    [Fact]
    public void SyncedAnimationsShareTheirPhaseAcrossElements()
    {
        (TestAppContext cx, TestWindowHandle<DeltasView> window, DeltasView view) = OpenDeltas([OneSecond.RepeatSynced()]);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(250));
        SimulateNextFrame(window, cx);
        Assert.Equal(0.25f, view.Deltas[^1], Epsilon);

        // Mounted 250 ms later, the second element starts at the first one's phase, not at 0.
        Update(window, cx, v => v.ShowSecond = true);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(250));
        SimulateNextFrame(window, cx);
        Assert.Equal(0.5f, view.SecondDeltas[^1], Epsilon);
        Assert.Equal(view.Deltas[^1], view.SecondDeltas[^1]);
        Assert.All(view.SecondDeltas, delta => Assert.True(delta > 0));

        // The phase wraps each cycle, and stays exact after months of uptime.
        cx.AdvanceClock(TimeSpan.FromMilliseconds(2250));
        SimulateNextFrame(window, cx);
        Assert.Equal(0.75f, view.Deltas[^1], Epsilon);
        cx.AdvanceClock(TimeSpan.FromDays(300) + TimeSpan.FromMilliseconds(500));
        SimulateNextFrame(window, cx);
        Assert.Equal(0.25f, view.Deltas[^1], Epsilon);
    }

    [Fact]
    public void UnsyncedRepeatStartsWhenMounted()
    {
        (TestAppContext cx, TestWindowHandle<DeltasView> window, DeltasView view) = OpenDeltas([OneSecond.Repeat()]);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(250));
        Update(window, cx, v => v.ShowSecond = true);
        Assert.Equal(0f, view.SecondDeltas[0]);
    }

    [Fact]
    public void MaxFpsSchedulesTimerDrivenFrames()
    {
        (TestAppContext cx, TestWindowHandle<DeltasView> window, DeltasView view) = OpenDeltas([OneSecond.RepeatSynced().WithMaxFps(10)]);
        Assert.Equal([0f], view.Deltas);
        Assert.Equal(0, SimulateNextFrame(window, cx));

        cx.AdvanceClock(TimeSpan.FromMilliseconds(105));
        window.DrawIfDirty();
        Assert.Equal(2, view.Deltas.Count);
        Assert.Equal(0.105f, view.Deltas[1], 1e-2f);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(105));
        window.DrawIfDirty();
        Assert.Equal(3, view.Deltas.Count);
        Assert.Equal(0.21f, view.Deltas[2], 1e-2f);
    }

    [Fact]
    public void SyncedStepsRenderOnceEach()
    {
        // Mounted 30 ms into a step after months on the shared clock; a seventh of a second isn't a whole tick.
        (TestAppContext cx, TestWindowHandle<DeltasView> window, DeltasView view) = OpenDeltas(
            [OneSecond.RepeatSynced().WithSteps(7)],
            before: c => c.AdvanceClock(TimeSpan.FromDays(300) + TimeSpan.FromMilliseconds(30)));
        Assert.Equal(0, SimulateNextFrame(window, cx));
        // Rendering again within a step doesn't schedule the next step twice.
        window.Refresh();
        for (int i = 0; i < 100; i++)
        {
            cx.AdvanceClock(TimeSpan.FromMilliseconds(10));
            window.DrawIfDirty();
        }
        float[] expected = [.. new[] { 0, 0, 1, 2, 3, 4, 5, 6, 0 }.Select(step => step / 7f)];
        Assert.Equal(expected, view.Deltas);
    }

    [Fact]
    public void ReduceMotionRendersOneStaticFrame()
    {
        (TestAppContext cx, TestWindowHandle<DeltasView> window, DeltasView view) = OpenDeltas([OneSecond.Repeat()], c => c.Update(app => app.SetReduceMotion(true)));
        Assert.Equal([0f], view.Deltas);
        Assert.Equal(0, SimulateNextFrame(window, cx));

        var (cx2, window2, view2) = OpenDeltas([OneSecond, OneSecond.WithEasing(_ => 0.5f)], c => c.Update(app => app.SetReduceMotion(true)));
        // A chain jumps to its last animation's end state.
        Assert.Equal([0.5f], view2.Deltas);
        Assert.Equal(0, SimulateNextFrame(window2, cx2));
    }

    [Fact]
    public void TurningReduceMotionOnRedrawsAtTheStaticFrame()
    {
        (TestAppContext cx, TestWindowHandle<DeltasView> window, DeltasView view) = OpenDeltas([OneSecond.Repeat()]);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(400));
        SimulateNextFrame(window, cx);
        cx.Update(app => app.SetReduceMotion(true));
        window.DrawIfDirty();
        Assert.Equal(0f, view.Deltas[^1]);
        Assert.Equal(0, SimulateNextFrame(window, cx));
    }

    // ---- Spring math ---------------------------------------------------------------------------

    private static Propagator Multiply(Propagator l, Propagator r) => new(
        (l.M00 * r.M00) + (l.M01 * r.M10), (l.M00 * r.M01) + (l.M01 * r.M11),
        (l.M10 * r.M00) + (l.M11 * r.M10), (l.M10 * r.M01) + (l.M11 * r.M11));

    [Theory]
    [InlineData(0.4f)]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void PropagatorsComposeAndHaveTheExpectedDeterminant(float dampingRatio)
    {
        const float naturalFrequency = 12;
        var config = new SpringConfig(naturalFrequency * naturalFrequency, 2 * dampingRatio * naturalFrequency, 1);
        Propagator combined = Multiply(config.Propagate(0.021f), config.Propagate(0.013f));
        Propagator direct = config.Propagate(0.034f);
        Assert.Equal(direct.M00, combined.M00, 2e-4f);
        Assert.Equal(direct.M01, combined.M01, 2e-4f);
        Assert.Equal(direct.M10, combined.M10, 2e-4f);
        Assert.Equal(direct.M11, combined.M11, 2e-4f);
        float determinant = (direct.M00 * direct.M11) - (direct.M01 * direct.M10);
        Assert.Equal(MathF.Exp(-2 * dampingRatio * naturalFrequency * 0.034f), determinant, 2e-4f);
    }

    [Theory]
    [InlineData(4f)]
    [InlineData(20f)]
    [InlineData(40f)]
    public void SteppingTwiceEqualsSteppingOnce(float damping)
    {
        var state = new SpringState(-3, 5);
        var config = new SpringConfig(100, damping, 1);
        SpringState stepped = config.Step(config.Step(state, 7, 0.013f), 7, 0.021f);
        SpringState direct = config.Step(state, 7, 0.034f);
        Assert.Equal(direct.Position, stepped.Position, 2e-4f);
        Assert.Equal(direct.Velocity, stepped.Velocity, 2e-4f);
    }

    [Fact]
    public void RampTracksTheSteadyStateLag()
    {
        const float naturalFrequency = 10, dampingRatio = 0.8f, targetVelocity = 3;
        var config = new SpringConfig(naturalFrequency * naturalFrequency, 2 * dampingRatio * naturalFrequency, 1);
        float lag = -2 * dampingRatio * targetVelocity / naturalFrequency;
        SpringState next = config.StepRamp(new SpringState(lag, targetVelocity), 0, targetVelocity, 0.25f);
        Assert.Equal((targetVelocity * 0.25f) + lag, next.Position, Epsilon);
        Assert.Equal(targetVelocity, next.Velocity, Epsilon);
    }

    [Fact]
    public void SettlingRequiresLowVelocity()
    {
        var config = new SpringConfig(100, 10, 1);
        Assert.False(config.IsSettled(new SpringState(1, 1), 1, 0.01f));
        Assert.True(config.IsSettled(new SpringState(1.005f, 0.05f), 1, 0.01f));
    }

    [Theory]
    [InlineData(4f)]
    [InlineData(20f)]
    [InlineData(40f)]
    public void SettleTimeIsConservative(float damping)
    {
        var initial = new SpringState(-2, 4);
        var config = new SpringConfig(100, damping, 1);
        TimeSpan duration = config.SettleTime(initial, 3, 0.001f);
        Assert.NotEqual(TimeSpan.MaxValue, duration);
        foreach (float extra in new[] { 0f, 0.1f, 1f })
        {
            SpringState state = config.Step(initial, 3, (float)duration.TotalSeconds + extra);
            Assert.True(config.IsSettled(state, 3, 0.001f), $"{damping}: {duration} produced {state}");
        }
    }

    [Fact]
    public void SettleTimeAccountsForMotionOutsideAnInstantaneousTolerance()
    {
        var config = new SpringConfig(100, 2, 1);
        var state = new SpringState(1.125f, 1.25f);
        Assert.True(config.IsSettled(state, 1, 0.125f));
        TimeSpan duration = config.SettleTime(state, 1, 0.125f);
        Assert.True(duration > TimeSpan.Zero);
        Assert.True(config.IsSettled(config.Step(state, 1, (float)duration.TotalSeconds), 1, 0.125f));
    }

    [Fact]
    public void UndampedSpringNeverSettles() =>
        Assert.Equal(TimeSpan.MaxValue, new SpringConfig(100, 0, 1).SettleTime(new SpringState(0, 0), 1, 0.001f));

    [Fact]
    public void SampledEasingHasExactEndpointsAndCanOvershoot()
    {
        (TimeSpan duration, Func<float, float> easing) = new SpringConfig(100, 6, 1).SampledEasing(0.001f);
        Assert.NotEqual(TimeSpan.MaxValue, duration);
        Assert.Equal(0f, easing(0));
        Assert.Equal(1f, easing(1));
        Assert.Contains(Enumerable.Range(1, 99), step => easing(step / 100f) > 1);
    }

    [Fact]
    public void AnimationPhasesInterpolateOverArbitraryRanges()
    {
        var phase = new AnimationPhase(1.5f);
        Assert.Equal(15f, phase.InterpolateBetween(1, 2, 10f, 20f));
        Assert.Equal(10f, phase.InterpolateBetweenClamped(2, 3, 10f, 20f));
        Assert.Equal(25f, new AnimationPhase(3.5f).InterpolateBetween(2, 3, 10f, 20f));
        Assert.Equal(Px(15), phase.InterpolateBetween(1, 2, Px(10), Px(20)));
        Assert.Equal(new AnimationPhase(1), (AnimationPhase)true);
    }

    [Fact]
    public void HslaInterpolationTakesTheShortestHuePath()
    {
        Hsla result = new AnimationPhase(0.5f).Interpolate(new Hsla(0.9f, 0.5f, 0.5f, 1), new Hsla(0.1f, 1, 0.75f, 0.5f));
        Assert.True(result.H < Epsilon || (1 - result.H) < Epsilon, $"hue {result.H}");
        Assert.Equal(0.75f, result.S, Epsilon);
        Assert.Equal(0.625f, result.L, Epsilon);
        Assert.Equal(0.75f, result.A, Epsilon);
    }

    // ---- Timed SVG transformations -------------------------------------------------------------

    private static readonly byte[] s_square = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"16\" height=\"16\"><rect width=\"16\" height=\"16\"/></svg>"u8.ToArray();

    [Fact]
    public void TimedTransformationEasesEachValueSeparately()
    {
        TimedTransformation timed = new TimedTransformation(TimeSpan.FromSeconds(1))
            .WithFrom(Transformation.Opacity(0.4f))
            .WithTo(Transformation.Scale(1.5f, 1.5f).WithAlpha(0))
            .WithScaleEasing(TransformationEasing.EaseOutQuint);
        Transformation start = timed.At(TimeSpan.Zero);
        Assert.Equal(1f, start.ScaleX, 1e-5f);
        Assert.Equal(0.4f, start.Alpha, 1e-5f);
        Transformation half = timed.At(TimeSpan.FromMilliseconds(500));
        Assert.Equal(1 + (0.5f * (1 - MathF.Pow(0.5f, 5))), half.ScaleX, 1e-5f);
        Assert.Equal(0.2f, half.Alpha, 1e-5f);
    }

    [Fact]
    public void HeartbeatReturnsToItsStartAndAlternateRunsBack()
    {
        TimedTransformation beat = new TimedTransformation(TimeSpan.FromSeconds(1)).WithTo(Transformation.Scale(1.12f, 1.12f)).WithScaleEasing(TransformationEasing.Heartbeat);
        Assert.Equal(1f, beat.At(TimeSpan.Zero).ScaleX, 1e-3f);
        Assert.Equal(1.12f, beat.At(TimeSpan.FromMilliseconds(200)).ScaleX, 1e-3f);
        Assert.InRange(beat.At(TimeSpan.FromMilliseconds(400)).ScaleX, 1.05f, 1.09f);
        Assert.Equal(1f, beat.At(TimeSpan.FromMilliseconds(999)).ScaleX, 1e-3f);

        TimedTransformation back = new TimedTransformation(TimeSpan.FromSeconds(1)).WithTo(Transformation.Translation(new(Px(10), Px(0)))).Alternate();
        Assert.Equal(5f, back.At(TimeSpan.FromMilliseconds(250)).Translate.X.Value, 1e-4f);
        Assert.Equal(10f, back.At(TimeSpan.FromMilliseconds(500)).Translate.X.Value, 1e-4f);
        Assert.Equal(5f, back.At(TimeSpan.FromMilliseconds(750)).Translate.X.Value, 1e-4f);
    }

    private sealed class SpinView(TimedTransformation timed) : IRender<SpinView>
    {
        public int Renders;

        public IIntoElement Render(Window window, Context<SpinView> cx)
        {
            Renders++;
            return Div().Size(Px(64)).Child(Elements.Svg().Data(s_square).Size(Px(16)).TextColor(Rgb(0x000000)).WithTimedTransformation(timed));
        }
    }

    [Fact]
    public void TimedTransformationRotatesTheSprite()
    {
        var cx = new TestAppContext(0);
        var view = new SpinView(TimedTransformation.Rotation(TimeSpan.FromSeconds(1), Transformation.Identity));
        TestWindowHandle<SpinView> window = cx.OpenWindow((_, app) => app.New(() => view), new Size<Pixels>(64, 64));
        cx.RunUntilParked();
        int renders = view.Renders;
        Assert.True(window.Window.IsDirty, "an animated SVG asks for the next frame");

        cx.AdvanceClock(TimeSpan.FromMilliseconds(250));
        window.DrawIfDirty();
        MonochromeSprite sprite = Assert.Single(window.Scene.MonochromeSprites.AsReadOnlySpan().ToArray());
        TransformationMatrix quarter = sprite.Transformation;
        Assert.Equal(0f, quarter.M00, 1e-4f); // cos 90°
        Assert.Equal(1f, quarter.M10, 1e-4f); // sin 90°
        // Rust moves the sprite in its retained scene without rendering views; this port has no
        // retained scene yet, so each animation frame renders the window's views again.
        Assert.True(view.Renders > renders);
    }

    [Fact]
    public void TimedTransformationWithMaxFpsWaitsForItsInterval()
    {
        var cx = new TestAppContext(0);
        var view = new SpinView(TimedTransformation.Rotation(TimeSpan.FromSeconds(1), Transformation.Identity).WithMaxFps(10));
        TestWindowHandle<SpinView> window = cx.OpenWindow((_, app) => app.New(() => view), new Size<Pixels>(64, 64));
        cx.RunUntilParked();
        Assert.False(window.Window.IsDirty);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(99));
        Assert.False(window.Window.IsDirty);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(1));
        Assert.True(window.Window.IsDirty);
    }

    [Fact]
    public void TimedTransformationUnderReducedMotionDrawsItsFirstPose()
    {
        var cx = new TestAppContext(0);
        cx.Update(app => app.SetReduceMotion(true));
        var view = new SpinView(new TimedTransformation(TimeSpan.FromSeconds(1)).WithFrom(Transformation.Scale(2, 2)).WithTo(Transformation.Identity));
        TestWindowHandle<SpinView> window = cx.OpenWindow((_, app) => app.New(() => view), new Size<Pixels>(64, 64));
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.False(window.Window.IsDirty);
        MonochromeSprite sprite = Assert.Single(window.Scene.MonochromeSprites.AsReadOnlySpan().ToArray());
        Assert.Equal(2f, sprite.Transformation.M00, 1e-4f);
    }
}
