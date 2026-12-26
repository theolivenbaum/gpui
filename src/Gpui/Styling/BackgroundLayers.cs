namespace Gpui;

/// <summary>Port-only: a box of an element's box model (CSS <c>background-origin</c>/<c>background-clip</c> values).</summary>
public enum BackgroundBox : byte
{
    BorderBox,
    PaddingBox,
    ContentBox,
}

/// <summary>Port-only: how a background image repeats along one axis (CSS <c>background-repeat</c> keywords).</summary>
public enum BackgroundRepeatStyle : byte
{
    /// <summary>Copies of the image cover the axis, positioned by <c>background-position</c>.</summary>
    Repeat,
    /// <summary>As many whole copies as fit, the first and last at the area's edges, the space spread between them.</summary>
    Space,
    /// <summary>The image is scaled so a whole number of copies fit.</summary>
    Round,
    /// <summary>One copy.</summary>
    NoRepeat,
}

/// <summary>Port-only: the kind of a <see cref="BackgroundSize"/>.</summary>
public enum BackgroundSizeKind : byte
{
    /// <summary>A width and a height, each a length, a fraction of the positioning area, or auto.</summary>
    Explicit,
    /// <summary>The image scaled, keeping its ratio, to cover the positioning area.</summary>
    Cover,
    /// <summary>The image scaled, keeping its ratio, to fit inside the positioning area.</summary>
    Contain,
}

/// <summary>Port-only: CSS <c>background-size</c> (also <c>mask-size</c>). Fractions are of the positioning area.</summary>
public readonly record struct BackgroundSize(BackgroundSizeKind Kind, Length Width, Length Height)
{
    /// <summary><c>auto</c>: the image's own size.</summary>
    public static BackgroundSize Auto => new(BackgroundSizeKind.Explicit, Length.Auto, Length.Auto);

    public static BackgroundSize Cover => new(BackgroundSizeKind.Cover, Length.Auto, Length.Auto);

    public static BackgroundSize Contain => new(BackgroundSizeKind.Contain, Length.Auto, Length.Auto);

    /// <summary>An explicit size; either side may be <see cref="Length.Auto"/>.</summary>
    public static BackgroundSize Of(Length width, Length height) => new(BackgroundSizeKind.Explicit, width, height);
}

