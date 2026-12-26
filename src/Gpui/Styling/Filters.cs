namespace Gpui;

/// <summary>Port-only: a CSS filter function (<see cref="ElementFilter"/>).</summary>
public enum FilterFunctionKind : byte
{
    /// <summary>A Gaussian blur, standard deviation <see cref="FilterFunction.Amount"/> logical pixels.</summary>
    Blur,
    Brightness,
    Contrast,
    Grayscale,
    Saturate,
    Sepia,
    /// <summary>A hue rotation by <see cref="FilterFunction.Amount"/> degrees.</summary>
    HueRotate,
    Invert,
    Opacity,
    /// <summary>A blurred, offset, colored copy of the alpha under the image.</summary>
    DropShadow,
}

/// <summary>
/// Port-only: one CSS filter function. Build them with the static methods (<see cref="Blur"/>, <see cref="Brightness"/>,
/// ...); amounts are CSS numbers (1 = 100%), angles degrees, lengths logical pixels.
/// </summary>
public readonly record struct FilterFunction(FilterFunctionKind Kind, float Amount, Point<Pixels> Offset = default, Hsla Color = default)
{
    /// <summary>CSS <c>blur(radius)</c>: a Gaussian blur whose standard deviation is <paramref name="radius"/>.</summary>
    public static FilterFunction Blur(Pixels radius) => new(FilterFunctionKind.Blur, MathF.Max(0, radius.Value));

    public static FilterFunction Brightness(float amount) => new(FilterFunctionKind.Brightness, MathF.Max(0, amount));

    public static FilterFunction Contrast(float amount) => new(FilterFunctionKind.Contrast, MathF.Max(0, amount));

    public static FilterFunction Grayscale(float amount = 1) => new(FilterFunctionKind.Grayscale, Math.Clamp(amount, 0, 1));

    public static FilterFunction Saturate(float amount) => new(FilterFunctionKind.Saturate, MathF.Max(0, amount));

    public static FilterFunction Sepia(float amount = 1) => new(FilterFunctionKind.Sepia, Math.Clamp(amount, 0, 1));

    /// <summary>CSS <c>hue-rotate(angle)</c>, in degrees.</summary>
    public static FilterFunction HueRotate(float degrees) => new(FilterFunctionKind.HueRotate, degrees);

    public static FilterFunction Invert(float amount = 1) => new(FilterFunctionKind.Invert, Math.Clamp(amount, 0, 1));

    public static FilterFunction Opacity(float amount) => new(FilterFunctionKind.Opacity, Math.Clamp(amount, 0, 1));

    /// <summary>CSS <c>drop-shadow(x y blur color)</c>.</summary>
    public static FilterFunction DropShadow(Point<Pixels> offset, Pixels blur, Hsla color) =>
        new(FilterFunctionKind.DropShadow, MathF.Max(0, blur.Value), offset, color);

    /// <summary>A drop shadow's offset in whole device pixels at <paramref name="scale"/> (renderers shift by it).</summary>
    public (int Dx, int Dy) DeviceShadowOffset(float scale) =>
        ((int)MathF.Round(Offset.X.Value * scale, MidpointRounding.AwayFromZero), (int)MathF.Round(Offset.Y.Value * scale, MidpointRounding.AwayFromZero));

    /// <summary>Whether this function maps each pixel's color on its own (a color matrix).</summary>
    public bool IsColorMatrix => Kind is not (FilterFunctionKind.Blur or FilterFunctionKind.DropShadow);

    /// <summary>
    /// The function's 4×5 color matrix (rows r, g, b, a; columns r, g, b, a, offset) over unpremultiplied sRGB values in
    /// 0-1, as Filter Effects 1 §12 defines it (Chromium's matrices). Only for <see cref="IsColorMatrix"/> functions.
    /// </summary>
    public void WriteColorMatrix(Span<float> m)
    {
        m[..20].Clear();
        m[18] = 1; // alpha passes through
        float a = Amount;
        switch (Kind)
        {
            case FilterFunctionKind.Brightness:
                m[0] = m[6] = m[12] = a;
                break;
            case FilterFunctionKind.Contrast:
            {
                float offset = 0.5f - (0.5f * a);
                m[0] = m[6] = m[12] = a;
                m[4] = m[9] = m[14] = offset;
                break;
            }
            case FilterFunctionKind.Grayscale:
            {
                float s = 1 - a;
                Rgb3(m, 0.2126f + (0.7874f * s), 0.7152f - (0.7152f * s), 0.0722f - (0.0722f * s),
                    0.2126f - (0.2126f * s), 0.7152f + (0.2848f * s), 0.0722f - (0.0722f * s),
                    0.2126f - (0.2126f * s), 0.7152f - (0.7152f * s), 0.0722f + (0.9278f * s));
                break;
            }
            case FilterFunctionKind.Sepia:
            {
                float s = 1 - a;
                Rgb3(m, 0.393f + (0.607f * s), 0.769f - (0.769f * s), 0.189f - (0.189f * s),
                    0.349f - (0.349f * s), 0.686f + (0.314f * s), 0.168f - (0.168f * s),
                    0.272f - (0.272f * s), 0.534f - (0.534f * s), 0.131f + (0.869f * s));
                break;
            }
            case FilterFunctionKind.Saturate:
                Rgb3(m, 0.213f + (0.787f * a), 0.715f - (0.715f * a), 0.072f - (0.072f * a),
                    0.213f - (0.213f * a), 0.715f + (0.285f * a), 0.072f - (0.072f * a),
                    0.213f - (0.213f * a), 0.715f - (0.715f * a), 0.072f + (0.928f * a));
                break;
            case FilterFunctionKind.HueRotate:
            {
                (float sin, float cos) = MathF.SinCos(a * MathF.PI / 180f);
                Rgb3(m,
                    0.213f + (cos * 0.787f) - (sin * 0.213f), 0.715f - (cos * 0.715f) - (sin * 0.715f), 0.072f - (cos * 0.072f) + (sin * 0.928f),
                    0.213f - (cos * 0.213f) + (sin * 0.143f), 0.715f + (cos * 0.285f) + (sin * 0.140f), 0.072f - (cos * 0.072f) - (sin * 0.283f),
                    0.213f - (cos * 0.213f) - (sin * 0.787f), 0.715f - (cos * 0.715f) + (sin * 0.715f), 0.072f + (cos * 0.928f) + (sin * 0.072f));
                break;
            }
            case FilterFunctionKind.Invert:
                m[0] = m[6] = m[12] = 1 - (2 * a);
                m[4] = m[9] = m[14] = a;
                break;
            case FilterFunctionKind.Opacity:
                m[0] = m[6] = m[12] = 1;
                m[18] = a;
                break;
            case FilterFunctionKind.Blur:
            case FilterFunctionKind.DropShadow:
                throw new InvalidOperationException($"{Kind} is not a color matrix.");
        }
    }

    private static void Rgb3(Span<float> m, float rr, float rg, float rb, float gr, float gg, float gb, float br, float bg, float bb)
    {
        (m[0], m[1], m[2]) = (rr, rg, rb);
        (m[5], m[6], m[7]) = (gr, gg, gb);
        (m[10], m[11], m[12]) = (br, bg, bb);
    }
}

