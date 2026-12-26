namespace Gpui.Svg.Filters;

/// <summary>
/// filtra's Gaussian blur (filtra_core 0.1.1 <c>blur.rs</c>, filtra_kernels <c>blur.rs</c>): each axis is
/// halved with [1, 3, 3, 1] / 8 until a variance of at most 4 is left, that rest is a small Gaussian
/// in 15-bit fixed point on the coarsest image, and the image is doubled back with [1, 3] / 4
/// interpolation. resvg 0.51 blurs with this; it no longer has the box-blur approximation of
/// earlier versions.
/// </summary>
internal static class FilterBlur
{
    private const int GaussFraction = 6;
    private const float MaxStdDev = 1e11f;

    /// <summary>Columns or rows from Start inclusive to End exclusive.</summary>
    internal readonly record struct Span(long Start, long End)
    {
        public static Span Empty => default;

        public static Span New(long start, long end) => start < end ? new Span(start, end) : Empty;

        public bool IsEmpty => Start >= End;

        public bool Contains(long i) => i >= Start && i < End;

        public Span Intersect(Span other) => New(Math.Max(Start, other.Start), Math.Min(End, other.End));

        public Span Grow(long by) => Map(this, (a, b) => (a - by, b + by));

        public Span Halved() => Map(this, (a, b) => (FloorDiv(a - 1, 2), FloorDiv(b, 2) + 1));

        public Span Doubled() => Map(this, (a, b) => ((2 * a) - 1, (2 * b) + 1));

        public Span DoublingReads() => Map(this, (a, b) => (FloorDiv(a, 2) - 1, FloorDiv(b - 1, 2) + 2));

        private static Span Map(Span s, Func<long, long, (long, long)> f)
        {
            if (s.IsEmpty)
            {
                return Empty;
            }
            (long a, long b) = f(s.Start, s.End);
            return New(a, b);
        }
    }

    internal static long FloorDiv(long a, long b)
    {
        long q = a / b;
        return a % b != 0 && (a < 0) != (b < 0) ? q - 1 : q;
    }

    private static long FloorMod(long a, long b) => ((a % b) + b) % b;

    internal enum Op : byte
    {
        Copy,
        Halve,
        Double,
        Gauss,
    }

    private sealed class Axis(int halvings, ushort[] weights)
    {
        public int Halvings { get; } = halvings;

        /// <summary>The weight of the centre then of the distances 1, 2, …, summing to 2^15 over both sides.</summary>
        public ushort[] Weights { get; } = weights;

        public static Axis New(float stdDev)
        {
            if (float.IsNaN(stdDev) || stdDev <= 0)
            {
                return new Axis(0, []);
            }
            double sd = Math.Min(stdDev, MaxStdDev);
            double variance = sd * sd;
            int halvings = 0;
            while (variance > 4.0)
            {
                variance = (variance - 1.5) / 4.0;
                halvings++;
            }
            int radius = (int)Math.Ceiling(3.0 * Math.Sqrt(variance));
            double[] exact = new double[radius + 1];
            for (int i = 0; i <= radius; i++)
            {
                exact[i] = Math.Exp(-((double)(i * i)) / (2.0 * variance));
            }
            double rest = 0;
            for (int i = 1; i <= radius; i++)
            {
                rest += exact[i];
            }
            double total = exact[0] + (2.0 * rest);
            ushort[] weights = new ushort[radius + 1];
            for (int i = 0; i <= radius; i++)
            {
                weights[i] = (ushort)Math.Round(exact[i] / total * 32768.0, MidpointRounding.AwayFromZero);
            }
            uint sum = weights[0];
            for (int i = 1; i <= radius; i++)
            {
                sum += 2u * weights[i];
            }
            // The rounding error goes to the centre; 2^15 - 1 leaves every 8-bit value unchanged.
            weights[0] = (ushort)Math.Min(weights[0] + 32768u - sum, 32767u);
            return new Axis(halvings, weights);
        }
    }

    private sealed record Pass(Op OpX, Op OpY, Span X, Span Y);

