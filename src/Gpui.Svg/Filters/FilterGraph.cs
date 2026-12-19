namespace Gpui.Svg.Filters;

// The vocabulary of filter graphs: a port of the `filtra_types` crate (0.1.1) that resvg 0.51 uses.

/// <summary>A rectangle in user space.</summary>
internal readonly record struct FilterRect(float X, float Y, float Width, float Height)
{
    public static FilterRect FromLtrb(float left, float top, float right, float bottom) => new(left, top, right - left, bottom - top);

    public float Right => X + Width;

    public float Bottom => Y + Height;

    public FilterRect Outset(float amount) => new(X - amount, Y - amount, Width + (2 * amount), Height + (2 * amount));

    public FilterRect Union(FilterRect other) =>
        FromLtrb(MathF.Min(X, other.X), MathF.Min(Y, other.Y), MathF.Max(Right, other.Right), MathF.Max(Bottom, other.Bottom));
}

/// <summary>A rectangle of whole pixels, from (X0, Y0) inclusive to (X1, Y1) exclusive.</summary>
internal readonly record struct IntRect(int X0, int Y0, int X1, int Y1)
{
    public int Width => (int)Math.Clamp((long)X1 - X0, 0, int.MaxValue);

    public int Height => (int)Math.Clamp((long)Y1 - Y0, 0, int.MaxValue);

    public bool IsEmpty => X0 >= X1 || Y0 >= Y1;

    public IntRect Intersect(IntRect other) => new(Math.Max(X0, other.X0), Math.Max(Y0, other.Y0), Math.Min(X1, other.X1), Math.Min(Y1, other.Y1));

    public bool Contains(int x, int y) => x >= X0 && x < X1 && y >= Y0 && y < Y1;
}

/// <summary>A straight-alpha color in gamma-encoded sRGB.</summary>
internal readonly record struct FilterColor(float R, float G, float B, float A)
{
    public static FilterColor Black => new(0, 0, 0, 1);

    public static FilterColor White => new(1, 1, 1, 1);

    public static FilterColor Transparent => new(0, 0, 0, 0);

    public FilterColor WithOpacity(float opacity) => this with { A = Math.Clamp(A, 0, 1) * Math.Clamp(opacity, 0, 1) };
}

internal enum ColorInterpolation : byte
{
    Auto,
    Srgb,
    LinearRgb,
}

internal enum FilterInputKind : byte
{
    SourceGraphic,
    SourceAlpha,
    Result,
}

/// <summary>An input of a filter primitive: a standard input or an earlier node's result.</summary>
internal readonly record struct FilterInput(FilterInputKind Kind, int Index = 0)
{
    public static FilterInput SourceGraphic => new(FilterInputKind.SourceGraphic);

    public static FilterInput SourceAlpha => new(FilterInputKind.SourceAlpha);

    public static FilterInput Result(int index) => new(FilterInputKind.Result, index);
}

/// <summary>The x, y, width and height attributes of a primitive, in user space.</summary>
internal readonly record struct FilterSubregion(float? X, float? Y, float? Width, float? Height)
{
    public FilterRect Resolve(FilterRect fallback) => new(X ?? fallback.X, Y ?? fallback.Y, Width ?? fallback.Width, Height ?? fallback.Height);
}

internal enum FilterBlendMode : byte
{
    Normal,
    Multiply,
    Screen,
    Overlay,
    Darken,
    Lighten,
    ColorDodge,
    ColorBurn,
    HardLight,
    SoftLight,
    Difference,
    Exclusion,
    Hue,
    Saturation,
    Color,
    Luminosity,
}

internal enum CompositeOperator : byte
{
    Over,
    In,
    Out,
    Atop,
    Xor,
    Lighter,
    Arithmetic,
}

internal enum EdgeMode : byte
{
    Duplicate,
    Wrap,
    Mirror,
    None,
}

internal enum ColorChannel : byte
{
    R,
    G,
    B,
    A,
}

internal enum TransferKind : byte
{
    Identity,
    Table,
    Discrete,
    Linear,
    Gamma,
}

