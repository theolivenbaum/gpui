using System.Numerics;

namespace Gpui.Tests;

/// <summary>
/// The public stroke API of <see cref="PathBuilder"/> (Rust's <c>PathBuilder::stroke</c>, <c>with_style</c>, joins and caps, transforms):
/// what region <see cref="PathBuilder.StrokeOutline"/> covers, checked with the non-zero rule the outline is filled by.
/// </summary>
public sealed class PathStrokeTests
{
    private static Point<Pixels> P(float x, float y) => new(x, y);

    /// <summary>Whether <paramref name="point"/> is inside the outline by the non-zero rule.</summary>
    private static bool Covers(PathBuilder outline, float x, float y)
    {
        ReadOnlySpan<Vector2> v = outline.Vertices.AsReadOnlySpan();
        ReadOnlySpan<int> ends = outline.ContourEnds.AsReadOnlySpan();
        int winding = 0, start = 0;
        foreach (int end in ends)
        {
            for (int i = start; i < end; i++)
            {
                Vector2 a = v[i], b = v[i + 1 < end ? i + 1 : start];
                float cross = ((b.X - a.X) * (y - a.Y)) - ((x - a.X) * (b.Y - a.Y));
                if (a.Y <= y && b.Y > y && cross > 0)
                {
                    winding++;
                }
                else if (a.Y > y && b.Y <= y && cross < 0)
                {
                    winding--;
                }
            }
            start = end;
        }
        return winding != 0;
    }

    private static PathBuilder Square(StrokeOptions options)
    {
        var builder = PathBuilder.Stroke(new Pixels(options.LineWidth)).WithStyle(options);
        builder.MoveTo(P(10, 10)).LineTo(P(50, 10)).LineTo(P(50, 50)).LineTo(P(10, 50)).Close();
        return builder;
    }

    [Theory]
    [InlineData(LineJoin.Miter, true, true)]
    [InlineData(LineJoin.MiterClip, true, true)]
    [InlineData(LineJoin.Round, false, true)]
    [InlineData(LineJoin.Bevel, false, false)]
    public void ClosedContoursJoinAtEveryCornerIncludingTheStart(LineJoin join, bool coversCorner, bool coversRoundEdge)
    {
        using PathBuilder square = Square(new StrokeOptions(8, join));
        using PathBuilder outline = square.StrokeOutline();
        Assert.Equal(FillRule.NonZero, outline.FillRule);
        // Along the edges: 4 px either side of the line, inside and outside.
        Assert.True(Covers(outline, 30, 7));
        Assert.True(Covers(outline, 30, 13));
        Assert.False(Covers(outline, 30, 15));
        Assert.False(Covers(outline, 30, 5));
        Assert.False(Covers(outline, 30, 30));
        // The outer corner: a miter reaches (6, 6), a round join only the circle of radius 4, a bevel neither.
        // The start corner (10, 10) of the closed contour joins like the others.
        foreach ((float cx, float cy, float dx, float dy) in new[] { (10f, 10f, -1f, -1f), (50f, 10f, 1f, -1f), (50f, 50f, 1f, 1f) })
        {
            Assert.Equal(coversCorner, Covers(outline, cx + (dx * 3.6f), cy + (dy * 3.6f)));
            Assert.Equal(coversRoundEdge, Covers(outline, cx + (dx * 2.6f), cy + (dy * 2.6f)));
        }
    }

    [Theory]
    [InlineData(LineCap.Butt, false, false)]
    [InlineData(LineCap.Square, true, true)]
    [InlineData(LineCap.Round, true, false)]
    public void OpenContoursEndInTheirCaps(LineCap cap, bool coversPastEnd, bool coversCapCorner)
    {
        using var line = PathBuilder.Stroke(new Pixels(6)).WithStyle(new StrokeOptions(6, LineCap: cap));
        line.MoveTo(P(20, 20)).LineTo(P(60, 20));
        using PathBuilder outline = line.StrokeOutline();
        Assert.True(Covers(outline, 40, 22.5f));
        Assert.Equal(coversPastEnd, Covers(outline, 62.5f, 20));
        Assert.Equal(coversPastEnd, Covers(outline, 17.5f, 20));
        Assert.Equal(coversCapCorner, Covers(outline, 62.5f, 22.5f));
        Assert.False(Covers(outline, 63.5f, 20));
    }