/// <summary>
/// Port-only: a CSS <c>filter</c> / <c>backdrop-filter</c> value, a list of filter functions applied in order. Build
/// once (immutable): <c>ElementFilter.Of(FilterFunction.Grayscale(), FilterFunction.Blur(Px(2)))</c>.
/// </summary>
public sealed class ElementFilter : IEquatable<ElementFilter>
{
    private readonly FilterFunction[] _functions;
    private readonly float[] _matrices;

    private ElementFilter(FilterFunction[] functions)
    {
        _functions = functions;
        _matrices = new float[functions.Length * 20];
        for (int i = 0; i < functions.Length; i++)
        {
            if (functions[i].IsColorMatrix)
            {
                functions[i].WriteColorMatrix(_matrices.AsSpan(i * 20, 20));
            }
        }
    }

    public static ElementFilter Of(params ReadOnlySpan<FilterFunction> functions) => new(functions.ToArray());

    public ReadOnlySpan<FilterFunction> Functions => _functions;

    /// <summary>The color matrix of function <paramref name="index"/> (zeros for blurs and drop shadows).</summary>
    public ReadOnlySpan<float> ColorMatrix(int index) => _matrices.AsSpan(index * 20, 20);

    /// <summary>
    /// How far (device pixels at <paramref name="scale"/>) the filtered image reaches past its input on each side:
    /// three standard deviations of each blur, and drop shadows' offsets.
    /// </summary>
    public Edges<float> Outset(float scale)
    {
        float top = 0, right = 0, bottom = 0, left = 0;
        foreach (FilterFunction f in _functions)
        {
            switch (f.Kind)
            {
                case FilterFunctionKind.Blur:
                {
                    float r = BlurExtent(f.Amount * scale);
                    (top, right, bottom, left) = (top + r, right + r, bottom + r, left + r);
                    break;
                }
                case FilterFunctionKind.DropShadow:
                {
                    float r = BlurExtent(f.Amount * scale);
                    float dx = f.Offset.X.Value * scale, dy = f.Offset.Y.Value * scale;
                    // The shadow is drawn under the image, so the union grows by the shadow's reach past it.
                    (top, right, bottom, left) = (MathF.Max(top, top + r - dy), MathF.Max(right, right + r + dx), MathF.Max(bottom, bottom + r + dy),
                        MathF.Max(left, left + r - dx));
                    break;
                }
                case FilterFunctionKind.Brightness:
                case FilterFunctionKind.Contrast:
                case FilterFunctionKind.Grayscale:
                case FilterFunctionKind.Saturate:
                case FilterFunctionKind.Sepia:
                case FilterFunctionKind.HueRotate:
                case FilterFunctionKind.Invert:
                case FilterFunctionKind.Opacity:
                    break;
            }
        }
        return new Edges<float>(top, right, bottom, left);
    }

    /// <summary>The kernel radius of a Gaussian with standard deviation <paramref name="sigma"/> (device pixels): ⌈3σ⌉.</summary>
    public static int BlurExtent(float sigma) => sigma > 0 ? (int)MathF.Ceiling(3 * sigma) : 0;

    /// <summary>
    /// The normalized weights of a Gaussian with standard deviation <paramref name="sigma"/>, taps -r..r
    /// (<see cref="BlurExtent"/>), written to <paramref name="weights"/> (length 2r + 1). Both renderers blur with these.
    /// </summary>
    public static void GaussianWeights(float sigma, Span<float> weights)
    {
        int r = BlurExtent(sigma);
        double sum = 0;
        for (int i = -r; i <= r; i++)
        {
            double w = Math.Exp(-(double)(i * i) / (2.0 * sigma * sigma));
            weights[i + r] = (float)w;
            sum += w;
        }
        for (int i = 0; i < (2 * r) + 1; i++)
        {
            weights[i] = (float)(weights[i] / sum);
        }
    }

    public bool Equals(ElementFilter? other) => other is not null && (ReferenceEquals(this, other) || _functions.AsSpan().SequenceEqual(other._functions));

    public override bool Equals(object? obj) => Equals(obj as ElementFilter);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (FilterFunction f in _functions)
        {
            hash.Add(f);
        }
        return hash.ToHashCode();
    }
}
