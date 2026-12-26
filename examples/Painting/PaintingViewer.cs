namespace Gpui.Examples.Painting;

/// <summary>
/// Vector paths: translucent fills over quads, arcs, a star with a gradient, curves, a pie chart, a stroked wave,
/// and freehand drawing with the mouse.
/// TODO(port): the Rust example also draws lyon's Rust logo (lyon_extra::rust_logo), whose path data isn't ported.
/// </summary>
public sealed class PaintingViewer : IRender<PaintingViewer>
{
    private readonly List<(Func<PathBuilder> Build, Background Color)> _defaultLines = [];
    private readonly List<(Bounds<Pixels> Bounds, Background Color)> _backgroundQuads;
    private readonly List<List<Point<Pixels>>> _lines = [];
    private Point<Pixels> _start;
    private bool _painting;

    public bool Dashed { get; private set; }

    public IReadOnlyList<List<Point<Pixels>>> Lines => _lines;

    private static Point<Pixels> P(float x, float y) => new(Px(x), Px(y));

    private static Bounds<Pixels> B(float x, float y, float w, float h) => new(P(x, y), new Size<Pixels>(Px(w), Px(h)));

    public PaintingViewer()
    {
        // Black squares beneath transparent paths.
        _backgroundQuads =
        [
            (B(70, 70, 40, 40), Black()),
            (B(170, 70, 40, 40), Black()),
            (B(270, 70, 40, 40), Black()),
            (B(370, 70, 40, 40), Black()),
            (B(450, 50, 80, 80), Black()),
        ];

        // 50% opaque red, blue, green and black paths that extend across the black quads.
        foreach ((float x, uint rgb) in new[] { (50f, 0xFF0000u), (150f, 0x0000FFu), (250f, 0x00FF00u), (350f, 0x000000u) })
        {
            float left = x;
            _defaultLines.Add((() =>
            {
                var builder = PathBuilder.Fill();
                builder.MoveTo(P(left, 50));
                builder.LineTo(P(left + 80, 50));
                builder.LineTo(P(left + 80, 130));
                builder.LineTo(P(left, 130));
                builder.Close();
                return builder;
            }, Rgb(rgb).WithAlpha(0.5f)));
        }

        // Two 50% opaque red circles overlapping - center should be darker red
        foreach (float centerX in new[] { 530f, 570f })
        {
            float cxv = centerX;
            _defaultLines.Add((() =>
            {
                var builder = PathBuilder.Fill();
                Point<Pixels> center = P(cxv, 85);
                Pixels radius = Px(30);
                builder.MoveTo(new Point<Pixels>(center.X + radius, center.Y));
                builder.ArcTo(new Point<Pixels>(radius, radius), Px(0), false, false, new Point<Pixels>(center.X - radius, center.Y));
                builder.ArcTo(new Point<Pixels>(radius, radius), Px(0), false, false, new Point<Pixels>(center.X + radius, center.Y));
                builder.Close();
                return builder;
            }, Rgb(0xFF0000).WithAlpha(0.5f)));
        }

        // draw a lightening bolt ⚡
        _defaultLines.Add((() => PathBuilder.Fill().AddPolygon([P(150, 300), P(200, 225), P(200, 275), P(250, 200)], false), Rgb(0x1d4ed8)));

        // draw a ⭐
        _defaultLines.Add((() =>
        {
            var builder = PathBuilder.Fill();
            builder.MoveTo(P(350, 200));
            builder.LineTo(P(370, 260));
            builder.LineTo(P(430, 260));
            builder.LineTo(P(380, 300));
            builder.LineTo(P(400, 360));
            builder.LineTo(P(350, 320));
            builder.LineTo(P(300, 360));
            builder.LineTo(P(320, 300));
            builder.LineTo(P(270, 260));
            builder.LineTo(P(330, 260));
            builder.LineTo(P(350, 200));
            return builder;
        }, LinearGradient(180, LinearColorStop(Rgb(0xFACC15), 0.7f), LinearColorStop(Rgb(0xD56D0C), 1)).WithColorSpace(ColorSpace.Oklab)));

        // draw linear gradient
        _defaultLines.Add((() =>
        {
            Bounds<Pixels> squareBounds = B(450, 200, 200, 80);
            Pixels height = squareBounds.Size.Height;
            Pixels horizontalOffset = height;
            Pixels verticalOffset = Px(30);
            var builder = PathBuilder.Fill();
            builder.MoveTo(squareBounds.BottomLeft);
            // Rust's curve_to(to, ctrl) is a quadratic Bézier.
            builder.QuadTo(squareBounds.Origin + new Point<Pixels>(Px(0), verticalOffset), squareBounds.Origin + new Point<Pixels>(horizontalOffset, verticalOffset));
            builder.LineTo(squareBounds.TopRight + new Point<Pixels>(-horizontalOffset, verticalOffset));
            builder.QuadTo(squareBounds.TopRight + new Point<Pixels>(Px(0), verticalOffset), squareBounds.BottomRight);
            builder.LineTo(squareBounds.BottomLeft);
            return builder;
        }, LinearGradient(180, LinearColorStop(Blue(), 0.4f), LinearColorStop(Red(), 1))));

        // draw a pie chart
        Point<Pixels> pieRadius = P(96, 96);
        Point<Pixels> pieCenter = P(775, 255);
        (Point<Pixels> Start, Point<Pixels> End, Rgba Color)[] segments =
        [
            (P(871, 255), P(747, 163), Rgb(0x1374e9)),
            (P(747, 163), P(679, 263), Rgb(0xe13527)),
            (P(679, 263), P(754, 349), Rgb(0x0751ce)),
            (P(754, 349), P(854, 310), Rgb(0x209742)),
            (P(854, 310), P(871, 255), Rgb(0xfbc10a)),
        ];
        foreach ((Point<Pixels> start, Point<Pixels> end, Rgba color) in segments)
        {
            _defaultLines.Add((() =>
            {
                var builder = PathBuilder.Fill();
                builder.MoveTo(start);
                builder.ArcTo(pieRadius, Px(0), false, false, end);
                builder.LineTo(pieCenter);
                builder.Close();
                return builder;
            }, color));
        }

        // draw a wave
        _defaultLines.Add((() =>
        {
            var builder = PathBuilder.Stroke(Px(1)).WithStyle(new StrokeOptions(LineWidth: 1, LineJoin: LineJoin.Bevel));
            builder.MoveTo(P(40, 420));
            for (int i = 1; i < 50; i++)
            {
                builder.LineTo(P(40f + (i * 10f), 420f + (MathF.Sin(i * 10f) * 40f)));
            }
            return builder;
        }, Green()));
    }