    [Fact]
    public void StrokedArcsCoverABandAroundTheCurve()
    {
        using var arc = PathBuilder.Stroke(new Pixels(4));
        arc.MoveTo(P(70, 40)).ArcTo(P(30, 30), new Pixels(0), false, true, P(10, 40));
        using PathBuilder outline = arc.StrokeOutline();
        for (int i = 1; i < 12; i++)
        {
            float angle = MathF.PI * i / 12;
            (float sin, float cos) = MathF.SinCos(angle);
            // The sweep runs through the bottom half (y down): radius 30 about (40, 40), 2 px either side.
            Assert.True(Covers(outline, 40 + (cos * 31.6f), 40 + (sin * 31.6f)), $"outer edge at {i}");
            Assert.True(Covers(outline, 40 + (cos * 28.4f), 40 + (sin * 28.4f)), $"inner edge at {i}");
            Assert.False(Covers(outline, 40 + (cos * 32.6f), 40 + (sin * 32.6f)), $"past the outer edge at {i}");
            Assert.False(Covers(outline, 40 + (cos * 27.4f), 40 + (sin * 27.4f)), $"past the inner edge at {i}");
        }
        Assert.False(Covers(outline, 40, 10));
    }

    [Fact]
    public void RelativeArcToIsRelativeToTheCurrentPoint()
    {
        using var absolute = new PathBuilder();
        absolute.MoveTo(P(70, 40)).ArcTo(P(30, 30), new Pixels(0), false, true, P(10, 40));
        using var relative = new PathBuilder();
        relative.MoveTo(P(70, 40)).RelativeArcTo(P(30, 30), new Pixels(0), false, true, P(-60, 0));
        Assert.Equal(absolute.Vertices.AsReadOnlySpan().ToArray(), relative.Vertices.AsReadOnlySpan().ToArray());
    }

    [Fact]
    public void TransformsMoveTheGeometryButNotTheStrokeWidth()
    {
        using var line = PathBuilder.Stroke(new Pixels(4));
        line.MoveTo(P(0, 0)).LineTo(P(10, 0));
        line.Scale(2).Translate(P(5, 7));
        using PathBuilder outline = line.StrokeOutline();
        Assert.Null(outline.Transformation);
        // Scaled to 20 px long, then moved: from (5, 7) to (25, 7), still 4 px wide.
        Assert.True(Covers(outline, 24, 8.5f));
        Assert.False(Covers(outline, 24, 9.5f));
        Assert.False(Covers(outline, 26, 7));
        Assert.True(Covers(outline, 6, 7));

        using var rotated = PathBuilder.Stroke(new Pixels(2));
        rotated.MoveTo(P(0, 0)).LineTo(P(10, 0)).Rotate(90);
        using PathBuilder down = rotated.StrokeOutline();
        Assert.True(Covers(down, 0, 9));
        Assert.False(Covers(down, 9, 0));
    }

    [Fact]
    public void PaintPathAppliesTheTransformToFills()
    {
        var cx = new TestAppContext(0);
        TestWindowHandle<Painter> window = cx.OpenWindow((_, app) => app.New(() => new Painter()), new Size<Pixels>(100, 100));
        PaintedPath path = Assert.Single(window.Scene.Paths.AsSpan().ToArray());
        Assert.Equal(new Bounds<ScaledPixels>(new(new(30), new(40)), new(new(20), new(10))), path.Bounds);
    }

    [Fact]
    public void FillOptionsMakeAFillAndDefaultToEvenOdd()
    {
        using PathBuilder builder = PathBuilder.Stroke(new Pixels(3)).WithStyle(new FillOptions());
        Assert.False(builder.IsStroke);
        Assert.Equal(FillRule.EvenOdd, builder.FillRule);
        builder.WithStyle(new FillOptions(FillRule.NonZero));
        Assert.Equal(FillRule.NonZero, builder.FillRule);
    }

    [Fact]
    public void DefaultStrokeOptionsAreRusts()
    {
        Assert.Equal(new StrokeOptions(1, LineJoin.Miter, LineCap.Butt, 4), new StrokeOptions());
        // A fill builder outlines with the default 1 px stroke.
        using var line = PathBuilder.Fill();
        line.MoveTo(P(0, 0)).LineTo(P(10, 0));
        using PathBuilder outline = line.StrokeOutline();
        Assert.True(Covers(outline, 5, 0.4f));
        Assert.False(Covers(outline, 5, 0.6f));
    }

    private sealed class Painter : IRender<Painter>
    {
        public IIntoElement Render(Window window, Context<Painter> cx) => Canvas((_, w, _) =>
        {
            using var rect = PathBuilder.Fill();
            rect.MoveTo(P(0, 0)).LineTo(P(10, 0)).LineTo(P(10, 5)).LineTo(P(0, 5)).Close();
            rect.Scale(2).Translate(P(30, 40));
            w.PaintPath(rect, Hsla.Black);
        }).SizeFull();
    }

