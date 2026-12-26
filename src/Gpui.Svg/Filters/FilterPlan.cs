namespace Gpui.Svg.Filters;

// A port of filtra 0.1.1's planner (`plan/planner.rs`): turns a filter graph into steps on pixel
// images, which settle everything that affects the result. Every step writes all pixels of its
// destination image; pixels outside of a source image are transparent black.

internal enum ColorSpace : byte
{
    Srgb,
    LinearRgb,
}

/// <summary>A scale and translation that maps user space to pixels.</summary>
internal readonly record struct FilterTransform(float Sx, float Sy, float Tx, float Ty)
{
    public IntRect CoveredPixels(FilterRect rect)
    {
        if (!(rect.Width > 0 && rect.Height > 0 && MathF.Abs(Sx) > 0 && MathF.Abs(Sy) > 0))
        {
            return default;
        }
        float x0 = (rect.X * Sx) + Tx, x1 = ((rect.X + rect.Width) * Sx) + Tx;
        float y0 = (rect.Y * Sy) + Ty, y1 = ((rect.Y + rect.Height) * Sy) + Ty;
        return new IntRect(SatInt(MathF.Floor(MathF.Min(x0, x1))), SatInt(MathF.Floor(MathF.Min(y0, y1))),
            SatInt(MathF.Ceiling(MathF.Max(x0, x1))), SatInt(MathF.Ceiling(MathF.Max(y0, y1))));
    }

    /// <summary>Rust's saturating <c>f32 as i32</c>.</summary>
    internal static int SatInt(float v) => float.IsNaN(v) ? 0 : v >= int.MaxValue ? int.MaxValue : v <= int.MinValue ? int.MinValue : (int)v;

    internal static long SatLong(float v) => float.IsNaN(v) ? 0 : v >= long.MaxValue ? long.MaxValue : v <= long.MinValue ? long.MinValue : (long)v;
}

internal abstract record FilterStep(int Dst);

internal sealed record AlphaStep(int Src, int Dst) : FilterStep(Dst);

internal sealed record ConvertStep(int Src, int Dst, ColorSpace From, ColorSpace To) : FilterStep(Dst);

internal sealed record FloodStep(int Dst, byte R, byte G, byte B, byte A) : FilterStep(Dst);

internal sealed record ImageStep(int Dst, int Node) : FilterStep(Dst);

internal sealed record OffsetStep(int Src, int Dst, long Dx, long Dy) : FilterStep(Dst);

internal sealed record TileStep(int Src, IntRect Cell, int Dst) : FilterStep(Dst);

internal sealed record CompositeStep(int Src, int Backdrop, CompositePrimitive Op, int Dst) : FilterStep(Dst);

internal sealed record BlendStep(int Src, int Backdrop, FilterBlendMode Mode, bool Composite, int Dst) : FilterStep(Dst);

internal sealed record MergeStep(int[] Srcs, int Dst) : FilterStep(Dst);

internal sealed record MorphologyStep(int Src, int Dst, bool Dilate, int Rx, int Ry) : FilterStep(Dst);

internal sealed record DisplacementMapStep(int Src, int Map, int Dst, float ScaleX, float ScaleY, ColorChannel ChannelX, ColorChannel ChannelY) : FilterStep(Dst);

internal sealed record TurbulenceStep(int Dst, TurbulenceParams Turbulence) : FilterStep(Dst);

internal sealed record ColorMatrixStep(int Src, int Dst, float[] Matrix) : FilterStep(Dst);

internal sealed record ComponentTransferStep(int Src, int Dst, float[][] Functions) : FilterStep(Dst);

internal sealed record ConvolveMatrixStep(int Src, int Dst, Convolution Convolution) : FilterStep(Dst);

internal sealed record LightingStep(int Src, int Dst, LightingParams Lighting) : FilterStep(Dst);

internal sealed record GaussianBlurStep(int Src, int Dst, float StdDevX, float StdDevY) : FilterStep(Dst);

/// <summary>Perlin turbulence in pixels (<c>filtra_core::Turbulence</c>).</summary>
internal readonly record struct TurbulenceParams(float FrequencyX, float FrequencyY, uint Octaves, long Seed, IntRect? StitchTile, bool FractalNoise, float OriginX, float OriginY);

/// <summary>A convolution with a matrix of weights, flipped as the pixels it covers (<c>filtra_core::Convolution</c>).</summary>
internal sealed record Convolution(int Columns, int Rows, float[] Weights, int TargetX, int TargetY, float Bias, EdgeMode EdgeMode, bool PreserveAlpha);

internal enum LightModel : byte
{
    Distant,
    Point,
    Spot,
}

