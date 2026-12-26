using System.Numerics;

namespace Gpui.Tests;

/// <summary>
/// The original fills paths from exact quadratic curves and strokes them with tiny-skia; these pin
/// the port's flattening close enough to that to match its pixels (the visual <c>paths</c> scene).
/// </summary>
public sealed class PathBuilderAccuracyTests
{
    [Fact]
    public void ArcCircleAreaMatchesTheExactCircle()
    {
        // The paths scene's circle: two half arcs of radius 34.
        const float r = 34;
        using var builder = PathBuilder.Fill();
        builder.MoveTo(new Point<Pixels>(40 + r, 40));
        builder.ArcTo(new Point<Pixels>(r, r), 0, false, false, new Point<Pixels>(40 - r, 40));
        builder.ArcTo(new Point<Pixels>(r, r), 0, false, false, new Point<Pixels>(40 + r, 40));
        builder.Close();
        double area = Math.Abs(SignedArea(builder.Vertices.AsReadOnlySpan()));
        double exact = Math.PI * r * r;
        // Chords inside the circle lose area; a quarter-pixel tolerance lost ~1%, a visible rim.
        Assert.InRange(area / exact, 0.999, 1.0);
    }

    [Fact]
    public void QuadraticCurveStaysWithinAFewHundredthsOfAPixel()
    {
        Vector2 p0 = new(4, 74), c = new(40, 20), p2 = new(76, 74);
        using var builder = PathBuilder.Fill();
        builder.MoveTo(new Point<Pixels>(p0.X, p0.Y));
        builder.QuadTo(new Point<Pixels>(c.X, c.Y), new Point<Pixels>(p2.X, p2.Y));
        ReadOnlySpan<Vector2> v = builder.Vertices.AsReadOnlySpan();
        float farthest = 0;
        for (int i = 0; i <= 400; i++)
        {
            float t = i / 400f, mt = 1 - t;
            farthest = MathF.Max(farthest, DistanceToPolyline(v, (mt * mt * p0) + (2 * mt * t * c) + (t * t * p2)));
        }
        Assert.True(farthest <= 0.03f, $"the flattened curve strays {farthest} px from the curve");
    }

    [Fact]
    public void FilledCubicIsApproximatedWithLyonsQuadratics()
    {
        // path_geometry's cubic: lyon splits it into 4 quadratics at a 0.25 px tolerance, whose
        // endpoints lie on the cubic at t = 1/4, 1/2, 3/4.
        Vector2 p0 = new(10, 36), c1 = new(94, 36), c2 = new(34, -12), p3 = new(70, 84);
        Assert.Equal(4, PathBuilder.NumQuadratics(p0, c1, c2, p3, PathBuilder.QuadraticTolerance));
        using var builder = PathBuilder.Fill();
        builder.MoveTo(new Point<Pixels>(p0.X, p0.Y));
        builder.CubicTo(new Point<Pixels>(c1.X, c1.Y), new Point<Pixels>(c2.X, c2.Y), new Point<Pixels>(p3.X, p3.Y));
        ReadOnlySpan<Vector2> v = builder.Vertices.AsReadOnlySpan();
        foreach (float t in new[] { 0.25f, 0.5f, 0.75f })
        {
            float mt = 1 - t;
            Vector2 expected = (mt * mt * mt * p0) + (3 * mt * mt * t * c1) + (3 * mt * t * t * c2) + (t * t * t * p3);
            float nearest = float.MaxValue;
            foreach (Vector2 vertex in v)
            {
                nearest = MathF.Min(nearest, Vector2.Distance(vertex, expected));
            }
            Assert.True(nearest < 1e-3f, $"no vertex at B({t}) = {expected}; nearest is {nearest} away");
        }
        // Between those points the quadratics, not the cubic, are followed.
        float farthest = 0;
        for (int i = 0; i <= 400; i++)
        {
            farthest = MathF.Max(farthest, DistanceToPolyline(v, Bezier(p0, c1, c2, p3, i / 400f)));
        }
        Assert.InRange(farthest, 0.03f, PathBuilder.QuadraticTolerance);
    }

    [Theory]
    [InlineData(LineJoin.Miter, 2.198f)]   // past the limit: beveled at the segments' outer corners
    [InlineData(LineJoin.MiterClip, 16f)]  // cut at the limit: 2 × half width from the corner
    [InlineData(LineJoin.Bevel, 2.198f)]
    public void MiterClipCutsTheMiterAtTheLimit(LineJoin join, float reach)
    {
        // path_geometry's acute corner at miter limit 2 and width 16.
        using var builder = PathBuilder.Stroke(16).WithStyle(new StrokeOptions(16, join, LineCap.Butt, 2));
        builder.MoveTo(new Point<Pixels>(40, 84));
        builder.LineTo(new Point<Pixels>(52, 42));
        builder.LineTo(new Point<Pixels>(64, 84));
        using PathBuilder outline = builder.StrokeOutline();
        // Distance beyond the corner along its outward bisector (straight up).
        float highest = float.MinValue;
        foreach (Vector2 vertex in outline.Vertices.AsReadOnlySpan())
        {
            highest = MathF.Max(highest, 42 - vertex.Y);
        }
        Assert.Equal(reach, highest, 0.01f);
    }

    private static Vector2 Bezier(Vector2 p0, Vector2 c1, Vector2 c2, Vector2 p3, float t)
    {
        float mt = 1 - t;
        return (mt * mt * mt * p0) + (3 * mt * mt * t * c1) + (3 * mt * t * t * c2) + (t * t * t * p3);
    }

    private static float DistanceToPolyline(ReadOnlySpan<Vector2> points, Vector2 p)
    {
        float best = float.MaxValue;
        for (int i = 1; i < points.Length; i++)
        {
            Vector2 a = points[i - 1], ab = points[i] - a;
            float t = Math.Clamp(Vector2.Dot(p - a, ab) / MathF.Max(ab.LengthSquared(), 1e-12f), 0, 1);
            best = MathF.Min(best, Vector2.Distance(p, a + (ab * t)));
        }
        return best;
    }

    private static double SignedArea(ReadOnlySpan<Vector2> points)
    {
        double area = 0;
        for (int i = 0; i < points.Length; i++)
        {
            Vector2 a = points[i], b = points[(i + 1) % points.Length];
            area += ((double)a.X * b.Y) - ((double)b.X * a.Y);
        }
        return area / 2;
    }
}
