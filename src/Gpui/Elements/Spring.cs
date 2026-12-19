namespace Gpui;

/// <summary>
/// A damped harmonic oscillator: stiffness, damping and mass (Rust's <c>SpringConfig</c>). Springs
/// are integrated analytically, so stepping is exact for any frame interval.
/// </summary>
public readonly record struct SpringConfig(float Stiffness, float Damping, float Mass)
{
    private const float CriticalDampingTolerance = 1e-4f;

    /// <summary>The default distance from the target, and velocity per unit of natural frequency, a spring settles within.</summary>
    public const float DefaultEpsilon = 0.001f;

    /// <summary>The natural frequency (rad/s) and damping ratio (1 is critically damped).</summary>
    public (float NaturalFrequency, float DampingRatio) Canonical()
    {
        float naturalFrequency = MathF.Sqrt(Stiffness / Mass);
        float dampingRatio = Damping / (2f * MathF.Sqrt(Stiffness * Mass));
        return (naturalFrequency, dampingRatio);
    }

    /// <summary>Advances <paramref name="state"/> toward <paramref name="target"/> by <paramref name="deltaTime"/> seconds.</summary>
    public SpringState Step(SpringState state, float target, float deltaTime)
    {
        Propagator p = Propagate(deltaTime);
        float displacement = state.Position - target;
        return new SpringState(
            target + (p.M00 * displacement) + (p.M01 * state.Velocity),
            (p.M10 * displacement) + (p.M11 * state.Velocity));
    }

    /// <summary>
    /// Advances <paramref name="state"/> toward a target moving at <paramref name="targetVelocity"/>,
    /// which ends <paramref name="deltaTime"/> seconds later at <c>target + targetVelocity * deltaTime</c>.
    /// </summary>
    public SpringState StepRamp(SpringState state, float target, float targetVelocity, float deltaTime)
    {
        (float naturalFrequency, float dampingRatio) = Canonical();
        float steadyStateLag = -2f * dampingRatio * targetVelocity / naturalFrequency;
        float displacement = state.Position - target - steadyStateLag;
        float velocity = state.Velocity - targetVelocity;
        Propagator p = Propagate(deltaTime);
        float movedTarget = target + (targetVelocity * deltaTime);
        return new SpringState(
            movedTarget + steadyStateLag + (p.M00 * displacement) + (p.M01 * velocity),
            targetVelocity + (p.M10 * displacement) + (p.M11 * velocity));
    }

    /// <summary>The matrix that maps (displacement, velocity) now to their values <paramref name="deltaTime"/> seconds later.</summary>
    public Propagator Propagate(float deltaTime)
    {
        (float naturalFrequency, float dampingRatio) = Canonical();
        if (dampingRatio < 1f - CriticalDampingTolerance)
        {
            float decay = dampingRatio * naturalFrequency;
            float dampedFrequency = naturalFrequency * MathF.Sqrt(1f - (dampingRatio * dampingRatio));
            float exponential = MathF.Exp(-decay * deltaTime);
            (float sine, float cosine) = MathF.SinCos(dampedFrequency * deltaTime);
            float sineOverFrequency = sine / dampedFrequency;
            return new Propagator(
                exponential * (cosine + (decay * sineOverFrequency)),
                exponential * sineOverFrequency,
                -exponential * naturalFrequency * naturalFrequency * sineOverFrequency,
                exponential * (cosine - (decay * sineOverFrequency)));
        }
        if (dampingRatio > 1f + CriticalDampingTolerance)
        {
            float root = MathF.Sqrt((dampingRatio * dampingRatio) - 1f);
            float rootSum = dampingRatio + root;
            float slowRoot = -naturalFrequency / rootSum;
            float fastRoot = -naturalFrequency * rootSum;
            float denominator = slowRoot - fastRoot;
            float slowExponential = MathF.Exp(slowRoot * deltaTime);
            float fastExponential = MathF.Exp(fastRoot * deltaTime);
            return new Propagator(
                ((-fastRoot * slowExponential) + (slowRoot * fastExponential)) / denominator,
                (slowExponential - fastExponential) / denominator,
                slowRoot * fastRoot * (fastExponential - slowExponential) / denominator,
                ((slowRoot * slowExponential) - (fastRoot * fastExponential)) / denominator);
        }
        float critical = MathF.Exp(-naturalFrequency * deltaTime);
        return new Propagator(
            critical * (1f + (naturalFrequency * deltaTime)),
            critical * deltaTime,
            -critical * naturalFrequency * naturalFrequency * deltaTime,
            critical * (1f - (naturalFrequency * deltaTime)));
    }

    /// <summary>Whether the spring is within <paramref name="epsilon"/> of the target and nearly still.</summary>
    public bool IsSettled(SpringState state, float target, float epsilon)
    {
        (float naturalFrequency, _) = Canonical();
        return float.IsFinite(epsilon) && epsilon >= 0
            && MathF.Abs(state.Position - target) <= epsilon
            && MathF.Abs(state.Velocity) <= epsilon * naturalFrequency;
    }

    /// <summary>
    /// How long until a spring released from <paramref name="state"/> stays settled: a bound on the
    /// envelope of its motion, so oscillations that cross the target early don't count.
    /// <see cref="TimeSpan.MaxValue"/> when it never settles.
    /// </summary>
    public TimeSpan SettleTime(SpringState state, float target, float epsilon)
    {
        float displacement = state.Position - target;
        if (displacement == 0 && state.Velocity == 0)
        {
            return TimeSpan.Zero;
        }
        (float naturalFrequency, float dampingRatio) = Canonical();
        if (!float.IsFinite(naturalFrequency) || naturalFrequency <= 0 || !float.IsFinite(dampingRatio) || dampingRatio <= 0
            || !float.IsFinite(epsilon) || epsilon <= 0)
        {
            return TimeSpan.MaxValue;
        }
        float velocityThreshold = epsilon * naturalFrequency;
        if (dampingRatio < 1f - CriticalDampingTolerance)
        {
            float decay = dampingRatio * naturalFrequency;
            float dampedFrequency = naturalFrequency * MathF.Sqrt(1f - (dampingRatio * dampingRatio));
            float sineCoefficient = (state.Velocity + (decay * displacement)) / dampedFrequency;
            float positionEnvelope = Hypot(displacement, sineCoefficient);
            float velocityCosine = (dampedFrequency * sineCoefficient) - (decay * displacement);
            float velocitySine = (-dampedFrequency * displacement) - (decay * sineCoefficient);
            float velocityEnvelope = Hypot(velocityCosine, velocitySine);
            return FindSettleTime(epsilon, velocityThreshold, 0, naturalFrequency, time =>
            {
                float exponential = MathF.Exp(-decay * time);
                return (positionEnvelope * exponential, velocityEnvelope * exponential);
            });
        }
        if (dampingRatio > 1f + CriticalDampingTolerance)
        {
            float root = MathF.Sqrt((dampingRatio * dampingRatio) - 1f);
            float rootSum = dampingRatio + root;
            float slowRoot = -naturalFrequency / rootSum;
            float fastRoot = -naturalFrequency * rootSum;
            float denominator = slowRoot - fastRoot;
            float slowCoefficient = (state.Velocity - (fastRoot * displacement)) / denominator;
            float fastCoefficient = ((slowRoot * displacement) - state.Velocity) / denominator;
            return FindSettleTime(epsilon, velocityThreshold, 0, naturalFrequency, time =>
            {
                float slowTerm = MathF.Abs(slowCoefficient) * MathF.Exp(slowRoot * time);
                float fastTerm = MathF.Abs(fastCoefficient) * MathF.Exp(fastRoot * time);
                return (slowTerm + fastTerm, (MathF.Abs(slowRoot) * slowTerm) + (MathF.Abs(fastRoot) * fastTerm));
            });
        }
        float linearCoefficient = state.Velocity + (naturalFrequency * displacement);
        float positionConstant = MathF.Abs(displacement);
        float positionLinear = MathF.Abs(linearCoefficient);
        float velocityConstant = MathF.Abs(linearCoefficient - (naturalFrequency * displacement));
        float velocityLinear = naturalFrequency * MathF.Abs(linearCoefficient);
        float positionDecayStart = EnvelopeDecayStart(positionConstant, positionLinear, naturalFrequency);
        float velocityDecayStart = EnvelopeDecayStart(velocityConstant, velocityLinear, naturalFrequency);
        return FindSettleTime(epsilon, velocityThreshold, MathF.Max(positionDecayStart, velocityDecayStart), naturalFrequency, time =>
        {
            float exponential = MathF.Exp(-naturalFrequency * time);
            return ((positionConstant + (positionLinear * time)) * exponential, (velocityConstant + (velocityLinear * time)) * exponential);
        });
    }

    private static float Hypot(float a, float b) => MathF.Sqrt((a * a) + (b * b));

    private static float EnvelopeDecayStart(float constant, float linear, float decay) =>
        linear == 0 ? 0 : MathF.Max((1f / decay) - (constant / linear), 0);

    private static TimeSpan FindSettleTime(float positionThreshold, float velocityThreshold, float decayStart, float naturalFrequency, Func<float, (float Position, float Velocity)> envelope)
    {
        bool Below(float time)
        {
            (float position, float velocity) = envelope(time);
            return position <= positionThreshold && velocity <= velocityThreshold;
        }
        if (Below(decayStart))
        {
            return DurationFromSeconds(decayStart);
        }
        float lower = decayStart;
        float upper = MathF.Max(decayStart, 1f / naturalFrequency);
        while (!Below(upper))
        {
            lower = upper;
            upper *= 2f;
            if (!float.IsFinite(upper))
            {
                return TimeSpan.MaxValue;
            }
        }
        for (int i = 0; i < 32; i++)
        {
            float midpoint = (lower + upper) / 2f;
            if (Below(midpoint))
            {
                upper = midpoint;
            }
            else
            {
                lower = midpoint;
            }
        }
        return DurationFromSeconds(upper);
    }

    private static TimeSpan DurationFromSeconds(float seconds) =>
        !float.IsFinite(seconds) || seconds >= TimeSpan.MaxValue.TotalSeconds ? TimeSpan.MaxValue
        : seconds <= 0 ? TimeSpan.Zero
        : TimeSpan.FromSeconds(seconds);

    /// <summary>
    /// An easing curve sampled from a spring released at 0 toward 1, and the duration it takes to
    /// settle (Rust's <c>sampled_easing</c>): use with <see cref="Animation"/> for spring-like
    /// timed animations.
    /// </summary>
    public (TimeSpan Duration, Func<float, float> Easing) SampledEasing(float epsilon = DefaultEpsilon)
    {
        SpringConfig config = this;
        var initial = new SpringState(0, 0);
        TimeSpan duration = config.SettleTime(initial, 1, epsilon);
        float seconds = (float)duration.TotalSeconds;
        return (duration, progress => progress <= 0 ? 0 : progress >= 1 ? 1 : config.Step(initial, 1, progress * seconds).Position);
    }
}