/// <summary>A light in user space (<c>filtra_core::Light</c>).</summary>
internal readonly record struct Light(LightModel Model, float X, float Y, float Z, float DirX, float DirY, float DirZ, float Exponent, float? Cone);

/// <summary>Lighting of alpha as a height map (<c>filtra_core::Lighting</c>).</summary>
internal readonly record struct LightingParams(
    bool Specular, float Constant, float Exponent, float SurfaceScale, Light Light, float R, float G, float B, float ScaleX, float ScaleY, float OriginX, float OriginY);

internal sealed class FilterPlan
{
    public List<FilterStep> Steps { get; } = [];

    /// <summary>The pixels of each image, by image id.</summary>
    public List<IntRect> Rects { get; } = [];

    /// <summary>The result in sRGB.</summary>
    public int Output { get; private set; }

    private readonly List<FilterNode> _nodes;
    private readonly FilterTransform _transform;
    private readonly IntRect _region;
    private readonly FilterRect[] _subregions;
    private readonly NodeOutput?[] _outputs;

    private record struct NodeOutput(int Image, ColorSpace Space, int? Converted, IntRect Subregion);

    public FilterPlan(FilterGraph filter, FilterTransform transform, IntRect bounds)
    {
        _nodes = filter.Nodes;
        _transform = transform;
        _region = transform.CoveredPixels(filter.Region).Intersect(bounds);
        _subregions = filter.Subregions();
        _outputs = new NodeOutput?[_nodes.Count + 2];
        Output = PlanOutput();
    }

    private int PlanOutput()
    {
        int last = _nodes.Count - 1;
        if (last < 0)
        {
            // A filter without primitives makes the element transparent.
            int dst = Image(default);
            Steps.Add(new FloodStep(dst, 0, 0, 0, 0));
            return dst;
        }
        bool[] needed = new bool[_nodes.Count];
        needed[last] = true;
        for (int index = last; index >= 0; index--)
        {
            if (needed[index])
            {
                foreach (FilterInput input in _nodes[index].Inputs)
                {
                    if (input.Kind == FilterInputKind.Result)
                    {
                        needed[input.Index] = true;
                    }
                }
            }
        }
        for (int index = 0; index < _nodes.Count; index++)
        {
            if (needed[index])
            {
                PlanNode(index);
            }
        }
        return Convert(last, ColorSpace.Srgb);
    }

