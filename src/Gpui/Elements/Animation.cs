namespace Gpui;

/// <summary>
/// How an animated value advances over time: duration, repetition, easing, and optional frame-rate cap or
/// stepping. Port of GPUI's <c>Animation</c>.
/// </summary>
public sealed record Animation(TimeSpan Duration)
{
    public bool Oneshot { get; init; } = true;

    /// <summary>Whether the phase comes from a clock shared by the whole app. See <see cref="RepeatSynced"/>.</summary>
    public bool Synced { get; init; }

    public Func<float, float> Easing { get; init; } = Gpui.Easing.Linear;

    public float? MaxFps { get; init; }

    public int? Steps { get; init; }

    /// <summary>Loops forever instead of stopping at 1.</summary>
    public Animation Repeat() => this with { Oneshot = false };

    /// <summary>
    /// Loops forever, phase-locked to a clock shared by the whole app: every synced animation of the
    /// same duration is at the same phase, however late it was mounted (spinners spin in step).
    /// </summary>
    public Animation RepeatSynced() => this with { Oneshot = false, Synced = true };

    public Animation WithEasing(Func<float, float> easing) => this with { Easing = easing };

    /// <summary>Redraws at most <paramref name="fps"/> times per second.</summary>
    public Animation WithMaxFps(float fps) => this with { MaxFps = fps };

    /// <summary>Jumps between <paramref name="steps"/> discrete values instead of animating smoothly.</summary>
    public Animation WithSteps(int steps) => this with { Steps = steps > 0 ? steps : null };

    internal enum NextFrameKind : byte
    {
        Done,
        Immediate,
        At,
    }

    /// <summary>The (un-eased) progress at <paramref name="now"/>, and when the next frame is needed.</summary>
    internal (float Delta, NextFrameKind Next, TimeSpan Deadline) Frame(TimeSpan start, TimeSpan now, App cx)
    {
        if (cx.ReduceMotion || Duration <= TimeSpan.Zero)
        {
            return (Oneshot ? 1f : 0f, NextFrameKind.Done, default);
        }
        // Synced: reduce modulo the duration in integer ticks, before converting to float loses precision.
        TimeSpan elapsed = Synced ? TimeSpan.FromTicks(Math.Max(0, (now - cx.SyncedAnimationEpoch).Ticks) % Duration.Ticks) : now - start;
        if (Steps is { } steps)
        {
            // Steps rarely start on a whole tick, so count them in integers.
            long e = elapsed.Ticks, d = Duration.Ticks;
            long step = (long)((Int128)e * steps / d);
            if (Oneshot && step >= steps)
            {
                return (1f, NextFrameKind.Done, default);
            }
            float delta = (float)(step % steps) / steps;
            long next = (long)((((Int128)(step + 1) * d) + steps - 1) / steps);
            return (delta, NextFrameKind.At, now + TimeSpan.FromTicks(next - e));
        }
        float progress = (float)(elapsed.TotalSeconds / Duration.TotalSeconds);
        if (progress > 1f)
        {
            if (Oneshot)
            {
                return (1f, NextFrameKind.Done, default);
            }
            progress %= 1f;
        }
        return MaxFps is { } fps && float.IsFinite(fps) && fps > 0
            ? (progress, NextFrameKind.At, now + TimeSpan.FromSeconds(1.0 / fps))
            : (progress, NextFrameKind.Immediate, default);
    }
}

/// <summary>Easing functions for <see cref="Animation.Easing"/>. Port of GPUI's <c>easing.rs</c>.</summary>
public static class Easing
{
    public static float Linear(float delta) => delta;

    public static float Quadratic(float delta) => delta * delta;

    public static float EaseInOut(float delta)
    {
        if (delta < 0.5f)
        {
            return 2f * delta * delta;
        }
        float x = (-2f * delta) + 2f;
        return 1f - (x * x / 2f);
    }

    public static Func<float, float> EaseOutQuint() => delta => 1f - MathF.Pow(1f - delta, 5);

    public static float Heartbeat(float delta)
    {
        static float Beat(float delta, float center, float width, float height)
        {
            float x = (delta - center) / width;
            return height * MathF.Exp(-x * x);
        }
        return Beat(delta, 0.2f, 0.06f, 1f) + Beat(delta, 0.4f, 0.05f, 0.58f);
    }