/// <summary>
/// Port-only: where one copy of a tiled image goes and how copies repeat (logical pixels): the copy at
/// <see cref="Origin"/> of <see cref="Tile"/> size, further copies every <see cref="Step"/> along the repeated axes.
/// </summary>
public readonly record struct BackgroundTileGeometry(Point<Pixels> Origin, Size<Pixels> Tile, Size<Pixels> Step, bool RepeatX, bool RepeatY)
{
    /// <summary>
    /// CSS background sizing and positioning (CSS Backgrounds 3 §3.6-3.9) of an image of <paramref name="intrinsic"/>
    /// size (null or non-positive: none, e.g. a gradient) in the positioning <paramref name="area"/>.
    /// </summary>
    public static BackgroundTileGeometry Resolve(BackgroundSize size, DefiniteLength positionX, DefiniteLength positionY,
        BackgroundRepeatStyle repeatX, BackgroundRepeatStyle repeatY, Bounds<Pixels> area, Size<Pixels>? intrinsic, Pixels remSize)
    {
        float aw = area.Size.Width.Value, ah = area.Size.Height.Value;
        float iw = intrinsic?.Width.Value ?? 0, ih = intrinsic?.Height.Value ?? 0;
        bool hasRatio = iw > 0 && ih > 0;
        float w, h;
        bool autoWidth = false, autoHeight = false;
        switch (size.Kind)
        {
            case BackgroundSizeKind.Cover:
            case BackgroundSizeKind.Contain:
                if (hasRatio)
                {
                    float scale = size.Kind == BackgroundSizeKind.Cover ? MathF.Max(aw / iw, ah / ih) : MathF.Min(aw / iw, ah / ih);
                    (w, h) = (iw * scale, ih * scale);
                }
                else
                {
                    (w, h) = (aw, ah);
                }
                break;
            case BackgroundSizeKind.Explicit:
            {
                float? ew = Definite(size.Width, aw, remSize), eh = Definite(size.Height, ah, remSize);
                autoWidth = ew is null;
                autoHeight = eh is null;
                (w, h) = (ew, eh) switch
                {
                    ({ } sw, { } sh) => (sw, sh),
                    ({ } sw, null) => (sw, hasRatio ? sw * ih / iw : ih > 0 ? ih : ah),
                    (null, { } sh) => (hasRatio ? sh * iw / ih : iw > 0 ? iw : aw, sh),
                    (null, null) => (iw > 0 ? iw : aw, ih > 0 ? ih : ah),
                };
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(size));
        }
        // `round`: a whole number of copies fit the area; a lone rounded axis rescales an auto other side by the ratio.
        float w0 = w, h0 = h;
        if (repeatX == BackgroundRepeatStyle.Round && w > 0 && aw > 0)
        {
            w = aw / MathF.Max(1, MathF.Round(aw / w, MidpointRounding.AwayFromZero));
        }
        if (repeatY == BackgroundRepeatStyle.Round && h > 0 && ah > 0)
        {
            h = ah / MathF.Max(1, MathF.Round(ah / h, MidpointRounding.AwayFromZero));
        }
        if (repeatX == BackgroundRepeatStyle.Round && repeatY != BackgroundRepeatStyle.Round && autoHeight && w0 > 0)
        {
            h = h0 * w / w0;
        }
        else if (repeatY == BackgroundRepeatStyle.Round && repeatX != BackgroundRepeatStyle.Round && autoWidth && h0 > 0)
        {
            w = w0 * h / h0;
        }
        (float x, float stepX, bool rx) = Axis(repeatX, positionX, aw, w, remSize);
        (float y, float stepY, bool ry) = Axis(repeatY, positionY, ah, h, remSize);
        return new BackgroundTileGeometry(new Point<Pixels>(area.Origin.X.Value + x, area.Origin.Y.Value + y), new Size<Pixels>(w, h),
            new Size<Pixels>(stepX, stepY), rx, ry);
    }

    private static (float Offset, float Step, bool Repeat) Axis(BackgroundRepeatStyle repeat, DefiniteLength position, float area, float tile, Pixels rem)
    {
        float Position() => position.Kind switch
        {
            DefiniteLengthKind.Absolute => position.Absolute.ToPixels(rem).Value,
            DefiniteLengthKind.Fraction => (area - tile) * position.FractionValue,
            DefiniteLengthKind.Calc => ((area - tile) * position.FractionValue) + position.Absolute.ToPixels(rem).Value,
        };
        switch (repeat)
        {
            case BackgroundRepeatStyle.Repeat:
            case BackgroundRepeatStyle.Round:
                return (Position(), tile, true);
            case BackgroundRepeatStyle.Space:
            {
                float count = tile > 0 ? MathF.Floor(area / tile) : 0;
                if (count >= 2)
                {
                    // background-position is ignored: the first copy starts at the area's edge.
                    return (0, tile + ((area - (count * tile)) / (count - 1)), true);
                }
                return (Position(), tile, false);
            }
            case BackgroundRepeatStyle.NoRepeat:
                return (Position(), tile, false);
            default:
                throw new ArgumentOutOfRangeException(nameof(repeat));
        }
    }

    private static float? Definite(Length length, float basis, Pixels rem) => length.Kind switch
    {
        LengthKind.Auto => null,
        LengthKind.Definite => length.Definite.Kind switch
        {
            DefiniteLengthKind.Absolute => length.Definite.Absolute.ToPixels(rem).Value,
            DefiniteLengthKind.Fraction => basis * length.Definite.FractionValue,
            DefiniteLengthKind.Calc => (basis * length.Definite.FractionValue) + length.Definite.Absolute.ToPixels(rem).Value,
        },
    };
}