    private void PlanNode(int index)
    {
        FilterNode node = _nodes[index];
        IntRect subregion = _transform.CoveredPixels(_subregions[index]);
        int[] slots = [.. node.Inputs.Select(PlanInput)];
        NodeOutput? first = slots.Length > 0 ? _outputs[slots[0]] : null;
        ColorSpace interpolation = node.ColorInterpolation switch
        {
            ColorInterpolation.LinearRgb => ColorSpace.LinearRgb,
            ColorInterpolation.Srgb or ColorInterpolation.Auto => ColorSpace.Srgb,
        };
        // feOffset, feTile and feDisplacementMap move pixels without changing them, so their
        // result stays in the color space of their input (§10). Only the displacement map is read
        // in the primitive's color space (§9.11).
        ColorSpace space = node.Primitive switch
        {
            ImagePrimitive or FloodPrimitive => ColorSpace.Srgb,
            OffsetPrimitive or TilePrimitive or DisplacementMapPrimitive when first is { } f => f.Space,
            _ => interpolation,
        };
        int? map = node.Primitive is DisplacementMapPrimitive ? 1 : null;
        // Lighting only reads alpha (§9.10, §9.19), which no color space changes.
        bool alphaOnly = node.Primitive is DiffuseLightingPrimitive or SpecularLightingPrimitive;
        int[] inputs = new int[slots.Length];
        for (int i = 0; i < slots.Length; i++)
        {
            inputs[i] = alphaOnly ? _outputs[slots[i]]!.Value.Image : Convert(slots[i], i == map ? interpolation : space);
        }
        int dst = Image(subregion.Intersect(_region));
        FilterStep step;
        switch (node.Primitive, inputs.Length)
        {
            case (FloodPrimitive flood, 0):
                step = Premultiplied(dst, flood.Color.WithOpacity(flood.Opacity));
                break;
            case (ImagePrimitive, 0):
                step = new ImageStep(dst, index);
                break;
            case (OffsetPrimitive offset, 1):
            {
                (long dx, long dy) = Offset(offset.Dx, offset.Dy);
                step = new OffsetStep(inputs[0], dst, dx, dy);
                break;
            }
            case (TilePrimitive, 1):
                step = new TileStep(inputs[0], first!.Value.Subregion, dst);
                break;
            case (MergePrimitive, _):
                step = new MergeStep(inputs, dst);
                break;
            case (CompositePrimitive composite, 2):
                step = new CompositeStep(inputs[0], inputs[1], composite, dst);
                break;
            case (BlendPrimitive blend, 2):
                step = new BlendStep(inputs[0], inputs[1], blend.Mode, !blend.NoComposite, dst);
                break;
            case (MorphologyPrimitive morphology, 1):
                // A radius that isn't positive disables the primitive, which passes its input on (§9.17).
                step = !(morphology.RadiusX > 0 && morphology.RadiusY > 0)
                    ? new OffsetStep(inputs[0], dst, 0, 0)
                    : new MorphologyStep(inputs[0], dst, morphology.Dilate,
                        RoundU32(morphology.RadiusX * MathF.Abs(_transform.Sx)), RoundU32(morphology.RadiusY * MathF.Abs(_transform.Sy)));
                break;
            case (TurbulencePrimitive turbulence, 0):
            {
                // Negative values are unsupported (§9.21) and invalidate the whole attribute.
                (float fx, float fy) = turbulence.BaseFrequencyX >= 0 && turbulence.BaseFrequencyY >= 0
                    ? (turbulence.BaseFrequencyX / _transform.Sx, turbulence.BaseFrequencyY / _transform.Sy)
                    : (0f, 0f);
                step = new TurbulenceStep(dst, new TurbulenceParams(fx, fy, turbulence.NumOctaves >= 0 ? (uint)turbulence.NumOctaves : 1,
                    FilterTransform.SatLong(turbulence.Seed), turbulence.StitchTiles ? subregion : null, turbulence.FractalNoise, _transform.Tx, _transform.Ty));
                break;
            }
            case (DisplacementMapPrimitive displacement, 2):
                step = new DisplacementMapStep(inputs[0], inputs[1], dst, displacement.Scale * _transform.Sx, displacement.Scale * _transform.Sy,
                    displacement.XChannel, displacement.YChannel);
                break;
            case (ColorMatrixPrimitive matrix, 1):
                step = new ColorMatrixStep(inputs[0], dst, matrix.Matrix);
                break;
            case (ComponentTransferPrimitive transfer, 1):
                step = new ComponentTransferStep(inputs[0], dst, [Regions(transfer.Red), Regions(transfer.Green), Regions(transfer.Blue), Regions(transfer.Alpha)]);
                break;
            case (GaussianBlurPrimitive blur, 1):
            {
                (float sx, float sy) = StdDev(blur.StdDevX, blur.StdDevY);
                step = new GaussianBlurStep(inputs[0], dst, sx, sy);
                break;
            }
            case (DiffuseLightingPrimitive diffuse, 1):
                step = new LightingStep(inputs[0], dst, LightingFor(false, diffuse.DiffuseConstant, 0, diffuse.SurfaceScale, diffuse.Light, diffuse.LightingColor, space));
                break;
            case (SpecularLightingPrimitive specular, 1):
                step = new LightingStep(inputs[0], dst,
                    LightingFor(true, specular.SpecularConstant, specular.SpecularExponent, specular.SurfaceScale, specular.Light, specular.LightingColor, space));
                break;
            case (ConvolveMatrixPrimitive convolution, 1):
                step = ConvolveMatrix(convolution) is { } c ? new ConvolveMatrixStep(inputs[0], dst, c) : new OffsetStep(inputs[0], dst, 0, 0);
                break;
            case (DropShadowPrimitive shadow, 1):
            {
                (long dx, long dy) = Offset(shadow.Dx, shadow.Dy);
                IntRect sourceRect = OffsetSource(Rects[dst], dx, dy).Intersect(_region);
                int blurred = Image(sourceRect);
                int colored = Image(sourceRect);
                int shifted = Image(Rects[dst]);
                FilterColor color = shadow.Color.WithOpacity(shadow.Opacity);
                (float r, float g, float b) = ColorIn(color, space);
                (float sx, float sy) = StdDev(shadow.StdDevX, shadow.StdDevY);
                Steps.Add(new GaussianBlurStep(inputs[0], blurred, sx, sy));
                Steps.Add(new ColorMatrixStep(blurred, colored, [0, 0, 0, 0, r, 0, 0, 0, 0, g, 0, 0, 0, 0, b, 0, 0, 0, color.A, 0]));
                Steps.Add(new OffsetStep(colored, shifted, dx, dy));
                step = new MergeStep([shifted, inputs[0]], dst);
                break;
            }
            default:
                // A node with the wrong number of inputs for its primitive is transparent.
                step = new FloodStep(dst, 0, 0, 0, 0);
                break;
        }
        Steps.Add(step);
        _outputs[index] = new NodeOutput(dst, space, null, subregion);
    }