    private static (Span[] Down, Span[] Up) Layout(Axis axis, int levels, Span source, Span target)
    {
        Span Resampled(int level, Span span, Func<Span, Span> resample) => level < axis.Halvings ? resample(span) : span;
        var data = new List<Span> { source };
        var needed = new List<Span> { target };
        for (int level = 0; level < levels; level++)
        {
            data.Add(Resampled(level, data[level], s => s.Halved()));
            needed.Add(Resampled(level, needed[level], s => s.DoublingReads()));
        }
        long radius = Math.Max(axis.Weights.Length - 1, 0);
        Span gauss = needed[levels].Intersect(data[levels].Grow(radius));
        var down = new Span[levels + 1];
        if (levels > 0)
        {
            down[levels] = gauss.Grow(radius).Intersect(data[levels]);
        }
        for (int level = levels - 1; level >= 1; level--)
        {
            Span read = Resampled(level, down[level + 1], s => s.Doubled());
            down[level] = read.Intersect(data[level]);
        }
        var up = new Span[levels + 1];
        Array.Fill(up, gauss);
        for (int level = levels - 1; level >= 0; level--)
        {
            Span spread = Resampled(level, up[level + 1], s => s.Doubled());
            up[level] = needed[level].Intersect(spread);
        }
        return (down, up);
    }

    /// <summary>Blurs <paramref name="src"/> into <paramref name="dst"/> with standard deviations in pixels.</summary>
    public static void GaussianBlur(PixelImage src, PixelImage dst, float stdDevX, float stdDevY)
    {
        Axis ax = Axis.New(stdDevX), ay = Axis.New(stdDevY);
        if (ax.Weights.Length == 0 && ay.Weights.Length == 0)
        {
            FilterKernels.Offset(src, dst, 0, 0);
            return;
        }
        int levels = Math.Max(ax.Halvings, ay.Halvings);
        IntRect s = src.Rect, t = dst.Rect;
        (Span[] downX, Span[] upX) = Layout(ax, levels, Span.New(s.X0, s.X1), Span.New(t.X0, t.X1));
        (Span[] downY, Span[] upY) = Layout(ay, levels, Span.New(s.Y0, s.Y1), Span.New(t.Y0, t.Y1));
        if (upX[0].IsEmpty || upY[0].IsEmpty)
        {
            FilterKernels.Flood(dst, 0, 0, 0, 0);
            return;
        }
        Op Resampling(Axis axis, int level, Op op) => level < axis.Halvings ? op : Op.Copy;
        var passes = new List<Pass>();
        for (int level = 0; level < levels; level++)
        {
            passes.Add(new Pass(Resampling(ax, level, Op.Halve), Resampling(ay, level, Op.Halve), downX[level + 1], downY[level + 1]));
        }
        passes.Add(new Pass(ax.Weights.Length == 0 ? Op.Copy : Op.Gauss, ay.Weights.Length == 0 ? Op.Copy : Op.Gauss, upX[levels], upY[levels]));
        for (int level = levels - 1; level >= 0; level--)
        {
            passes.Add(new Pass(Resampling(ax, level, Op.Double), Resampling(ay, level, Op.Double), upX[level], upY[level]));
        }
        Plane current = Plane.FromImage(src);
        for (int i = 0; i < passes.Count; i++)
        {
            Pass pass = passes[i];
            current = Run(current, pass, ax.Weights, ay.Weights);
        }
        // The last pass covers its spans; the rest of the target is transparent.
        IntRect rect = dst.Rect;
        for (int y = rect.Y0; y < rect.Y1; y++)
        {
            for (int x = rect.X0; x < rect.X1; x++)
            {
                int i = current.Index(x, y);
                if (i < 0)
                {
                    dst.Set(x, y, 0, 0, 0, 0);
                }
                else
                {
                    dst.Set(x, y, current.Data[i], current.Data[i + 1], current.Data[i + 2], current.Data[i + 3]);
                }
            }
        }
    }

    /// <summary>An 8-bit image over spans; pixels outside are transparent.</summary>
    private sealed class Plane(Span x, Span y, byte[] data)
    {
        public Span X { get; } = x;

        public Span Y { get; } = y;

        public byte[] Data { get; } = data;

        public static Plane FromImage(PixelImage image)
        {
            IntRect r = image.Rect;
            return new Plane(Span.New(r.X0, r.X1), Span.New(r.Y0, r.Y1), image.Data);
        }

        public int Index(long x, long y) =>
            X.Contains(x) && Y.Contains(y) ? (int)((((y - Y.Start) * (X.End - X.Start)) + (x - X.Start)) * 4) : -1;

        public int Get(long x, long y, int channel) => Index(x, y) is var i && i >= 0 ? Data[i + channel] : 0;
    }

    private static int Fraction(Op op) => op switch
    {
        Op.Copy => 0,
        Op.Halve => 3,
        Op.Double => 2,
        Op.Gauss => GaussFraction,
    };

    private static int MulQ15(int v, int weight) => ((v * weight) + (1 << 14)) >> 15;