    /// <summary>Runs <paramref name="easing"/> forward in the first half and backward in the second.</summary>
    public static Func<float, float> Bounce(Func<float, float> easing) =>
        delta => delta < 0.5f ? easing(delta * 2f) : easing((1f - delta) * 2f);

    /// <summary>A breathing rhythm between <paramref name="min"/> and <paramref name="max"/>.</summary>
    public static Func<float, float> PulsatingBetween(float min, float max)
    {
        float range = max - min;
        return delta =>
        {
            float t = MathF.Sin(delta * 2f * MathF.PI);
            float breath = ((t * t * t) + t) / 2f;
            return min + ((breath + 1f) / 2f * range);
        };
    }
}

/// <summary>
/// Wraps an element and rebuilds it every frame through an animator that receives the eased progress.
/// Create with <see cref="AnimationExtensions.WithAnimation"/>. Port of GPUI's <c>AnimationElement</c>.
/// </summary>
public sealed class AnimationElement<TElement> : Element where TElement : IIntoElement
{
    private readonly ElementId _id;
    private readonly TElement _element;
    private readonly Animation[] _animations;
    private readonly Func<TElement, int, float, TElement> _animator;
    private Element? _child;

    internal AnimationElement(ElementId id, TElement element, Animation[] animations, Func<TElement, int, float, TElement> animator)
    {
        if (animations.Length == 0)
        {
            throw new ArgumentException("At least one animation is required.", nameof(animations));
        }
        _id = id;
        _element = element;
        _animations = animations;
        _animator = animator;
    }

    public override ElementId? Id => _id;

    private sealed class State
    {
        public TimeSpan? Start;
        public int AnimationIndex;
        public TimeSpan? WakeAt;
    }

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        State state = window.ElementState<State>(id!.Value);
        TimeSpan now = cx.ForegroundExecutor.Now;
        state.Start ??= now;
        int last = _animations.Length - 1;
        // The chain can be shorter than on the render that handed off to this index.
        state.AnimationIndex = Math.Min(state.AnimationIndex, last);
        int index = cx.ReduceMotion ? last : state.AnimationIndex;
        Animation animation = _animations[index];
        (float delta, Animation.NextFrameKind next, TimeSpan deadline) = animation.Frame(state.Start.Value, now, cx);
        delta = animation.Easing(delta);

        _child = _animator(_element, index, delta).IntoElement();

        switch (next)
        {
            case Animation.NextFrameKind.Done when animation.Oneshot && index < last:
                state.Start = now;
                state.AnimationIndex++;
                state.WakeAt = null;
                window.RequestAnimationFrame();
                break;
            case Animation.NextFrameKind.Done:
                break;
            case Animation.NextFrameKind.Immediate:
                window.RequestAnimationFrame();
                break;
            case Animation.NextFrameKind.At:
                RenderAt(state, deadline, window, cx);
                break;
        }
        return _child.RequestLayoutInternal(window, cx);
    }

    /// <summary>Schedules a redraw at <paramref name="deadline"/> unless an earlier one is already due.</summary>
    private static void RenderAt(State state, TimeSpan deadline, Window window, App cx)
    {
        TimeSpan now = cx.ForegroundExecutor.Now;
        if (state.WakeAt is { } due && now < due && due <= deadline)
        {
            return;
        }
        state.WakeAt = deadline;
        var executor = cx.ForegroundExecutor;
        _ = executor.Spawn(async () =>
        {
            // A timer can fire early; a redraw before the deadline would repeat the last frame.
            while (executor.Now < deadline)
            {
                await executor.Timer(deadline - executor.Now);
            }
            if (state.WakeAt == deadline)
            {
                state.WakeAt = null;
                window.Refresh();
            }
        });
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) =>
        _child!.PrepaintInternal(window, cx);

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) =>
        _child!.PaintInternal(window, cx);
}

/// <summary>
/// Wraps an element and rebuilds it every frame at the value of a spring (Rust's
/// <c>SpringAnimationElement</c>). The element id keeps the spring's position and velocity across
/// renders, so a new target redirects the motion instead of restarting it. Create with
/// <see cref="AnimationExtensions.WithSpring"/>.
/// </summary>
public sealed class SpringAnimationElement<TElement, TValue> : Element where TElement : IIntoElement
{
    private readonly ElementId _id;
    private readonly TElement _element;
    private readonly SpringAnimation<TValue> _animation;
    private readonly Func<TElement, TValue, TElement> _animator;
    private Element? _child;