    private int PlanInput(FilterInput input)
    {
        int slot;
        switch (input.Kind)
        {
            case FilterInputKind.Result:
                return input.Index;
            case FilterInputKind.SourceGraphic:
                slot = _nodes.Count;
                break;
            case FilterInputKind.SourceAlpha:
                slot = _nodes.Count + 1;
                break;
            default:
                throw new InvalidOperationException();
        }
        if (_outputs[slot] is null)
        {
            int dst = Image(_region);
            if (input.Kind == FilterInputKind.SourceAlpha)
            {
                int source = PlanInput(FilterInput.SourceGraphic);
                Steps.Add(new AlphaStep(_outputs[source]!.Value.Image, dst));
            }
            else
            {
                Steps.Add(new SourceStep(dst));
            }
            _outputs[slot] = new NodeOutput(dst, ColorSpace.Srgb, null, _region);
        }
        return slot;
    }

    private int Convert(int slot, ColorSpace space)
    {
        NodeOutput output = _outputs[slot]!.Value;
        if (output.Space == space)
        {
            return output.Image;
        }
        if (output.Converted is { } converted)
        {
            return converted;
        }
        int dst = Image(Rects[output.Image]);
        Steps.Add(new ConvertStep(output.Image, dst, output.Space, space));
        _outputs[slot] = output with { Converted = dst };
        return dst;
    }

    private (long, long) Offset(float dx, float dy) =>
        (FilterTransform.SatLong(MathF.Round(dx * _transform.Sx, MidpointRounding.AwayFromZero)),
         FilterTransform.SatLong(MathF.Round(dy * _transform.Sy, MidpointRounding.AwayFromZero)));

    private int Image(IntRect rect)
    {
        Rects.Add(rect);
        return Rects.Count - 1;
    }

    private static int RoundU32(float v)
    {
        float r = MathF.Round(v, MidpointRounding.AwayFromZero);
        return float.IsNaN(r) || r <= 0 ? 0 : r >= int.MaxValue ? int.MaxValue : (int)r;
    }

    // A negative value disables the blur like zero does (§9.14), which browsers apply per axis.
    private (float, float) StdDev(float x, float y) => (MathF.Max(x, 0) * MathF.Abs(_transform.Sx), MathF.Max(y, 0) * MathF.Abs(_transform.Sy));

    private static IntRect OffsetSource(IntRect rect, long dx, long dy)
    {
        static int Back(int edge, long delta) => (int)Math.Clamp(SatSub(edge, delta), int.MinValue, int.MaxValue);
        return new IntRect(Back(rect.X0, dx), Back(rect.Y0, dy), Back(rect.X1, dx), Back(rect.Y1, dy));
    }

    private static long SatSub(long a, long b)
    {
        long r = a - b;
        return ((a ^ b) & (a ^ r)) < 0 ? (a < 0 ? long.MinValue : long.MaxValue) : r;
    }

    private static FloodStep Premultiplied(int dst, FilterColor color)
    {
        float alpha = Math.Clamp(color.A, 0, 1);
        static byte ToU8(float v) => (byte)((v * 255) + 0.5f);
        return new FloodStep(dst, ToU8(Math.Clamp(color.R, 0, 1) * alpha), ToU8(Math.Clamp(color.G, 0, 1) * alpha), ToU8(Math.Clamp(color.B, 0, 1) * alpha), ToU8(alpha));
    }

    private static (float, float, float) ColorIn(FilterColor color, ColorSpace space)
    {
        float C(float c) => space switch
        {
            ColorSpace.Srgb => Math.Clamp(c, 0, 1),
            ColorSpace.LinearRgb => SrgbToLinear(Math.Clamp(c, 0, 1)),
        };
        return (C(color.R), C(color.G), C(color.B));
    }

    internal static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    private LightingParams LightingFor(bool specular, float constant, float exponent, float surfaceScale, LightSource source, FilterColor color, ColorSpace space)
    {
        (float r, float g, float b) = ColorIn(color, space);
        return new LightingParams(specular, constant, exponent, surfaceScale, ToLight(source), r, g, b, _transform.Sx, _transform.Sy, _transform.Tx, _transform.Ty);
    }