internal sealed record TransferFunction(TransferKind Kind, float[] Values, float Slope = 1, float Intercept = 0, float Amplitude = 1, float Exponent = 1, float Offset = 0)
{
    public static TransferFunction Identity { get; } = new(TransferKind.Identity, []);
}

internal enum LightKind : byte
{
    Distant,
    Point,
    Spot,
}

internal readonly record struct LightSource(
    LightKind Kind,
    float Azimuth = 0,
    float Elevation = 0,
    float X = 0,
    float Y = 0,
    float Z = 0,
    float PointsAtX = 0,
    float PointsAtY = 0,
    float PointsAtZ = 0,
    float SpecularExponent = 1,
    float? LimitingConeAngle = null);

/// <summary>What an <c>feImage</c> draws: an element of the document or an image placed in the subregion.</summary>
internal sealed record FeImageContent(SvgNode? Element, SvgImageContent? Image, string? PreserveAspectRatio, bool Smooth, float Width, float Height);

/// <summary>A filter primitive (<c>filtra_types::Primitive</c>).</summary>
internal abstract record FilterPrimitive;

internal sealed record BlendPrimitive(FilterBlendMode Mode, bool NoComposite = false) : FilterPrimitive;

internal sealed record ColorMatrixPrimitive(float[] Matrix) : FilterPrimitive
{
    public static float[] IdentityMatrix => [1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0];

    public static ColorMatrixPrimitive Saturate(float s) => new([
        0.213f + (0.787f * s), 0.715f - (0.715f * s), 0.072f - (0.072f * s), 0, 0,
        0.213f - (0.213f * s), 0.715f + (0.285f * s), 0.072f - (0.072f * s), 0, 0,
        0.213f - (0.213f * s), 0.715f - (0.715f * s), 0.072f + (0.928f * s), 0, 0,
        0, 0, 0, 1, 0,
    ]);

    public static ColorMatrixPrimitive HueRotate(float degrees)
    {
        (float sin, float cos) = MathF.SinCos(degrees * (MathF.PI / 180));
        float A(float constant, float cosFactor, float sinFactor) => constant + (cos * cosFactor) + (sin * sinFactor);
        return new([
            A(0.213f, 0.787f, -0.213f), A(0.715f, -0.715f, -0.715f), A(0.072f, -0.072f, 0.928f), 0, 0,
            A(0.213f, -0.213f, 0.143f), A(0.715f, 0.285f, 0.140f), A(0.072f, -0.072f, -0.283f), 0, 0,
            A(0.213f, -0.213f, -0.787f), A(0.715f, -0.715f, 0.715f), A(0.072f, 0.928f, 0.072f), 0, 0,
            0, 0, 0, 1, 0,
        ]);
    }

    public static ColorMatrixPrimitive LuminanceToAlpha => new([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.2126f, 0.7152f, 0.0722f, 0, 0]);
}

internal sealed record ComponentTransferPrimitive(TransferFunction Red, TransferFunction Green, TransferFunction Blue, TransferFunction Alpha) : FilterPrimitive;

internal sealed record CompositePrimitive(CompositeOperator Operator, float K1 = 0, float K2 = 0, float K3 = 0, float K4 = 0) : FilterPrimitive;

internal sealed record ConvolveMatrixPrimitive(
    int OrderX, int OrderY, float[] Kernel, float? Divisor, float Bias, int? TargetX, int? TargetY, EdgeMode EdgeMode, bool PreserveAlpha) : FilterPrimitive;

internal sealed record DiffuseLightingPrimitive(float SurfaceScale, float DiffuseConstant, FilterColor LightingColor, LightSource Light) : FilterPrimitive;

internal sealed record SpecularLightingPrimitive(
    float SurfaceScale, float SpecularConstant, float SpecularExponent, FilterColor LightingColor, LightSource Light) : FilterPrimitive;

internal sealed record DisplacementMapPrimitive(float Scale, ColorChannel XChannel, ColorChannel YChannel) : FilterPrimitive;