/// <summary>The 2×2 matrix of <see cref="SpringConfig.Propagate"/>, row major.</summary>
public readonly record struct Propagator(float M00, float M01, float M10, float M11);

/// <summary>A spring's position and velocity (units per second).</summary>
public readonly record struct SpringState(float Position, float Velocity);

/// <summary>How a spring animation plays (Rust's <c>SpringPlayback</c>).</summary>
public enum SpringPlayback : byte
{
    /// <summary>Moves toward the target.</summary>
    Running,

    /// <summary>Holds its position and velocity, and resumes with that velocity.</summary>
    Paused,

    /// <summary>Holds its position and drops its velocity.</summary>
    Stopped,

    /// <summary>Jumps to the target.</summary>
    Completed,

    /// <summary>Jumps back to where it started.</summary>
    Cancelled,
}

/// <summary>
/// A spring's progress toward a phase target (Rust's <c>AnimationPhase</c>), for animating between
/// states: a spring toward <c>true</c> runs from phase 0 to 1, overshooting past it.
/// </summary>
public readonly record struct AnimationPhase(float Value)
{
    public static implicit operator AnimationPhase(bool value) => new(value ? 1 : 0);

    public static implicit operator AnimationPhase(float value) => new(value);

    public AnimationPhase Clamp(float first, float second) => new(Math.Clamp(Value, MathF.Min(first, second), MathF.Max(first, second)));

    public T Interpolate<T>(T from, T to) where T : IInterpolate<T> => T.Interpolate(from, to, Value);

    public T InterpolateClamped<T>(T from, T to) where T : IInterpolate<T> => T.Interpolate(from, to, Math.Clamp(Value, 0, 1));

    /// <summary>Interpolates as if <paramref name="start"/> were phase 0 and <paramref name="end"/> phase 1.</summary>
    public T InterpolateBetween<T>(float start, float end, T from, T to) where T : IInterpolate<T> =>
        T.Interpolate(from, to, PhaseBetween(start, end));

    public T InterpolateBetweenClamped<T>(float start, float end, T from, T to) where T : IInterpolate<T> =>
        T.Interpolate(from, to, Math.Clamp(PhaseBetween(start, end), 0, 1));

    public float Interpolate(float from, float to) => Interpolation.Lerp(from, to, Value);

    public float InterpolateClamped(float from, float to) => Interpolation.Lerp(from, to, Math.Clamp(Value, 0, 1));

    public float InterpolateBetween(float start, float end, float from, float to) => Interpolation.Lerp(from, to, PhaseBetween(start, end));

    public float InterpolateBetweenClamped(float start, float end, float from, float to) => Interpolation.Lerp(from, to, Math.Clamp(PhaseBetween(start, end), 0, 1));

    public Pixels Interpolate(Pixels from, Pixels to) => Interpolation.Lerp(from, to, Value);

    public Pixels InterpolateClamped(Pixels from, Pixels to) => Interpolation.Lerp(from, to, Math.Clamp(Value, 0, 1));

    public Pixels InterpolateBetween(float start, float end, Pixels from, Pixels to) => Interpolation.Lerp(from, to, PhaseBetween(start, end));

    public Pixels InterpolateBetweenClamped(float start, float end, Pixels from, Pixels to) => Interpolation.Lerp(from, to, Math.Clamp(PhaseBetween(start, end), 0, 1));

    public Rems Interpolate(Rems from, Rems to) => Interpolation.Lerp(from, to, Value);

    public Rems InterpolateClamped(Rems from, Rems to) => Interpolation.Lerp(from, to, Math.Clamp(Value, 0, 1));

    public Rems InterpolateBetween(float start, float end, Rems from, Rems to) => Interpolation.Lerp(from, to, PhaseBetween(start, end));

    public Rems InterpolateBetweenClamped(float start, float end, Rems from, Rems to) => Interpolation.Lerp(from, to, Math.Clamp(PhaseBetween(start, end), 0, 1));

    public Rgba Interpolate(Rgba from, Rgba to) => Interpolation.Lerp(from, to, Value);

    public Rgba InterpolateClamped(Rgba from, Rgba to) => Interpolation.Lerp(from, to, Math.Clamp(Value, 0, 1));

    public Rgba InterpolateBetween(float start, float end, Rgba from, Rgba to) => Interpolation.Lerp(from, to, PhaseBetween(start, end));

    public Rgba InterpolateBetweenClamped(float start, float end, Rgba from, Rgba to) => Interpolation.Lerp(from, to, Math.Clamp(PhaseBetween(start, end), 0, 1));

    public Hsla Interpolate(Hsla from, Hsla to) => Interpolation.Lerp(from, to, Value);

    public Hsla InterpolateClamped(Hsla from, Hsla to) => Interpolation.Lerp(from, to, Math.Clamp(Value, 0, 1));

    public Hsla InterpolateBetween(float start, float end, Hsla from, Hsla to) => Interpolation.Lerp(from, to, PhaseBetween(start, end));

    public Hsla InterpolateBetweenClamped(float start, float end, Hsla from, Hsla to) => Interpolation.Lerp(from, to, Math.Clamp(PhaseBetween(start, end), 0, 1));

    private float PhaseBetween(float start, float end) =>
        start == end ? (Value < start ? 0 : 1) : (Value - start) / (end - start);
}

