namespace Gpui;

/// <summary>Cross-frame state of an <see cref="Img"/> with an id: animation and loading progress.</summary>
internal sealed class ImgState
{
    public int FrameIndex;
    public TimeSpan? LastFrameTime;
    public TimeSpan? StartedLoading;
}

/// <summary>
/// An image element (Rust's <c>img()</c>): shows a decoded <see cref="RenderImage"/>, an encoded
/// <see cref="Image"/>, or a resource loaded and decoded on the background executor. Sizes to the
/// image unless styled otherwise, fits it with <see cref="Gpui.ObjectFit"/>, clips it to the
/// element's rounded corners, and plays animated GIFs when it has an id.
/// </summary>
public sealed class Img : Div
{
    /// <summary>How long a load may take before the <see cref="WithLoading"/> element shows.</summary>
    public static readonly TimeSpan LoadingDelay = TimeSpan.FromMilliseconds(200);

    private ImageSource _source;
    private ObjectFit _objectFit = Gpui.ObjectFit.Contain;
    private bool _grayscale;
    private Func<IIntoElement>? _loading;
    private Func<IIntoElement>? _fallback;
    private IImageCache? _imageCache;
    private int _frameIndex;
    private bool _hasReplacement;

    public Img(ImageSource source) => _source = source;

    public ImageSource Source => _source;

    /// <summary>Gives the image an id so animation state persists across frames.</summary>
    public new Img WithId(ElementId id)
    {
        base.WithId(id);
        return this;
    }

    public Img Grayscale(bool grayscale = true)
    {
        _grayscale = grayscale;
        return this;
    }

    public Img ObjectFit(ObjectFit fit)
    {
        _objectFit = fit;
        return this;
    }

    /// <summary>Shown when the image fails to load.</summary>
    public Img WithFallback(Func<IIntoElement> fallback)
    {
        _fallback = fallback;
        return this;
    }

    /// <summary>Shown while the image loads, once loading has taken longer than <see cref="LoadingDelay"/>.</summary>
    public Img WithLoading(Func<IIntoElement> loading)
    {
        _loading = loading;
        return this;
    }

    /// <summary>Loads resources through <paramref name="cache"/> instead of the app-wide asset cache.</summary>
    public new Img ImageCache<TCache>(Entity<TCache> cache) where TCache : class, IImageCache
    {
        _imageCache = new EntityImageCache<TCache>(cache);
        return this;
    }

    protected override void RefineLayoutStyle(GlobalElementId? id, ref Style style, Window window, App cx)
    {
        ImgState? state = id is { } gid ? window.ElementState<ImgState>(gid) : null;
        int frameIndex = state?.FrameIndex ?? 0;
        ImageResult? result = _source.UseData(window.ResolveImageCache(_imageCache), window, cx);
        _hasReplacement = false;
        switch (result)
        {
            case { Image: { } data }:
            {
                int frameCount = data.FrameCount;
                if (state is not null)
                {
                    state.FrameIndex = Math.Min(state.FrameIndex, Math.Max(frameCount - 1, 0));
                    if (frameCount > 1 && window.IsActive)
                    {
                        TimeSpan now = cx.ForegroundExecutor.Now;
                        if (state.LastFrameTime is { } last)
                        {
                            TimeSpan elapsed = now - last;
                            TimeSpan duration = data.FrameDuration(state.FrameIndex);
                            if (elapsed >= duration)
                            {
                                state.FrameIndex = (state.FrameIndex + 1) % frameCount;
                                state.LastFrameTime = now - (elapsed - duration);
                            }
                        }
                        else
                        {
                            state.LastFrameTime = now;
                        }
                    }
                    else
                    {
                        state.LastFrameTime = null;
                    }
                    state.StartedLoading = null;
                    frameIndex = state.FrameIndex;
                }
                Size<Pixels> imageSize = data.RenderSize(frameIndex);
                if (imageSize.Width.Value > 0 && imageSize.Height.Value > 0)
                {
                    // With one dimension and an explicit ratio, leave the other automatic so layout resolves it.
                    bool useIntrinsic = style.AspectRatio is null || (style.Size.Width.Kind == LengthKind.Auto && style.Size.Height.Kind == LengthKind.Auto);
                    // Taffy ignores the ratio when both sizes are definite; our block layout doesn't, so only
                    // set it when a dimension is left to it.
                    if (style.Size.Width.Kind == LengthKind.Auto || style.Size.Height.Kind == LengthKind.Auto)
                    {
                        style.AspectRatio ??= imageSize.Width.Value / imageSize.Height.Value;
                    }
                    Pixels rem = window.RemSize;
                    if (useIntrinsic && style.Size.Width.Kind == LengthKind.Auto)
                    {
                        Length width = AbsoluteHeight(style.Size.Height, rem) is { } h
                            ? new Pixels(imageSize.Width.Value * h / imageSize.Height.Value)
                            : imageSize.Width;
                        style.Size = style.Size with { Width = width };
                    }
                    if (useIntrinsic && style.Size.Height.Kind == LengthKind.Auto)
                    {
                        Length height = AbsoluteHeight(style.Size.Width, rem) is { } w
                            ? new Pixels(imageSize.Height.Value * w / imageSize.Width.Value)
                            : imageSize.Height;
                        style.Size = style.Size with { Height = height };
                    }
                }
                if (id is not null && frameCount > 1 && window.IsActive)
                {
                    window.RequestAnimationFrame();
                }
                break;
            }
            case { Error: not null }:
                if (_fallback is not null)
                {
                    Child(_fallback());
                    _hasReplacement = true;
                }
                if (state is not null)
                {
                    state.StartedLoading = null;
                }
                break;
            default:
                if (state is not null)
                {
                    TimeSpan now = cx.ForegroundExecutor.Now;
                    if (state.StartedLoading is { } started)
                    {
                        if (now - started >= LoadingDelay && _loading is not null)
                        {
                            Child(_loading());
                            _hasReplacement = true;
                        }
                    }
                    else
                    {
                        state.StartedLoading = now;
                        if (_loading is not null && window.CurrentView is { } view)
                        {
                            // Redraw once the delay passes so the loading element can appear.
                            _ = cx.Spawn(async async =>
                            {
                                await async.BackgroundExecutor.Timer(LoadingDelay);
                                async.Update(app => app.Notify(view));
                            });
                        }
                    }
                }
                break;
        }
        _frameIndex = frameIndex;
    }