internal sealed record DropShadowPrimitive(float Dx, float Dy, float StdDevX, float StdDevY, FilterColor Color, float Opacity) : FilterPrimitive;

internal sealed record FloodPrimitive(FilterColor Color, float Opacity) : FilterPrimitive;

internal sealed record GaussianBlurPrimitive(float StdDevX, float StdDevY) : FilterPrimitive;

internal sealed record ImagePrimitive(FeImageContent Content) : FilterPrimitive;

internal sealed record MergePrimitive : FilterPrimitive;

internal sealed record MorphologyPrimitive(bool Dilate, float RadiusX, float RadiusY) : FilterPrimitive;

internal sealed record OffsetPrimitive(float Dx, float Dy) : FilterPrimitive;

internal sealed record TilePrimitive : FilterPrimitive;

internal sealed record TurbulencePrimitive(float BaseFrequencyX, float BaseFrequencyY, int NumOctaves, float Seed, bool StitchTiles, bool FractalNoise) : FilterPrimitive;

/// <summary>A primitive with its inputs and common attributes.</summary>
internal sealed class FilterNode(FilterPrimitive primitive, FilterInput[] inputs)
{
    public FilterPrimitive Primitive { get; } = primitive;

    public FilterInput[] Inputs { get; } = inputs;

    public FilterSubregion Subregion { get; set; }

    public ColorInterpolation ColorInterpolation { get; set; } = ColorInterpolation.LinearRgb;
}

/// <summary>A filter: its region in user space and its primitives in document order.</summary>
internal sealed class FilterGraph(FilterRect region)
{
    public FilterRect Region { get; set; } = region;

    public List<FilterNode> Nodes { get; } = [];

    /// <summary>Appends a node; references to nodes that don't exist yet act like a missing <c>in</c>.</summary>
    public FilterInput Push(FilterNode node)
    {
        int count = Nodes.Count;
        for (int i = 0; i < node.Inputs.Length; i++)
        {
            if (node.Inputs[i] is { Kind: FilterInputKind.Result } input && input.Index >= count)
            {
                node.Inputs[i] = count == 0 ? FilterInput.SourceGraphic : FilterInput.Result(count - 1);
            }
        }
        Nodes.Add(node);
        return FilterInput.Result(count);
    }

    /// <summary>The primitive subregion of each node, with missing attributes filled in (§9.4).</summary>
    public FilterRect[] Subregions()
    {
        var subregions = new FilterRect[Nodes.Count];
        for (int i = 0; i < Nodes.Count; i++)
        {
            FilterNode node = Nodes[i];
            bool usesRegion = node.Primitive is TilePrimitive
                || node.Inputs.Any(input => input.Kind is FilterInputKind.SourceGraphic or FilterInputKind.SourceAlpha);
            FilterRect? union = null;
            foreach (FilterInput input in node.Inputs)
            {
                if (input.Kind == FilterInputKind.Result)
                {
                    union = union is { } u ? u.Union(subregions[input.Index]) : subregions[input.Index];
                }
            }
            FilterRect fallback = usesRegion || union is null ? Region : union.Value;
            subregions[i] = node.Subregion.Resolve(fallback);
        }
        return subregions;
    }
}

internal enum FilterFunctionKind : byte
{
    Blur,
    Brightness,
    Contrast,
    DropShadow,
    Grayscale,
    HueRotate,
    Invert,
    Opacity,
    Saturate,
    Sepia,
}