    private void Clear(Context<PaintingViewer> cx)
    {
        _lines.Clear();
        cx.Notify();
    }

    /// <summary>Fill the canvas with a deterministic scribble, for benchmarking.</summary>
    private void StressScribble(Context<PaintingViewer> cx)
    {
        _lines.Clear();
        uint state = 0x9E3779B9;
        float Random()
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state / (float)uint.MaxValue;
        }
        for (int n = 0; n < 30; n++)
        {
            float x = 40f + (Random() * 860f);
            float y = 80f + (Random() * 440f);
            float angle = Random() * MathF.Tau;
            var points = new List<Point<Pixels>>(121) { P(x, y) };
            for (int k = 0; k < 120; k++)
            {
                angle += (Random() - 0.5f) * 1.2f;
                x += MathF.Cos(angle) * 12f;
                y += MathF.Sin(angle) * 12f;
                if (x is < 40f or > 900f)
                {
                    angle = MathF.PI - angle;
                    x = Math.Clamp(x, 40f, 900f);
                }
                if (y is < 80f or > 520f)
                {
                    angle = -angle;
                    y = Math.Clamp(y, 80f, 520f);
                }
                points.Add(P(x, y));
            }
            _lines.Add(points);
        }
        cx.Notify();
    }

    /// <summary>Fill the canvas with a grid of strokes, for benchmarking.</summary>
    private void StressGrid(Context<PaintingViewer> cx)
    {
        _lines.Clear();
        for (int i = 0; i < 55; i++)
        {
            float y = 80f + (i * 8f);
            _lines.Add([P(40, y), P(900, y)]);
        }
        for (int i = 0; i < 108; i++)
        {
            float x = 40f + (i * 8f);
            _lines.Add([P(x, 80), P(x, 520)]);
        }
        cx.Notify();
    }

    private static Div Button(string text, Context<PaintingViewer> cx, Action<PaintingViewer, Context<PaintingViewer>> onClick) =>
        Div()
            .WithId(text)
            .Child(text)
            .Bg(Black())
            .TextColor(White())
            .Active(s => s.Opacity(0.8f))
            .Flex()
            .Px3()
            .Py1()
            .OnClick(cx.Listener<ClickEvent>((v, _, _, c) => onClick(v, c)));

    public IIntoElement Render(Window window, Context<PaintingViewer> cx)
    {
        var defaultLines = _defaultLines;
        var backgroundQuads = _backgroundQuads;
        List<Point<Pixels>>[] lines = [.. _lines.Select(l => new List<Point<Pixels>>(l))];
        bool dashed = Dashed;

        return Div()
            .Bg(White())
            .SizeFull()
            .P4()
            .Flex()
            .FlexCol()
            .Child(
                Div()
                    .Flex()
                    .Gap2()
                    .JustifyBetween()
                    .ItemsCenter()
                    .Child("Mouse down any point and drag to draw lines (Hold on shift key to draw straight lines)")
                    .Child(
                        Div()
                            .Flex()
                            .GapX2()
                            .Child(Button(dashed ? "Solid" : "Dashed", cx, (v, _) => v.Dashed = !dashed))
                            .Child(Button("Scribble", cx, (v, c) => v.StressScribble(c)))
                            .Child(Button("Grid", cx, (v, c) => v.StressGrid(c)))
                            .Child(Button("Clear", cx, (v, c) => v.Clear(c)))))
            .Child(
                Div()
                    .SizeFull()
                    .Child(
                        Canvas((_, w, _) =>
                        {
                            // First draw background quads
                            foreach ((Bounds<Pixels> bounds, Background color) in backgroundQuads)
                            {
                                w.PaintQuad(PaintQuad.Fill(bounds, color));
                            }
                            // Then draw the default paths on top
                            foreach ((Func<PathBuilder> build, Background color) in defaultLines)
                            {
                                using PathBuilder path = build();
                                w.PaintPath(path, color);
                            }
                            foreach (List<Point<Pixels>> points in lines)
                            {
                                if (points.Count < 2)
                                {
                                    continue;
                                }
                                using var builder = PathBuilder.Stroke(Px(1));
                                if (dashed)
                                {
                                    builder.DashArray(Px(4), Px(2));
                                }
                                for (int i = 0; i < points.Count; i++)
                                {
                                    if (i == 0)
                                    {
                                        builder.MoveTo(points[i]);
                                    }
                                    else
                                    {
                                        builder.LineTo(points[i]);
                                    }
                                }
                                w.PaintPath(builder, Black());
                            }
                        })
                        .SizeFull())
                    .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, ev, _, _) =>
                    {
                        v._painting = true;
                        v._start = ev.Position;
                        v._lines.Add([ev.Position]);
                    }))
                    .OnMouseMove(cx.Listener<MouseMoveEvent>((v, ev, _, c) =>
                    {
                        if (!v._painting)
                        {
                            return;
                        }
                        Point<Pixels> pos = ev.Position;
                        // When holding shift, draw a straight line
                        if (ev.Modifiers.Has(Modifiers.Shift))
                        {
                            Pixels dx = pos.X - v._start.X;
                            Pixels dy = pos.Y - v._start.Y;
                            pos = MathF.Abs(dx.Value) > MathF.Abs(dy.Value) ? pos with { Y = v._start.Y } : pos with { X = v._start.X };
                        }
                        if (v._lines.Count > 0)
                        {
                            v._lines[^1].Add(pos);
                        }
                        c.Notify();
                    }))
                    .OnMouseUp(MouseButton.Left, cx.Listener<MouseUpEvent>((v, _, _, _) => v._painting = false)));
    }

    public static Entity<PaintingViewer> Build(Window window, App cx) => cx.New(() => new PaintingViewer());

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(new WindowOptions { Focus = true }, Build);
        // TODO(port): Rust quits on cx.on_window_closed; the default QuitMode (LastWindowClosed off macOS) does the same here.
        cx.Activate(true);
    }
}
