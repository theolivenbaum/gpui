namespace Gpui;

/// <summary>
/// How an animated value advances over time: duration, repetition, easing, and optional frame-rate cap or
/// stepping. Port of GPUI's <c>Animation</c>.
/// </summary>
public sealed record Animation(TimeSpan Duration)
{
    public bool Oneshot { get; init; } = true;

    public Func<float, float> Easing { get; init; } = Gpui.Easing.Linear;

    public float? MaxFps { get; init; }

    public int? Steps { get; init; }

    /// <summary>Loops forever instead of stopping at 1.</summary>
    public Animation Repeat() => this with { Oneshot = false };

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
    internal (float Delta, NextFrameKind Next, TimeSpan Deadline) Frame(TimeSpan start, TimeSpan now)
    {
        if (Duration <= TimeSpan.Zero)
        {
            return (Oneshot ? 1f : 0f, NextFrameKind.Done, default);
        }
        TimeSpan elapsed = now - start;
        if (Steps is { } steps)
        {
            long e = elapsed.Ticks, d = Duration.Ticks;
            long step = e * steps / d;
            if (Oneshot && step >= steps)
            {
                return (1f, NextFrameKind.Done, default);
            }
            float delta = (float)(step % steps) / steps;
            long next = (((step + 1) * d) + steps - 1) / steps;
            return (delta, NextFrameKind.At, start + TimeSpan.FromTicks(next));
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
        state.AnimationIndex = Math.Min(state.AnimationIndex, last);
        int index = state.AnimationIndex;
        Animation animation = _animations[index];
        (float delta, Animation.NextFrameKind next, TimeSpan deadline) = animation.Frame(state.Start.Value, now);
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
}
