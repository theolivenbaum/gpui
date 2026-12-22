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
}