    private static int Round(int v, int bits) => (v + ((1 << bits) >> 1)) >> bits;

    /// <summary>The horizontal step of a pass at input column/row: a 16-bit value with <see cref="Fraction"/> bits.</summary>
    private static int Horizontal(Plane input, Op op, ushort[] weights, long x, long y, int c)
    {
        switch (op)
        {
            case Op.Copy:
                return input.Get(x, y, c);
            case Op.Halve:
            {
                int before = input.Get((2 * x) - 1, y, c), even = input.Get(2 * x, y, c);
                int odd = input.Get((2 * x) + 1, y, c), after = input.Get((2 * x) + 2, y, c);
                return before + after + (3 * (even + odd));
            }
            case Op.Double:
            {
                long m = FloorDiv(x, 2);
                int centre = 3 * input.Get(m, y, c);
                return FloorMod(x, 2) == 0 ? input.Get(m - 1, y, c) + centre : input.Get(m + 1, y, c) + centre;
            }
            case Op.Gauss:
            {
                int r = weights.Length - 1;
                int sum = MulQ15(input.Get(x, y, c) << GaussFraction, weights[0]);
                for (int i = 1; i <= r; i++)
                {
                    sum += MulQ15((input.Get(x + i, y, c) + input.Get(x - i, y, c)) << GaussFraction, weights[i]);
                }
                return sum & 0xFFFF;
            }
        }
        throw new InvalidOperationException();
    }

    private static Plane Run(Plane input, Pass pass, ushort[] weightsX, ushort[] weightsY)
    {
        long width = pass.X.End - pass.X.Start, height = pass.Y.End - pass.Y.Start;
        byte[] data = new byte[Math.Max(0, width * height * 4)];
        var output = new Plane(pass.X, pass.Y, data);
        if (width <= 0 || height <= 0)
        {
            return output;
        }
        int fraction = Fraction(pass.OpX);
        int rowCount = pass.OpY switch
        {
            Op.Copy => 1,
            Op.Halve => 4,
            Op.Double => 3,
            Op.Gauss => (2 * weightsY.Length) - 1,
        };
        // Horizontal results per input row, computed once.
        var rows = new Dictionary<long, int[]>();
        int[] Row(long inputY)
        {
            if (rows.TryGetValue(inputY, out int[]? row))
            {
                return row;
            }
            row = new int[width * 4];
            if (input.Y.Contains(inputY))
            {
                for (long x = 0; x < width; x++)
                {
                    for (int c = 0; c < 4; c++)
                    {
                        row[(x * 4) + c] = Horizontal(input, pass.OpX, weightsX, pass.X.Start + x, inputY, c);
                    }
                }
            }
            rows[inputY] = row;
            return row;
        }
        var taps = new int[rowCount][];
        for (long y = pass.Y.Start; y < pass.Y.End; y++)
        {
            long top = pass.OpY switch
            {
                Op.Copy => y,
                Op.Halve => (2 * y) - 1,
                Op.Double => FloorDiv(y, 2) - 1,
                Op.Gauss => y - (weightsY.Length - 1),
            };
            for (int i = 0; i < rowCount; i++)
            {
                taps[i] = Row(top + i);
            }
            bool odd = FloorMod(y, 2) == 1;
            long outRow = (y - pass.Y.Start) * width * 4;
            for (long k = 0; k < width * 4; k++)
            {
                int v;
                switch (pass.OpY)
                {
                    case Op.Copy:
                        v = Round(taps[0][k], fraction);
                        break;
                    case Op.Halve:
                        v = Round(taps[0][k] + taps[3][k] + (3 * (taps[1][k] + taps[2][k])), fraction + 3);
                        break;
                    case Op.Double:
                    {
                        int outer = odd ? taps[2][k] : taps[0][k];
                        v = Round(outer + (3 * taps[1][k]), fraction + 2);
                        break;
                    }
                    case Op.Gauss:
                    {
                        int r = weightsY.Length - 1;
                        int scale = GaussFraction - fraction;
                        int sum = MulQ15(taps[r][k] << scale, weightsY[0]);
                        for (int i = 0; i < r; i++)
                        {
                            sum += MulQ15((taps[r - 1 - i][k] + taps[r + 1 + i][k]) << scale, weightsY[i + 1]);
                        }
                        v = Round(sum & 0xFFFF, GaussFraction);
                        break;
                    }
                    default:
                        throw new InvalidOperationException();
                }
                data[outRow + k] = (byte)v;
            }
        }
        return output;
    }
}