    private static float? AbsoluteHeight(Length length, Pixels rem) =>
        length.Kind == LengthKind.Definite && length.Definite.Kind == DefiniteLengthKind.Absolute
            ? length.Definite.Absolute.ToPixels(rem).Value
            : null;

    protected override void PaintContent(Bounds<Pixels> bounds, in Style style, Window window, App cx)
    {
        if (_hasReplacement)
        {
            return; // the replacement child paints instead
        }
        if (_source.UseData(window.ResolveImageCache(_imageCache), window, cx) is not { Image: { } data } || data.FrameCount == 0)
        {
            return;
        }
        int frame = Math.Min(_frameIndex, data.FrameCount - 1);
        // The size the image is displayed at: SVGs are rasterized above it (upstream #929).
        Bounds<Pixels> imageBounds = _objectFit.Fit(bounds, data.RenderSize(frame));
        Pixels rem = window.RemSize;
        Corners<AbsoluteLength> r = style.CornerRadii;
        var radii = new Corners<Pixels>(r.TopLeft.ToPixels(rem), r.TopRight.ToPixels(rem), r.BottomRight.ToPixels(rem), r.BottomLeft.ToPixels(rem));
        window.PaintImage(bounds, imageBounds, radii, data, frame, _grayscale);
    }
}

public static class ObjectFitExtensions
{
    /// <summary>Where an image of <paramref name="imageSize"/> pixels goes inside <paramref name="bounds"/>.</summary>
    public static Bounds<Pixels> GetBounds(this ObjectFit fit, Bounds<Pixels> bounds, Size<DevicePixels> imageSize) =>
        fit.Fit(bounds, new Size<Pixels>(imageSize.Width.Value, imageSize.Height.Value));

    /// <summary>Like <see cref="GetBounds"/>, with the size the image is displayed at (Rust's <c>ObjectFit::fit</c>).</summary>
    public static Bounds<Pixels> Fit(this ObjectFit fit, Bounds<Pixels> bounds, Size<Pixels> imageSize)
    {
        float iw = imageSize.Width.Value, ih = imageSize.Height.Value;
        float bw = bounds.Size.Width.Value, bh = bounds.Size.Height.Value;
        if (iw <= 0 || ih <= 0 || bw <= 0 || bh <= 0)
        {
            return bounds;
        }
        float imageRatio = iw / ih;
        float boundsRatio = bw / bh;
        Bounds<Pixels> Centered(float w, float h) =>
            new(new Point<Pixels>(bounds.Origin.X.Value + ((bw - w) / 2), bounds.Origin.Y.Value + ((bh - h) / 2)), new Size<Pixels>(w, h));
        (float W, float H) Contain() => boundsRatio > imageRatio ? (iw * (bh / ih), bh) : (bw, ih * (bw / iw));
        switch (fit)
        {
            case ObjectFit.Fill:
                return bounds;
            case ObjectFit.Contain:
            {
                (float w, float h) = Contain();
                return Centered(w, h);
            }
            case ObjectFit.ScaleDown:
            {
                if (iw > bw || ih > bh)
                {
                    (float w, float h) = Contain();
                    return Centered(w, h);
                }
                return Centered(iw, ih);
            }
            case ObjectFit.Cover:
            {
                (float w, float h) = boundsRatio > imageRatio ? (bw, ih * (bw / iw)) : (iw * (bh / ih), bh);
                return Centered(w, h);
            }
            case ObjectFit.None:
                // At the top left corner, unscaled, as in Rust (not centered like CSS `object-fit: none`).
                return new Bounds<Pixels>(bounds.Origin, new Size<Pixels>(iw, ih));
        }
        return bounds;
    }
}