/// <summary>
/// Port-only: one CSS background layer above an element's background color: an image (<see cref="Image"/>, raster or
/// SVG; SVGs are rasterized at the device size of a copy) or a fill (<see cref="Fill"/>, e.g. a gradient). Images take
/// <see cref="Size"/>, <see cref="PositionX"/>/<see cref="PositionY"/> (lengths, or fractions as CSS percentages:
/// <c>(area - tile) × p</c>), <see cref="RepeatX"/>/<see cref="RepeatY"/> and <see cref="Origin"/> (the positioning
/// area) as CSS does; every layer is painted inside <see cref="Clip"/> rounded by the element's corner radii (shrunk by
/// the border and padding for the inner boxes). A fill is painted over the whole clip box with its own geometry
/// (<see cref="Background.WithTile"/> tiles relative to the clip box). Build layers once (they are immutable).
/// </summary>
public sealed record BackgroundLayer
{
    /// <summary>The image; null for a fill layer.</summary>
    public ImageSource? Image { get; init; }

    /// <summary>A fill painted instead of an image (a gradient, a color).</summary>
    public Background? Fill { get; init; }

    public BackgroundSize Size { get; init; } = BackgroundSize.Auto;

    public DefiniteLength PositionX { get; init; }

    public DefiniteLength PositionY { get; init; }

    public BackgroundRepeatStyle RepeatX { get; init; }

    public BackgroundRepeatStyle RepeatY { get; init; }

    /// <summary>The positioning area (CSS <c>background-origin</c>; the padding box by default).</summary>
    public BackgroundBox Origin { get; init; } = BackgroundBox.PaddingBox;

    /// <summary>The painting area (CSS <c>background-clip</c>; the border box by default).</summary>
    public BackgroundBox Clip { get; init; } = BackgroundBox.BorderBox;

    /// <summary>An image layer with CSS's defaults (auto size, top left, repeated, padding-box origin, border-box clip).</summary>
    public static BackgroundLayer FromImage(ImageSource image) => new() { Image = image };

    /// <summary>A fill layer (a gradient or a color) painted over the clip box.</summary>
    public static BackgroundLayer FromFill(Background fill) => new() { Fill = fill };

    /// <summary>A mask layer of an image (CSS <c>mask-image</c>: origin and clip are the border box).</summary>
    public static BackgroundLayer MaskFromImage(ImageSource image) => new() { Image = image, Origin = BackgroundBox.BorderBox };

    /// <summary>A mask layer of a fill, e.g. a gradient fading to transparent (CSS <c>mask-image: linear-gradient(...)</c>).</summary>
    public static BackgroundLayer MaskFromFill(Background fill) => new() { Fill = fill, Origin = BackgroundBox.BorderBox };

    /// <summary>Both axes' repeat (CSS <c>background-repeat</c> with one keyword).</summary>
    public BackgroundLayer WithRepeat(BackgroundRepeatStyle repeat) => this with { RepeatX = repeat, RepeatY = repeat };

    /// <summary>The copy geometry in the positioning area <paramref name="area"/> for an image of <paramref name="intrinsic"/> size.</summary>
    public BackgroundTileGeometry Resolve(Bounds<Pixels> area, Size<Pixels>? intrinsic, Pixels remSize) =>
        BackgroundTileGeometry.Resolve(Size, PositionX, PositionY, RepeatX, RepeatY, area, intrinsic, remSize);
}

/// <summary>Port-only: how the edge and middle parts of a <see cref="BorderImage"/> fill their areas (CSS <c>border-image-repeat</c>).</summary>
public enum BorderImageRepeat : byte
{
    /// <summary>Scaled to fill the area.</summary>
    Stretch,
    /// <summary>Tiled, centered in the area, cut at its ends.</summary>
    Repeat,
    /// <summary>Tiled, scaled so a whole number of tiles fill the area.</summary>
    Round,
    /// <summary>Tiled with whole tiles only, the extra space spread around them.</summary>
    Space,
}