/// <summary>Values a spring phase can interpolate (Rust's <c>Interpolate</c>).</summary>
public interface IInterpolate<T> where T : IInterpolate<T>
{
    static abstract T Interpolate(T from, T to, float phase);
}

/// <summary>Interpolation helpers for values that can't implement <see cref="IInterpolate{T}"/> themselves.</summary>
public static class Interpolation
{
    public static float Lerp(float from, float to, float phase) => from + ((to - from) * phase);

    public static Pixels Lerp(Pixels from, Pixels to, float phase) => new(Lerp(from.Value, to.Value, phase));

    public static Rems Lerp(Rems from, Rems to, float phase) => new(Lerp(from.Value, to.Value, phase));

    public static Rgba Lerp(Rgba from, Rgba to, float phase) =>
        new(Lerp(from.R, to.R, phase), Lerp(from.G, to.G, phase), Lerp(from.B, to.B, phase), Lerp(from.A, to.A, phase));

    /// <summary>Interpolates hue along the shorter way around the color wheel.</summary>
    public static Hsla Lerp(Hsla from, Hsla to, float phase)
    {
        float hueDelta = RemEuclid(to.H - from.H + 0.5f, 1f) - 0.5f;
        return new Hsla(RemEuclid(from.H + (hueDelta * phase), 1f), Lerp(from.S, to.S, phase), Lerp(from.L, to.L, phase), Lerp(from.A, to.A, phase));
    }