    private static Light ToLight(LightSource source)
    {
        switch (source.Kind)
        {
            case LightKind.Distant:
            {
                float azimuth = source.Azimuth * (MathF.PI / 180), elevation = source.Elevation * (MathF.PI / 180);
                return new Light(LightModel.Distant, 0, 0, 0, MathF.Cos(azimuth) * MathF.Cos(elevation), MathF.Sin(azimuth) * MathF.Cos(elevation), MathF.Sin(elevation), 0, null);
            }
            case LightKind.Point:
                return new Light(LightModel.Point, source.X, source.Y, source.Z, 0, 0, 0, 0, null);
            case LightKind.Spot:
            {
                float ax = source.PointsAtX - source.X, ay = source.PointsAtY - source.Y, az = source.PointsAtZ - source.Z;
                float length = MathF.Sqrt((ax * ax) + (ay * ay) + (az * az));
                // A light pointing at itself has no direction and lights nothing.
                (float dx, float dy, float dz) = length == 0 ? (0f, 0f, 0f) : (ax / length, ay / length, az / length);
                return new Light(LightModel.Spot, source.X, source.Y, source.Z, dx, dy, dz, source.SpecularExponent,
                    source.LimitingConeAngle is { } angle ? MathF.Cos(angle * (MathF.PI / 180)) : null);
            }
        }
        throw new InvalidOperationException();
    }

    private Convolution? ConvolveMatrix(ConvolveMatrixPrimitive convolution)
    {
        (int columns, int rows) = convolution.OrderX == 0 || convolution.OrderY == 0 ? (3, 3) : (convolution.OrderX, convolution.OrderY);
        bool flippedX = _transform.Sx < 0, flippedY = _transform.Sy < 0;
        static int Target(int? target, int len, bool flipped)
        {
            int t = target is { } v && v >= 0 && v < len ? v : len / 2;
            return flipped ? len - 1 - t : t;
        }
        int targetX = Target(convolution.TargetX, columns, flippedX);
        int targetY = Target(convolution.TargetY, rows, flippedY);
        // A kernel matrix with the wrong number of entries makes the primitive a pass-through (§9.9).
        if ((long)columns * rows != convolution.Kernel.Length)
        {
            return null;
        }
        double sum = 0;
        foreach (float w in convolution.Kernel)
        {
            sum += w;
        }
        double divisor = convolution.Divisor is { } d && d != 0 && float.IsFinite(d) ? d : sum == 0 ? 1 : sum;
        // The kernel is rotated by 180° relative to the pixels it covers (§9.9), which a flip of the
        // pixels undoes along its axis.
        static int Index(int i, int len, bool flipped) => flipped ? i : len - 1 - i;
        float[] weights = new float[columns * rows];
        for (int row = 0; row < rows; row++)
        {
            int r = Index(row, rows, flippedY);
            for (int column = 0; column < columns; column++)
            {
                int c = Index(column, columns, flippedX);
                weights[(row * columns) + column] = (float)(convolution.Kernel[(r * columns) + c] / divisor);
            }
        }
        return new Convolution(columns, rows, weights, targetX, targetY, convolution.Bias, convolution.EdgeMode, convolution.PreserveAlpha);
    }

    private static float[] Regions(TransferFunction function)
    {
        switch (function.Kind)
        {
            case TransferKind.Identity:
                return [0, 1];
            case TransferKind.Table or TransferKind.Discrete when function.Values.Length == 0:
                return [0, 1];
            case TransferKind.Table when function.Values.Length == 1:
                return [function.Values[0], function.Values[0]];
            case TransferKind.Table:
            {
                float[] values = function.Values;
                float[] regions = new float[(values.Length - 1) * 2];
                for (int i = 0; i + 1 < values.Length; i++)
                {
                    regions[2 * i] = values[i];
                    regions[(2 * i) + 1] = values[i + 1];
                }
                return regions;
            }
            case TransferKind.Discrete:
            {
                float[] regions = new float[function.Values.Length * 2];
                for (int i = 0; i < function.Values.Length; i++)
                {
                    regions[2 * i] = regions[(2 * i) + 1] = function.Values[i];
                }
                return regions;
            }
            case TransferKind.Linear:
                return [function.Intercept, function.Slope + function.Intercept];
            case TransferKind.Gamma:
            {
                float[] regions = new float[255 * 2];
                float Gamma(int i) => (function.Amplitude * MathF.Pow(i / 255f, function.Exponent)) + function.Offset;
                for (int i = 0; i < 255; i++)
                {
                    regions[2 * i] = Gamma(i);
                    regions[(2 * i) + 1] = Gamma(i + 1);
                }
                return regions;
            }
        }
        throw new InvalidOperationException();
    }
}

/// <summary>Copies the source graphic (the filtered content) within the region.</summary>
internal sealed record SourceStep(int Dst) : FilterStep(Dst);
