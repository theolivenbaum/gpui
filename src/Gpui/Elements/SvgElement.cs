namespace Gpui;

/// <summary>
/// A transformation of a painted SVG around its center (Rust's <c>Transformation</c>). It
/// affects only rendering, not layout or hit testing.
/// </summary>
public readonly record struct Transformation(float ScaleX, float ScaleY, Point<Pixels> Translate, Radians Rotate, float Alpha)
{
    public static Transformation Identity => new(1, 1, default, default, 1);

    public static Transformation Scale(float x, float y) => Identity with { ScaleX = x, ScaleY = y };

    public static Transformation Translation(Point<Pixels> offset) => Identity with { Translate = offset };

    public static Transformation Rotation(Radians angle) => Identity with { Rotate = angle };

    /// <summary>Fades the SVG to <paramref name="alpha"/> (multiplied into its color).</summary>
    public static Transformation Opacity(float alpha) => Identity with { Alpha = alpha };

    public Transformation WithAlpha(float alpha) => this with { Alpha = alpha };

    public Transformation WithScaling(float x, float y) => this with { ScaleX = x, ScaleY = y };

    public Transformation WithTranslation(Point<Pixels> offset) => this with { Translate = offset };

    public Transformation WithRotation(Radians angle) => this with { Rotate = angle };

    /// <summary>The device-space matrix for an SVG centered at <paramref name="center"/>.</summary>
    public TransformationMatrix ToMatrix(Point<Pixels> center, float scaleFactor)
    {
        float cx = center.X.Value * scaleFactor, cy = center.Y.Value * scaleFactor;
        // Read bottom-up: move the center to the origin, scale, rotate, move back and translate.
        return TransformationMatrix.Translation(cx + (Translate.X.Value * scaleFactor), cy + (Translate.Y.Value * scaleFactor))
            .Compose(TransformationMatrix.Rotation(Rotate))
            .Compose(TransformationMatrix.Scaling(ScaleX, ScaleY))
            .Compose(TransformationMatrix.Translation(-cx, -cy));
    }
}

/// <summary>
/// An SVG icon (Rust's <c>svg()</c>): rendered as a monochrome mask tinted with the element's
/// text color (<c>.TextColor(...)</c>), from an asset path or raw bytes.
/// </summary>
public sealed class SvgElement : Div
{
    private string? _path;
    private string? _externalPath;
    private byte[]? _data;
    private string? _dataPath;
    private Transformation? _transformation;
    private TimedTransformation? _timed;

    /// <summary>The asset path of the SVG in the app's <see cref="IAssetSource"/>.</summary>
    public SvgElement Path(string path)
    {
        _path = path;
        return this;
    }

    /// <summary>A file system path to the SVG, loaded asynchronously.</summary>
    public SvgElement ExternalPath(string path)
    {
        _externalPath = path;
        return this;
    }

    /// <summary>Raw SVG bytes; cached by their content hash.</summary>
    public SvgElement Data(byte[] data)
    {
        _data = data;
        _dataPath = SvgRenderer.DataPath(data);
        return this;
    }

    public SvgElement WithTransformation(Transformation transformation)
    {
        _transformation = transformation;
        return this;
    }

    /// <summary>
    /// Animates the SVG's transformation over time without the view re-rendering its elements'
    /// state (Rust's <c>with_timed_transformation</c>). With reduced motion it stays at its first pose.
    /// </summary>
    public SvgElement WithTimedTransformation(TimedTransformation transformation)
    {
        _timed = transformation;
        return this;
    }

    public new SvgElement WithId(ElementId id)
    {
        base.WithId(id);
        return this;
    }

    protected override void PaintContent(Bounds<Pixels> bounds, in Style style, Window window, App cx)
    {
        if (style.Text?.Color is not { } color)
        {
            return;
        }
        Transformation? t = _transformation;
        if (_timed is { } timed)
        {
            if (timed.IsAnimated && !cx.ReduceMotion)
            {
                t = timed.At(cx.ForegroundExecutor.Now - cx.SyncedAnimationEpoch);
                TimedTransformation.ScheduleNextFrame(timed, window, cx);
            }
            else
            {
                t = timed.Initial;
            }
        }
        TransformationMatrix matrix = t is { } tt ? tt.ToMatrix(bounds.Center, window.ScaleFactor) : TransformationMatrix.Unit;
        Hsla tinted = color.Opacity(t?.Alpha ?? 1);
        if (_data is not null && _dataPath is not null)
        {
            window.PaintSvg(bounds, _dataPath, _data, matrix, tinted);
        }
        else if (_externalPath is not null)
        {
            if (window.UseAsset<ExternalSvgLoader, string, byte[]?>(_externalPath) is { } bytes)
            {
                window.PaintSvg(bounds, "__external_svg__" + _externalPath, bytes, matrix, tinted);
            }
        }
        else if (_path is not null)
        {
            window.PaintSvg(bounds, _path, null, matrix, tinted);
        }
    }
}

/// <summary>The easing of one value of a <see cref="TimedTransformation"/> (Rust's <c>transformation::Easing</c>).</summary>
public enum TransformationEasing : byte
{
    Linear,
    Quadratic,
    EaseInOut,
    EaseOutQuint,
    Heartbeat,
}

