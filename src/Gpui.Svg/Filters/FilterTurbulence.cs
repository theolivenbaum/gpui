namespace Gpui.Svg.Filters;

/// <summary><c>feTurbulence</c> (filtra_kernels 0.1.1 <c>turbulence.rs</c>), sampled at the corner of each pixel with the smallest noise coordinates.</summary>
internal static class FilterTurbulence
{
    // Later octaves change the result by less than 2^-24 (§9.21 allows clamping).
    private const uint MaxOctaves = 24;
    private const int BSize = 0x100;
    private const double PerlinN = 4096.0;
    private const long RandM = 2147483647;
    private const long RandA = 16807;
    private const long RandQ = 127773;
    private const long RandR = 2836;

    private readonly record struct Stitch(long Width, long Height, long WrapX, long WrapY);

    public static void Turbulence(PixelImage dst, TurbulenceParams turbulence)
    {
        (byte[] selector, float[] gradients) = Lattice(turbulence.Seed);
        double originX = turbulence.OriginX, originY = turbulence.OriginY;
        double frequencyX = turbulence.FrequencyX, frequencyY = turbulence.FrequencyY;
        int octaves = (int)Math.Min(turbulence.Octaves, MaxOctaves);
        var stitches = new Stitch?[octaves];
        if (turbulence.StitchTile is { } tile)
        {
            double sizeX = (double)tile.X1 - tile.X0, sizeY = (double)tile.Y1 - tile.Y0;
            frequencyX = double.CopySign(StitchFrequency(Math.Abs(frequencyX), sizeX), frequencyX);
            frequencyY = double.CopySign(StitchFrequency(Math.Abs(frequencyY), sizeY), frequencyY);
            // A negative frequency flips the noise, which then starts at the far edge of the tile.
            double x = Math.Min((tile.X0 - originX) * frequencyX, (tile.X1 - originX) * frequencyX);
            double y = Math.Min((tile.Y0 - originY) * frequencyY, (tile.Y1 - originY) * frequencyY);
            long width = SatLong((sizeX * Math.Abs(frequencyX)) + 0.5);
            long height = SatLong((sizeY * Math.Abs(frequencyY)) + 0.5);
            var stitch = new Stitch(width, height, SatLong(x + PerlinN + width), SatLong(y + PerlinN + height));
            for (int i = 0; i < octaves; i++)
            {
                stitches[i] = stitch;
                stitch = new Stitch(unchecked(stitch.Width * 2), unchecked(stitch.Height * 2),
                    unchecked((stitch.WrapX * 2) - (long)PerlinN), unchecked((stitch.WrapY * 2) - (long)PerlinN));
            }
        }
        // Where the frequency is negative, the corner with the smallest noise coordinates is the far one.
        if (frequencyX < 0)
        {
            originX -= 1;
        }
        if (frequencyY < 0)
        {
            originY -= 1;
        }
        IntRect rect = dst.Rect;
        int count = rect.Width;
        double[] points = new double[count];
        for (int i = 0; i < count; i++)
        {
            points[i] = (((double)rect.X0 + i) - originX) * frequencyX;
        }
        float[] sums = new float[count * 4];
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            Array.Clear(sums);
            double pointY = (y - originY) * frequencyY;
            double factor = 1.0;
            for (int octave = 0; octave < octaves; octave++)
            {
                Stitch? stitch = stitches[octave];
                (long by0, float ry0) = LatticeCell((pointY * factor) + PerlinN);
                long by1 = unchecked(by0 + 1);
                if (stitch is { } st)
                {
                    by0 = Wrap(by0, st.WrapY, st.Height);
                    by1 = Wrap(by1, st.WrapY, st.Height);
                }
                byte by0b = unchecked((byte)by0), by1b = unchecked((byte)by1);
                float sy = SCurve(ry0);
                float ry1 = ry0 - 1;
                float weight = (float)(1.0 / factor);
                for (int p = 0; p < count; p++)
                {
                    (long bx0, float rx0) = LatticeCell((points[p] * factor) + PerlinN);
                    long bx1 = unchecked(bx0 + 1);
                    if (stitch is { } st2)
                    {
                        bx0 = Wrap(bx0, st2.WrapX, st2.Width);
                        bx1 = Wrap(bx1, st2.WrapX, st2.Width);
                    }
                    byte i = selector[unchecked((byte)bx0)], j = selector[unchecked((byte)bx1)];
                    int g00 = selector[unchecked((byte)(i + by0b))] * 8, g10 = selector[unchecked((byte)(j + by0b))] * 8;
                    int g01 = selector[unchecked((byte)(i + by1b))] * 8, g11 = selector[unchecked((byte)(j + by1b))] * 8;
                    float sx = SCurve(rx0);
                    float rx1 = rx0 - 1;
                    for (int c = 0; c < 4; c++)
                    {
                        // Each half of the 8 lanes holds the x- and y-terms of the dot products.
                        float d00x = gradients[g00 + c] * rx0, d00y = gradients[g00 + c + 4] * ry0;
                        float d10x = gradients[g10 + c] * rx1, d10y = gradients[g10 + c + 4] * ry0;
                        float d01x = gradients[g01 + c] * rx0, d01y = gradients[g01 + c + 4] * ry1;
                        float d11x = gradients[g11 + c] * rx1, d11y = gradients[g11 + c + 4] * ry1;
                        float ax = d00x + ((d10x - d00x) * sx), ay = d00y + ((d10y - d00y) * sx);
                        float bx = d01x + ((d11x - d01x) * sx), bY = d01y + ((d11y - d01y) * sx);
                        float vx = ax + ((bx - ax) * sy), vy = ay + ((bY - ay) * sy);
                        float value = vx + vy;
                        if (!turbulence.FractalNoise)
                        {
                            value = MathF.Abs(value);
                        }
                        sums[(p * 4) + c] = FilterKernels.Fma(value, weight, sums[(p * 4) + c]);
                    }
                }
                factor *= 2.0;
            }
            for (int p = 0; p < count; p++)
            {
                float Channel(float v) => turbulence.FractalNoise ? (v + 1) * 0.5f : v;
                var c = FilterKernels.Premultiply(Channel(sums[p * 4]), Channel(sums[(p * 4) + 1]), Channel(sums[(p * 4) + 2]), Channel(sums[(p * 4) + 3]));
                dst.Set(rect.X0 + p, y, FilterKernels.Pack(c.R), FilterKernels.Pack(c.G), FilterKernels.Pack(c.B), FilterKernels.Pack(c.A));
            }
        }
    }

    private static long SatLong(double v) => double.IsNaN(v) ? 0 : v >= long.MaxValue ? long.MaxValue : v <= long.MinValue ? long.MinValue : (long)v;

    private static (byte[] Selector, float[] Gradients) Lattice(long seed)
    {
        long state = SetupSeed(seed);
        long Next()
        {
            state = Random(state);
            return state;
        }
        double Component() => ((Next() % (2 * BSize)) - BSize) / (double)BSize;
        float[] gradients = new float[BSize * 8];
        // The setup of SVG 1.1 (§15.24), which all implementations kept.
        for (int channel = 0; channel < 4; channel++)
        {
            for (int g = 0; g < BSize; g++)
            {
                double x = Component(), y = Component();
                double length = Math.Sqrt((x * x) + (y * y));
                if (length > 0)
                {
                    x /= length;
                    y /= length;
                }
                gradients[(g * 8) + channel] = (float)x;
                gradients[(g * 8) + channel + 4] = (float)y;
            }
        }
        byte[] selector = new byte[BSize];
        for (int i = 0; i < BSize; i++)
        {
            selector[i] = (byte)i;
        }
        for (int i = BSize - 1; i >= 1; i--)
        {
            int j = (int)(Next() % BSize);
            (selector[i], selector[j]) = (selector[j], selector[i]);
        }
        return (selector, gradients);
    }

    private static long SetupSeed(long seed)
    {
        if (seed <= 0)
        {
            seed = -(seed % (RandM - 1)) + 1;
        }
        return Math.Min(seed, RandM - 1);
    }

    private static long Random(long seed)
    {
        long result = (RandA * (seed % RandQ)) - (RandR * (seed / RandQ));
        return result <= 0 ? result + RandM : result;
    }

    private static double StitchFrequency(double frequency, double size)
    {
        if (frequency == 0)
        {
            return frequency;
        }
        double low = Math.Floor(size * frequency) / size;
        double high = Math.Ceiling(size * frequency) / size;
        return frequency / low < high / frequency ? low : high;
    }

    private static (long Cell, float Offset) LatticeCell(double t)
    {
        double cell = Math.Truncate(t);
        double offset = double.IsFinite(t) ? t - cell : 0;
        return (SatLong(cell), (float)offset);
    }

    private static float SCurve(float t) => t * t * (3 - (2 * t));

    private static long Wrap(long b, long wrap, long size) => b >= wrap ? unchecked(b - size) : b;
}