    private static float RemEuclid(float value, float modulus)
    {
        float r = value % modulus;
        return r < 0 ? r + modulus : r;
    }
}

/// <summary>A spring toward a target (Rust's <c>SpringAnimation</c>). Create with <see cref="SpringAnimation.New"/>.</summary>
public readonly record struct SpringAnimation<T>(SpringConfig Config, T Target, float Epsilon, float? Initial, SpringPlayback Playback, Func<T, float> ToScalar, Func<float, T> FromScalar)
{
    public SpringAnimation<T> WithEpsilon(float epsilon) => this with { Epsilon = epsilon };

    public SpringAnimation<T> WithPlayback(SpringPlayback playback) => this with { Playback = playback };

    /// <summary>Starts a newly mounted spring at <paramref name="initial"/> instead of at its target.</summary>
    public SpringAnimation<T> From(T initial) => this with { Initial = ToScalar(initial) };
}

/// <summary>Starts spring animations: <c>SpringAnimation.New(config).To(px(100))</c>.</summary>
public readonly record struct SpringAnimation(SpringConfig Config)
{
    public static SpringAnimation New(SpringConfig config) => new(config);

    private SpringAnimation<T> ToTarget<T>(T target, Func<T, float> toScalar, Func<float, T> fromScalar) =>
        new(Config, target, SpringConfig.DefaultEpsilon, null, SpringPlayback.Running, toScalar, fromScalar);

    public SpringAnimation<float> To(float target) => ToTarget(target, static v => v, static v => v);

    public SpringAnimation<Pixels> To(Pixels target) => ToTarget(target, static v => v.Value, static v => new Pixels(v));

    public SpringAnimation<Rems> To(Rems target) => ToTarget(target, static v => v.Value, static v => new Rems(v));

    public SpringAnimation<AnimationPhase> To(AnimationPhase target) => ToTarget(target, static v => v.Value, static v => new AnimationPhase(v));

    /// <summary>A spring toward phase 1 when <paramref name="target"/> is true, else 0.</summary>
    public SpringAnimation<AnimationPhase> To(bool target) => To((AnimationPhase)target);
}