/// <summary>Port-only: the kind of a <see cref="BorderImageLength"/>.</summary>
public enum BorderImageLengthKind : byte
{
    /// <summary>A multiple of the side's border width (CSS's unitless numbers).</summary>
    Number,
    /// <summary>A length in logical pixels.</summary>
    Pixels,
    /// <summary>A fraction of the border image area's width (left/right) or height (top/bottom); widths only.</summary>
    Fraction,
    /// <summary>The slice's own size (CSS <c>auto</c>); widths only.</summary>
    Auto,
}

/// <summary>Port-only: one side of <c>border-image-width</c> or <c>border-image-outset</c>.</summary>
public readonly record struct BorderImageLength(BorderImageLengthKind Kind, float Value)
{
    public static BorderImageLength Number(float multiple) => new(BorderImageLengthKind.Number, multiple);

    public static BorderImageLength Px(float pixels) => new(BorderImageLengthKind.Pixels, pixels);

    public static BorderImageLength Fraction(float fraction) => new(BorderImageLengthKind.Fraction, fraction);

    public static BorderImageLength Auto => new(BorderImageLengthKind.Auto, 0);

    public static implicit operator BorderImageLength(Pixels px) => Px(px.Value);
}

/// <summary>
/// Port-only: CSS <c>border-image</c>: <see cref="Image"/> cut into nine parts by <see cref="Slice"/> (image pixels, or
/// fractions of its size when <see cref="SliceInFractions"/>; <see cref="Fill"/> keeps the middle part) and drawn
/// into the border image area (the border box grown by <see cref="Outset"/>) with edges <see cref="Width"/> wide (by
/// default the border widths), edge and middle parts filling their areas as <see cref="RepeatX"/>/<see cref="RepeatY"/>
/// say. While the image is loaded it is drawn instead of the element's border (whose widths still lay the element
/// out). Not clipped by corner radii, as in CSS. Build once (immutable).
/// </summary>
public sealed record BorderImage
{
    public required ImageSource Image { get; init; }

    /// <summary>Top, right, bottom, left insets into the image (CSS <c>border-image-slice</c>; 100% by default).</summary>
    public Edges<float> Slice { get; init; } = new(1, 1, 1, 1);

    /// <summary>Whether <see cref="Slice"/> holds fractions of the image's size (CSS percentages) instead of image pixels.</summary>
    public bool SliceInFractions { get; init; } = true;

    /// <summary>Whether the middle part is drawn (CSS <c>fill</c>).</summary>
    public bool Fill { get; init; }

    /// <summary>Top, right, bottom, left edge widths (CSS <c>border-image-width</c>; <c>1</c>, the border widths, by default).</summary>
    public Edges<BorderImageLength> Width { get; init; } = new(BorderImageLength.Number(1), BorderImageLength.Number(1), BorderImageLength.Number(1), BorderImageLength.Number(1));

    /// <summary>How far the area extends past the border box per side (CSS <c>border-image-outset</c>; numbers multiply the border width).</summary>
    public Edges<BorderImageLength> Outset { get; init; } = new(BorderImageLength.Number(0), BorderImageLength.Number(0), BorderImageLength.Number(0), BorderImageLength.Number(0));

    public BorderImageRepeat RepeatX { get; init; }

    public BorderImageRepeat RepeatY { get; init; }

    /// <summary>A border image sliced <paramref name="slice"/> image pixels in from every side (CSS <c>border-image: url() N</c>).</summary>
    public static BorderImage FromImage(ImageSource image, float slice, BorderImageRepeat repeat = BorderImageRepeat.Stretch) => new()
    {
        Image = image,
        Slice = new(slice, slice, slice, slice),
        SliceInFractions = false,
        RepeatX = repeat,
        RepeatY = repeat,
    };
}