/// <summary>
/// A transformation that repeats from <see cref="From"/> to <see cref="To"/> every <see cref="Period"/>
/// on the app's shared animation clock, each value with its own easing (Rust's <c>TimedTransformation</c>).
/// </summary>
public readonly record struct TimedTransformation(TimeSpan Period)
{
    public Transformation From { get; init; } = Transformation.Identity;

    public Transformation To { get; init; } = Transformation.Identity;

    public TransformationEasing ScaleEasing { get; init; }

    public TransformationEasing TranslationEasing { get; init; }

    public TransformationEasing RotationEasing { get; init; }

    public TransformationEasing AlphaEasing { get; init; }

    /// <summary>Runs forward then backward in each period instead of jumping back.</summary>
    public bool Alternates { get; init; }

    /// <summary>The shortest time between two frames of this animation, from <see cref="WithMaxFps"/>.</summary>
    public TimeSpan? MinFrameInterval { get; init; }

    /// <summary>A full clockwise turn every <paramref name="period"/>, starting at <paramref name="from"/>.</summary>
    public static TimedTransformation Rotation(TimeSpan period, Transformation from) =>
        new TimedTransformation(period) { From = from, To = from.WithRotation(new Radians(from.Rotate.Value + (2 * MathF.PI))) };

    public static implicit operator TimedTransformation(Transformation transformation) =>
        new(TimeSpan.Zero) { From = transformation, To = transformation };

    public TimedTransformation WithFrom(Transformation transformation) => this with { From = transformation };

    public TimedTransformation WithTo(Transformation transformation) => this with { To = transformation };

    public TimedTransformation WithEasing(TransformationEasing easing) =>
        this with { ScaleEasing = easing, TranslationEasing = easing, RotationEasing = easing, AlphaEasing = easing };

    public TimedTransformation WithScaleEasing(TransformationEasing easing) => this with { ScaleEasing = easing };

    public TimedTransformation WithTranslationEasing(TransformationEasing easing) => this with { TranslationEasing = easing };

    public TimedTransformation WithRotationEasing(TransformationEasing easing) => this with { RotationEasing = easing };

    public TimedTransformation WithAlphaEasing(TransformationEasing easing) => this with { AlphaEasing = easing };

    public TimedTransformation Alternate() => this with { Alternates = true };

    /// <summary>Redraws at most <paramref name="maxFps"/> times a second; values that aren't finite and positive are ignored.</summary>
    public TimedTransformation WithMaxFps(float maxFps) =>
        float.IsFinite(maxFps) && maxFps > 0 ? this with { MinFrameInterval = TimeSpan.FromSeconds(1.0 / maxFps) } : this;

    /// <summary>The pose drawn when the transformation doesn't animate, e.g. with reduced motion.</summary>
    public Transformation Initial => From;

    public bool IsAnimated => Period > TimeSpan.Zero && From != To;

    /// <summary>The pose <paramref name="elapsed"/> after the shared animation clock started.</summary>
    public Transformation At(TimeSpan elapsed)
    {
        if (Period <= TimeSpan.Zero)
        {
            return From;
        }
        long ticks = elapsed.Ticks % Period.Ticks;
        float delta = (float)((double)(ticks < 0 ? ticks + Period.Ticks : ticks) / Period.Ticks);
        if (Alternates)
        {
            delta = 1f - MathF.Abs((2f * delta) - 1f);
        }
        float Lerp(float from, float to, TransformationEasing easing) => from + ((to - from) * Apply(easing, delta));
        return new Transformation(
            Lerp(From.ScaleX, To.ScaleX, ScaleEasing),
            Lerp(From.ScaleY, To.ScaleY, ScaleEasing),
            new Point<Pixels>(new Pixels(Lerp(From.Translate.X.Value, To.Translate.X.Value, TranslationEasing)), new Pixels(Lerp(From.Translate.Y.Value, To.Translate.Y.Value, TranslationEasing))),
            new Radians(Lerp(From.Rotate.Value, To.Rotate.Value, RotationEasing)),
            Lerp(From.Alpha, To.Alpha, AlphaEasing));
    }

    private static float Apply(TransformationEasing easing, float delta) => easing switch
    {
        TransformationEasing.Linear => Easing.Linear(delta),
        TransformationEasing.Quadratic => Easing.Quadratic(delta),
        TransformationEasing.EaseInOut => Easing.EaseInOut(delta),
        TransformationEasing.EaseOutQuint => 1f - MathF.Pow(1f - delta, 5),
        TransformationEasing.Heartbeat => Easing.Heartbeat(delta),
    };

    private sealed class Wake
    {
        public TimeSpan? Due;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, Wake> s_wakes = new();

    /// <summary>
    /// Asks for the next frame of an animated SVG: right away, or after its minimum frame interval.
    /// Rust moves animated sprites in the retained scene without painting again; this port redraws the window.
    /// </summary>
    internal static void ScheduleNextFrame(TimedTransformation timed, Window window, App cx)
    {
        if (timed.MinFrameInterval is not { } interval)
        {
            window.RequestAnimationFrame();
            return;
        }
        var executor = cx.ForegroundExecutor;
        TimeSpan now = executor.Now;
        TimeSpan deadline = now + interval;
        Wake wake = s_wakes.GetOrCreateValue(window);
        if (wake.Due is { } due && now < due && due <= deadline)
        {
            return;
        }
        wake.Due = deadline;
        _ = executor.Spawn(async () =>
        {
            while (executor.Now < deadline)
            {
                await executor.Timer(deadline - executor.Now);
            }
            if (wake.Due == deadline)
            {
                wake.Due = null;
                window.Refresh();
            }
        });
    }
}

/// <summary>Reads SVG files from disk on the background executor.</summary>
public sealed class ExternalSvgLoader : IAsset<string, byte[]?>
{
    public static Task<byte[]?> Load(string source, App cx) =>
        cx.BackgroundExecutor.Run(() =>
        {
            try
            {
                return File.Exists(source) ? File.ReadAllBytes(source) : null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        });
}
