namespace Gpui.Svg;

/// <summary>
/// A cubic Bézier in double precision with kurbo 0.13's arc length (adaptive Gauss-Legendre
/// quadrature) and its inverse (the ITP solver), as usvg's text-on-path layout uses them.
/// </summary>
internal readonly record struct CubicBez(double X0, double Y0, double X1, double Y1, double X2, double Y2, double X3, double Y3)
{
    /// <summary>kurbo's <c>Line::eval(0.33)</c>/<c>(0.66)</c> cubic for a straight segment.</summary>
    public static CubicBez FromLine(double px, double py, double x, double y) =>
        new(px, py, px + (0.33 * (x - px)), py + (0.33 * (y - py)), px + (0.66 * (x - px)), py + (0.66 * (y - py)), x, y);

    public static CubicBez FromQuad(double x0, double y0, double cx, double cy, double x2, double y2) =>
        new(x0, y0, x0 + (2.0 / 3.0 * (cx - x0)), y0 + (2.0 / 3.0 * (cy - y0)), x2 + (2.0 / 3.0 * (cx - x2)), y2 + (2.0 / 3.0 * (cy - y2)), x2, y2);

    public (double X, double Y) Eval(double t)
    {
        double mt = 1 - t;
        double x = (X0 * (mt * mt * mt)) + (((X1 * (mt * mt * 3.0)) + (((X2 * (mt * 3.0)) + (X3 * t)) * t)) * t);
        double y = (Y0 * (mt * mt * mt)) + (((Y1 * (mt * mt * 3.0)) + (((Y2 * (mt * 3.0)) + (Y3 * t)) * t)) * t);
        return (x, y);
    }

    /// <summary>The derivative (a quadratic) at <paramref name="t"/>.</summary>
    public (double X, double Y) Deriv(double t)
    {
        double ax = 3.0 * (X1 - X0), ay = 3.0 * (Y1 - Y0);
        double bx = 3.0 * (X2 - X1), by = 3.0 * (Y2 - Y1);
        double cx = 3.0 * (X3 - X2), cy = 3.0 * (Y3 - Y2);
        double mt = 1 - t;
        return ((ax * (mt * mt)) + (((bx * (mt * 2.0)) + (cx * t)) * t), (ay * (mt * mt)) + (((by * (mt * 2.0)) + (cy * t)) * t));
    }

    public CubicBez Subsegment(double t0, double t1)
    {
        (double p0x, double p0y) = Eval(t0);
        (double p3x, double p3y) = Eval(t1);
        double scale = (t1 - t0) * (1.0 / 3.0);
        (double d0x, double d0y) = Deriv(t0);
        (double d1x, double d1y) = Deriv(t1);
        return new(p0x, p0y, p0x + (scale * d0x), p0y + (scale * d0y), p3x - (scale * d1x), p3y - (scale * d1y), p3x, p3y);
    }

    public (CubicBez, CubicBez) Subdivide()
    {
        (double pmx, double pmy) = Eval(0.5);
        return (
            new(X0, Y0, 0.5 * (X0 + X1), 0.5 * (Y0 + Y1), (X0 + (X1 * 2.0) + X2) * 0.25, (Y0 + (Y1 * 2.0) + Y2) * 0.25, pmx, pmy),
            new(pmx, pmy, (X1 + (X2 * 2.0) + X3) * 0.25, (Y1 + (Y2 * 2.0) + Y3) * 0.25, 0.5 * (X2 + X3), 0.5 * (Y2 + Y3), X3, Y3));
    }

    public double Arclen(double accuracy) => ArclenRec(this, accuracy, 0);

    private static readonly (double W, double X)[] Gauss8 =
    [
        (0.3626837833783620, -0.1834346424956498), (0.3626837833783620, 0.1834346424956498),
        (0.3137066458778873, -0.5255324099163290), (0.3137066458778873, 0.5255324099163290),
        (0.2223810344533745, -0.7966664774136267), (0.2223810344533745, 0.7966664774136267),
        (0.1012285362903763, -0.9602898564975363), (0.1012285362903763, 0.9602898564975363),
    ];

    private static readonly (double W, double X)[] Gauss8Half =
    [
        (0.3626837833783620, 0.1834346424956498), (0.3137066458778873, 0.5255324099163290),
        (0.2223810344533745, 0.7966664774136267), (0.1012285362903763, 0.9602898564975363),
    ];

    private static readonly (double W, double X)[] Gauss16Half =
    [
        (0.1894506104550685, 0.0950125098376374), (0.1826034150449236, 0.2816035507792589),
        (0.1691565193950025, 0.4580167776572274), (0.1495959888165767, 0.6178762444026438),
        (0.1246289712555339, 0.7554044083550030), (0.0951585116824928, 0.8656312023878318),
        (0.0622535239386479, 0.9445750230732326), (0.0271524594117541, 0.9894009349916499),
    ];

    private static readonly (double W, double X)[] Gauss24Half =
    [
        (0.1279381953467522, 0.0640568928626056), (0.1258374563468283, 0.1911188674736163),
        (0.1216704729278034, 0.3150426796961634), (0.1155056680537256, 0.4337935076260451),
        (0.1074442701159656, 0.5454214713888396), (0.0976186521041139, 0.6480936519369755),
        (0.0861901615319533, 0.7401241915785544), (0.0733464814110803, 0.8200019859739029),
        (0.0592985849154368, 0.8864155270044011), (0.0442774388174198, 0.9382745520027328),
        (0.0285313886289337, 0.9747285559713095), (0.0123412297999872, 0.9951872199970213),
    ];

    private static double Hypot(double x, double y) => Math.Sqrt((x * x) + (y * y));

    private static double QuadratureCore((double W, double X)[] coeffs, double dmx, double dmy, double dm1x, double dm1y, double dm2x, double dm2y)
    {
        double sum = 0;
        foreach ((double wi, double xi) in coeffs)
        {
            double dx = dmx + (dm2x * (xi * xi)), dy = dmy + (dm2y * (xi * xi));
            double dpx = Hypot(dx + (dm1x * xi), dy + (dm1y * xi));
            double dmxv = Hypot(dx - (dm1x * xi), dy - (dm1y * xi));
            sum += (Math.Sqrt(2.25) * wi) * (dpx + dmxv);
        }
        return sum;
    }

    private static double ArclenRec(CubicBez c, double accuracy, int depth)
    {
        double d03x = c.X3 - c.X0, d03y = c.Y3 - c.Y0;
        double d01x = c.X1 - c.X0, d01y = c.Y1 - c.Y0;
        double d12x = c.X2 - c.X1, d12y = c.Y2 - c.Y1;
        double d23x = c.X3 - c.X2, d23y = c.Y3 - c.Y2;
        double lpLc = Hypot(d01x, d01y) + Hypot(d12x, d12y) + Hypot(d23x, d23y) - Hypot(d03x, d03y);
        double dd1x = d12x - d01x, dd1y = d12y - d01y;
        double dd2x = d23x - d12x, dd2y = d23y - d12y;
        double dmx = (0.25 * (d01x + d23x)) + (0.5 * d12x), dmy = (0.25 * (d01y + d23y)) + (0.5 * d12y);
        double dm1x = 0.5 * (dd2x + dd1x), dm1y = 0.5 * (dd2y + dd1y);
        double dm2x = 0.25 * (dd2x - dd1x), dm2y = 0.25 * (dd2y - dd1y);
        double est = 0;
        foreach ((double wi, double xi) in Gauss8)
        {
            double ax = dmx + (dm1x * xi) + (dm2x * (xi * xi)), ay = dmy + (dm1y * xi) + (dm2y * (xi * xi));
            double bx = dm1x + (dm2x * (2.0 * xi)), by = dm1y + (dm2y * (2.0 * xi));
            est += wi * (((bx * bx) + (by * by)) / ((ax * ax) + (ay * ay)));
        }
        double e8 = Math.Min(Math.Pow(est, 3) * 2.5e-6, 3e-2) * lpLc;
        if (e8 < accuracy)
        {
            return QuadratureCore(Gauss8Half, dmx, dmy, dm1x, dm1y, dm2x, dm2y);
        }
        double e16 = Math.Min(Math.Pow(est, 6) * 1.5e-11, 9e-3) * lpLc;
        if (e16 < accuracy)
        {
            return QuadratureCore(Gauss16Half, dmx, dmy, dm1x, dm1y, dm2x, dm2y);
        }
        double e24 = Math.Min(Math.Pow(est, 9) * 3.5e-16, 3.5e-3) * lpLc;
        if (e24 < accuracy || depth >= 20)
        {
            return QuadratureCore(Gauss24Half, dmx, dmy, dm1x, dm1y, dm2x, dm2y);
        }
        (CubicBez c0, CubicBez c1) = c.Subdivide();
        return ArclenRec(c0, accuracy * 0.5, depth + 1) + ArclenRec(c1, accuracy * 0.5, depth + 1);
    }

    /// <summary>kurbo's default <c>inv_arclen</c>: the parameter at an arc length from the start.</summary>
    public double InvArclen(double arclen, double accuracy)
    {
        if (arclen <= 0)
        {
            return 0;
        }
        double total = Arclen(accuracy);
        if (arclen >= total)
        {
            return 1;
        }
        double tLast = 0, arclenLast = 0;
        double epsilon = accuracy / total;
        double n = 1.0 - Math.Min(Math.Ceiling(Math.Log2(epsilon)), 0);
        double inner = accuracy / n;
        CubicBez self = this;
        double F(double t)
        {
            double arc;
            double dir;
            if (t > tLast)
            {
                arc = self.Subsegment(tLast, t).Arclen(inner);
                dir = 1;
            }
            else
            {
                arc = self.Subsegment(t, tLast).Arclen(inner);
                dir = -1;
            }
            arclenLast += arc * dir;
            tLast = t;
            return arclenLast - arclen;
        }
        return SolveItp(F, 0, 1, epsilon, 1, 0.2, -arclen, total - arclen);
    }

    private static double SolveItp(Func<double, double> f, double a, double b, double epsilon, int n0, double k1, double ya, double yb)
    {
        int n12 = (int)Math.Max(Math.Ceiling(Math.Log2((b - a) / epsilon)) - 1.0, 0);
        int nmax = n0 + n12;
        double scaledEpsilon = epsilon * (1UL << Math.Min(nmax, 63));
        while (b - a > 2.0 * epsilon)
        {
            double x12 = 0.5 * (a + b);
            double r = scaledEpsilon - (0.5 * (b - a));
            double xf = ((yb * a) - (ya * b)) / (yb - ya);
            double sigma = x12 - xf;
            double delta = k1 * Math.Pow(b - a, 2);
            double xt = delta <= Math.Abs(x12 - xf) ? xf + Math.CopySign(delta, sigma) : x12;
            double xitp = Math.Abs(xt - x12) <= r ? xt : x12 - Math.CopySign(r, sigma);
            double yitp = f(xitp);
            if (yitp > 0)
            {
                b = xitp;
                yb = yitp;
            }
            else if (yitp < 0)
            {
                a = xitp;
                ya = yitp;
            }
            else
            {
                return xitp;
            }
            scaledEpsilon *= 0.5;
        }
        return 0.5 * (a + b);
    }
}