/// <summary>A CSS filter function (<c>filtra_types::FilterFunction</c>).</summary>
internal readonly record struct FilterFunction(FilterFunctionKind Kind, float Amount, float Dx = 0, float Dy = 0, FilterColor Color = default)
{
    public FilterPrimitive ToPrimitive()
    {
        switch (Kind)
        {
            case FilterFunctionKind.Blur:
                return new GaussianBlurPrimitive(Amount, Amount);
            case FilterFunctionKind.Brightness:
                return RgbTransfer(new TransferFunction(TransferKind.Linear, [], Slope: Amount, Intercept: 0));
            case FilterFunctionKind.Contrast:
                return RgbTransfer(new TransferFunction(TransferKind.Linear, [], Slope: Amount, Intercept: -(0.5f * Amount) + 0.5f));
            case FilterFunctionKind.DropShadow:
                return new DropShadowPrimitive(Dx, Dy, Amount, Amount, Color, 1);
            case FilterFunctionKind.Grayscale:
            {
                float a = 1 - MathF.Min(Amount, 1);
                return new ColorMatrixPrimitive([
                    0.2126f + (0.7874f * a), 0.7152f - (0.7152f * a), 0.0722f - (0.0722f * a), 0, 0,
                    0.2126f - (0.2126f * a), 0.7152f + (0.2848f * a), 0.0722f - (0.0722f * a), 0, 0,
                    0.2126f - (0.2126f * a), 0.7152f - (0.7152f * a), 0.0722f + (0.9278f * a), 0, 0,
                    0, 0, 0, 1, 0,
                ]);
            }
            case FilterFunctionKind.HueRotate:
                return ColorMatrixPrimitive.HueRotate(Amount);
            case FilterFunctionKind.Invert:
            {
                float amount = MathF.Min(Amount, 1);
                return RgbTransfer(new TransferFunction(TransferKind.Table, [amount, 1 - amount]));
            }
            case FilterFunctionKind.Opacity:
                return new ComponentTransferPrimitive(TransferFunction.Identity, TransferFunction.Identity, TransferFunction.Identity,
                    new TransferFunction(TransferKind.Table, [0, MathF.Min(Amount, 1)]));
            case FilterFunctionKind.Saturate:
                return ColorMatrixPrimitive.Saturate(Amount);
            case FilterFunctionKind.Sepia:
            {
                float a = 1 - MathF.Min(Amount, 1);
                return new ColorMatrixPrimitive([
                    0.393f + (0.607f * a), 0.769f - (0.769f * a), 0.189f - (0.189f * a), 0, 0,
                    0.349f - (0.349f * a), 0.686f + (0.314f * a), 0.168f - (0.168f * a), 0, 0,
                    0.272f - (0.272f * a), 0.534f - (0.534f * a), 0.131f + (0.869f * a), 0, 0,
                    0, 0, 0, 1, 0,
                ]);
            }
        }
        throw new InvalidOperationException();
    }

    /// <summary>The region the function's result covers, for content within <paramref name="region"/>.</summary>
    public FilterRect Extend(FilterRect region)
    {
        switch (Kind)
        {
            case FilterFunctionKind.Blur:
                return region.Outset(3 * MathF.Max(Amount, 0));
            case FilterFunctionKind.DropShadow:
            {
                FilterRect shadow = region.Outset(3 * MathF.Max(Amount, 0));
                shadow = shadow with { X = shadow.X + Dx, Y = shadow.Y + Dy };
                return region.Union(shadow);
            }
            case FilterFunctionKind.Brightness or FilterFunctionKind.Contrast or FilterFunctionKind.Invert or FilterFunctionKind.Opacity
                or FilterFunctionKind.Grayscale or FilterFunctionKind.HueRotate or FilterFunctionKind.Saturate or FilterFunctionKind.Sepia:
                return region;
        }
        throw new InvalidOperationException();
    }

    private static ComponentTransferPrimitive RgbTransfer(TransferFunction function) => new(function, function, function, TransferFunction.Identity);

    /// <summary>The filter equivalent to a list of functions applied to content within <paramref name="bounds"/>.</summary>
    public static FilterGraph FromFunctions(ReadOnlySpan<FilterFunction> functions, FilterRect bounds)
    {
        var filter = new FilterGraph(bounds);
        FilterInput input = FilterInput.SourceGraphic;
        foreach (FilterFunction function in functions)
        {
            filter.Region = function.Extend(filter.Region);
            var node = new FilterNode(function.ToPrimitive(), [input]) { ColorInterpolation = ColorInterpolation.Srgb };
            input = filter.Push(node);
        }
        return filter;
    }
}