    internal SpringAnimationElement(ElementId id, TElement element, SpringAnimation<TValue> animation, Func<TElement, TValue, TElement> animator)
    {
        _id = id;
        _element = element;
        _animation = animation;
        _animator = animator;
    }

    public override ElementId? Id => _id;

    private sealed class State
    {
        public bool Initialized;
        public SpringState Spring;
        public float Target;
        public SpringConfig Config;
        public float Initial;
        public SpringPlayback Playback;
        public TimeSpan UpdatedAt;
    }

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        TimeSpan now = cx.ForegroundExecutor.Now;
        float target = _animation.ToScalar(_animation.Target);
        float initial = _animation.Initial ?? target;
        State state = window.ElementState<State>(id!.Value);
        if (!state.Initialized)
        {
            state.Initialized = true;
            state.Spring = new SpringState(initial, 0);
            state.Target = target;
            state.Config = _animation.Config;
            state.Initial = initial;
            state.Playback = _animation.Playback;
            state.UpdatedAt = now;
        }

        // Advance under the previous render's target and playback, then take this render's.
        float elapsed = (float)(now - state.UpdatedAt).TotalSeconds;
        if (state.Playback == SpringPlayback.Running)
        {
            state.Spring = state.Config.Step(state.Spring, state.Target, elapsed);
        }
        state.Config = _animation.Config;
        state.Target = target;

        bool done;
        switch (_animation.Playback)
        {
            case SpringPlayback.Running:
                done = cx.ReduceMotion || state.Config.IsSettled(state.Spring, state.Target, _animation.Epsilon);
                if (done)
                {
                    state.Spring = new SpringState(state.Target, 0);
                }
                break;
            case SpringPlayback.Paused:
                done = true;
                break;
            case SpringPlayback.Stopped:
                state.Spring = state.Spring with { Velocity = 0 };
                done = true;
                break;
            case SpringPlayback.Completed:
                state.Spring = new SpringState(state.Target, 0);
                done = true;
                break;
            case SpringPlayback.Cancelled:
                state.Spring = new SpringState(state.Initial, 0);
                done = true;
                break;
            default:
                throw new InvalidOperationException($"unknown spring playback {_animation.Playback}");
        }
        state.Playback = _animation.Playback;
        state.UpdatedAt = now;

        _child = _animator(_element, _animation.FromScalar(state.Spring.Position)).IntoElement();
        if (!done)
        {
            window.RequestAnimationFrame();
        }
        return _child.RequestLayoutInternal(window, cx);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) =>
        _child!.PrepaintInternal(window, cx);

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx) =>
        _child!.PaintInternal(window, cx);
}

public static class AnimationExtensions
{
    /// <summary>Animates <paramref name="element"/>: every frame, <paramref name="animator"/> gets the eased progress (0–1).</summary>
    public static AnimationElement<TElement> WithAnimation<TElement>(this TElement element, ElementId id, Animation animation, Func<TElement, float, TElement> animator)
        where TElement : IIntoElement =>
        new(id, element, [animation], (e, _, delta) => animator(e, delta));

    /// <summary>Runs <paramref name="animations"/> one after another; the animator also gets the current animation's index.</summary>
    public static AnimationElement<TElement> WithAnimations<TElement>(this TElement element, ElementId id, Animation[] animations, Func<TElement, int, float, TElement> animator)
        where TElement : IIntoElement =>
        new(id, element, animations, animator);

    /// <summary>
    /// Renders <paramref name="element"/> at the value of a spring toward the animation's target. A
    /// newly mounted spring starts at its target unless <see cref="SpringAnimation{T}.From"/> says otherwise.
    /// </summary>
    public static SpringAnimationElement<TElement, TValue> WithSpring<TElement, TValue>(this TElement element, ElementId id, SpringAnimation<TValue> animation, Func<TElement, TValue, TElement> animator)
        where TElement : IIntoElement =>
        new(id, element, animation, animator);
}