    // A check mark (Tesserae's checkbox: an L rotated 45°, and a sharper variant): the outline covers exactly the
    // stroke, the two segment bands plus the miter wedge on the outer side of the join, with no spur anywhere else.
    [Theory]
    [InlineData(3f, 2f, 4.5f, 90f)]
    [InlineData(2f, 1.5f, 4f, 90f)]
    [InlineData(2f, 0.4f, 4f, 90f)]
    [InlineData(2f, 2f, 5f, 60f)]
    [InlineData(1.5f, 3f, 6f, 40f)]
    public void PolylineJoinsCoverOnlyTheStrokeAndItsMiter(float width, float shortArm, float longArm, float angleDegrees)
    {
        float hw = width / 2;
        Vector2 b = new(20.3f, 24.7f);
        (float s0, float c0) = MathF.SinCos(MathF.PI * 3 / 4);
        Vector2 d0 = new(c0, s0); // from the corner towards the short arm's end (down-left rotated)
        (float s1, float c1) = MathF.SinCos((MathF.PI * 3 / 4) - (angleDegrees * MathF.PI / 180));
        Vector2 d1 = new(c1, s1);
        Vector2 a = b + (d0 * shortArm), t = b + (d1 * longArm);
        using var path = PathBuilder.Stroke(new Pixels(width));
        path.MoveTo(P(a.X, a.Y)).LineTo(P(b.X, b.Y)).LineTo(P(t.X, t.Y));
        using PathBuilder outline = path.StrokeOutline();

        // The outer side of the join, its miter tip, and the default miter limit of 4.
        Vector2 inA = Vector2.Normalize(b - a), inT = Vector2.Normalize(t - b);
        float sinHalf = MathF.Sqrt(MathF.Max(0, (1 + Vector2.Dot(inA, inT)) / 2));
        Vector2 bisector = Vector2.Normalize(inA - inT);
        Vector2 miter = b + (bisector * (hw / sinHalf));
        bool hasMiter = 1 / sinHalf <= 4;
        Vector2 n0 = new Vector2(-inA.Y, inA.X) * hw, n1 = new Vector2(-inT.Y, inT.X) * hw;
        if (Vector2.Dot(n0, bisector) < 0)
        {
            n0 = -n0;
            n1 = -n1;
        }

        static float SegmentDistance(Vector2 p, Vector2 s, Vector2 e, out bool withinEnds)
        {
            Vector2 d = e - s;
            float t = Vector2.Dot(p - s, d) / d.LengthSquared();
            withinEnds = t is >= 0 and <= 1;
            return withinEnds ? MathF.Abs(((p.X - s.X) * d.Y) - ((p.Y - s.Y) * d.X)) / d.Length() : float.MaxValue;
        }
        static float EdgeDistance(Vector2 p, Vector2 s, Vector2 e)
        {
            Vector2 d = e - s;
            return d.LengthSquared() < 1e-12f ? Vector2.Distance(p, s) : MathF.Abs(((p.X - s.X) * d.Y) - ((p.Y - s.Y) * d.X)) / d.Length();
        }
        static bool InTriangle(Vector2 p, Vector2 x, Vector2 y, Vector2 z)
        {
            float Cross(Vector2 o, Vector2 u, Vector2 v) => ((u.X - o.X) * (v.Y - o.Y)) - ((u.Y - o.Y) * (v.X - o.X));
            float d1 = Cross(p, x, y), d2 = Cross(p, y, z), d3 = Cross(p, z, x);
            return !((d1 < 0 || d2 < 0 || d3 < 0) && (d1 > 0 || d2 > 0 || d3 > 0));
        }
        float Margin(Vector2 p)
        {
            // Positive inside the expected stroke region, by how far (approximately); negative outside.
            float da = SegmentDistance(p, a, b, out bool inA2), dt = SegmentDistance(p, b, t, out bool inT2);
            float inside = MathF.Max(inA2 ? hw - da : -1, inT2 ? hw - dt : -1);
            Vector2 tip = hasMiter ? miter : (b + n0 + b + n1) / 2;
            if (InTriangle(p, b, b + n0, tip) || InTriangle(p, b, tip, b + n1))
            {
                // How far inside the wedge's outer edges.
                inside = MathF.Max(inside, MathF.Min(EdgeDistance(p, b + n0, tip), EdgeDistance(p, tip, b + n1)));
            }
            return inside;
        }

        for (float y = 5; y < 45; y += 0.137f)
        {
            for (float x = 5; x < 45; x += 0.137f)
            {
                var p = new Vector2(x, y);
                bool covered = Covers(outline, x, y);
                float margin = Margin(p);
                if (covered)
                {
                    // Covered points lie in the stroke (within float slop of its edges).
                    Assert.True(margin > -0.02f || NearRegion(p), $"spur at ({x}, {y})");
                }
                else if (margin > 0.02f)
                {
                    Assert.Fail($"hole at ({x}, {y})");
                }
            }
        }

        bool NearRegion(Vector2 p)
        {
            for (int i = 0; i < 8; i++)
            {
                (float s, float c) = MathF.SinCos(i * MathF.PI / 4);
                if (Margin(p + (new Vector2(c, s) * 0.03f)) > 0)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
