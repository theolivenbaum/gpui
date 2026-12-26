using System.Numerics;

namespace Gpui.Svg;

/// <summary>Markers and <c>paint-order</c>: usvg 0.51's marker.rs and the paint order of converter.rs.</summary>
internal sealed partial class SvgRenderer
{
    /// <summary>The shape whose markers are being drawn, for <c>context-fill</c>/<c>context-stroke</c>.</summary>
    private MarkerContext? _markerContext;

    private sealed record MarkerContext(RenderState State, (Vector2 Min, Vector2 Max)? Bounds, SvgTransform Ctm);

    private enum PaintStep : byte
    {
        Fill,
        Stroke,
        Markers,
    }

    private enum MarkerKind : byte
    {
        Start,
        Middle,
        End,
    }

    private enum SegmentKind : byte
    {
        MoveTo,
        LineTo,
        CubicTo,
        Close,
    }

    /// <summary>A path segment as usvg's marker code sees it (quadratics raised to cubics).</summary>
    private readonly record struct Segment(SegmentKind Kind, Vector2 P1 = default, Vector2 P2 = default, Vector2 P = default);

    /// <summary>svgtypes' <c>PaintOrder</c>: the listed steps first, the others in their default order; invalid values are the default.</summary>
    private static PaintStep[] ParsePaintOrder(string? text)
    {
        PaintStep[] order = [PaintStep.Fill, PaintStep.Stroke, PaintStep.Markers];
        if (text is null)
        {
            return order;
        }
        string[] tokens = text.Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 3)
        {
            return [PaintStep.Fill, PaintStep.Stroke, PaintStep.Markers];
        }
        int count = 0;
        foreach (string token in tokens)
        {
            PaintStep step;
            switch (token)
            {
                case "fill":
                    step = PaintStep.Fill;
                    break;
                case "stroke":
                    step = PaintStep.Stroke;
                    break;
                case "markers":
                    step = PaintStep.Markers;
                    break;
                default:
                    return [PaintStep.Fill, PaintStep.Stroke, PaintStep.Markers];
            }
            int index = Array.IndexOf(order, step, count);
            if (index < 0)
            {
                return [PaintStep.Fill, PaintStep.Stroke, PaintStep.Markers];
            }
            // Rotate order[count..=index] right by one.
            for (int i = index; i > count; i--)
            {
                order[i] = order[i - 1];
            }
            order[count] = step;
            count++;
        }
        return order;
    }

    /// <summary>Paints a shape's fill, stroke and markers in its <c>paint-order</c>.</summary>
    private void PaintShapeInOrder(SvgNode node, SvgPath path, SvgTransform ctm, RenderState state, Layer target)
    {
        PaintStep[] order = ParsePaintOrder(node.FindProp("paint-order"));
        bool hasMarkers = HasMarkers(node);
        foreach (PaintStep step in order)
        {
            switch (step)
            {
                case PaintStep.Fill:
                    PaintFill(path, ctm, state, target);
                    break;
                case PaintStep.Stroke:
                    PaintStroke(path, ctm, state, target);
                    break;
                case PaintStep.Markers:
                    if (hasMarkers)
                    {
                        RenderMarkers(node, path, ctm, state, target);
                    }
                    break;
            }
        }
    }

    private bool HasMarkers(SvgNode node) =>
        Reference(node.FindProp("marker-start"), "marker") is not null
        || Reference(node.FindProp("marker-mid"), "marker") is not null
        || Reference(node.FindProp("marker-end"), "marker") is not null;

    private void RenderMarkers(SvgNode node, SvgPath path, SvgTransform ctm, RenderState state, Layer target)
    {
        List<Segment> segments = Segments(path);
        if (segments.Count == 0)
        {
            return;
        }
        MarkerContext? saved = _markerContext;
        _markerContext = new MarkerContext(state, path.Bounds(), ctm);
        try
        {
            (string Prop, MarkerKind Kind)[] list = [("marker-start", MarkerKind.Start), ("marker-mid", MarkerKind.Middle), ("marker-end", MarkerKind.End)];
            foreach ((string prop, MarkerKind kind) in list)
            {
                if (Reference(node.FindProp(prop), "marker") is { } marker)
                {
                    RenderMarker(segments, marker, kind, ctm, state, target);
                }
            }
        }
        finally
        {
            _markerContext = saved;
        }
    }

    private void RenderMarker(List<Segment> segments, SvgNode marker, MarkerKind kind, SvgTransform ctm, RenderState pathState, Layer target)
    {
        float strokeScale = marker.Attr("markerUnits") == "userSpaceOnUse" ? 1 : pathState.StrokeWidth;
        if (!(strokeScale > 0))
        {
            return;
        }
        float rx = Lengths.Parse(marker.Attr("refX"), _viewport.W, 0), ry = Lengths.Parse(marker.Attr("refY"), _viewport.H, 0);
        float rw = Lengths.Parse(marker.Attr("markerWidth"), _viewport.W, 3), rh = Lengths.Parse(marker.Attr("markerHeight"), _viewport.H, 3);
        if (!(rw > 0 && rh > 0))
        {
            return;
        }
        SvgTransform viewBoxTs = SvgDocument.ParseViewBox(marker.Attr("viewBox")) is { } vb
            ? ViewBoxTransform(vb, rw, rh, marker.Attr("preserveAspectRatio"))
            : SvgTransform.Identity;
        // `overflow` is `hidden` by default, which clips to the marker's viewport.
        string? overflow = marker.Prop("overflow");
        (Vector2 Min, Vector2 Size)? clip = null;
        if (overflow is null or "hidden" or "scroll")
        {
            if (!viewBoxTs.IsInvertible || TransformRect(new Filters.FilterRect(0, 0, rw, rh), viewBoxTs.Invert()) is not { } c)
            {
                return;
            }
            clip = (new Vector2(c.X, c.Y), new Vector2(c.Width, c.Height));
        }
        string? orient = marker.Attr("orient");
        bool auto = orient is "auto" or "auto-start-reverse";
        float fixedAngle = auto ? 0 : ParseAngle(orient);
        float[] angles = auto ? VertexAngles(segments) : [];
        if (!_active.Add(marker))
        {
            return; // A marker drawn within itself.
        }
        try
        {
            RenderState markerState = StateOf(marker);
            float vsx = MathF.Sqrt((viewBoxTs.A * viewBoxTs.A) + (viewBoxTs.C * viewBoxTs.C));
            float vsy = MathF.Sqrt((viewBoxTs.B * viewBoxTs.B) + (viewBoxTs.D * viewBoxTs.D));
            void Draw(Vector2 p, int index)
            {
                float angle = orient == "auto-start-reverse" && index == 0 ? (angles[index] + 180) % 360 : auto ? angles[index] : fixedAngle;
                SvgTransform ts = SvgTransform.Translate(p.X, p.Y);
                if (MathF.Abs(angle) > 4 * float.Epsilon)
                {
                    ts = ts.Then(SvgTransform.Rotate(angle));
                }
                ts = ts.Then(SvgTransform.Scale(vsx * strokeScale, vsy * strokeScale)).Then(SvgTransform.Translate(-rx, -ry));
                SvgTransform t = ctm.Then(ts);
                using var layer = new Layer(_width, _height, target.Channels);
                foreach (SvgNode child in marker.Children)
                {
                    RenderNode(child, t, markerState, layer, 0);
                }
                if (clip is { } c)
                {
                    ClipToRect(layer, t, c.Min, c.Size);
                }
                CompositeLayer(layer, target, 1);
            }
            DrawMarkers(segments, kind, Draw);
        }
        finally
        {
            _active.Remove(marker);
        }
    }

    /// <summary>An angle in degrees (svgtypes' <c>Angle</c>: deg, grad, rad, turn or a plain number); 0 when invalid.</summary>
    private static float ParseAngle(string? text)
    {
        if (text is null)
        {
            return 0;
        }
        var s = new Scanner(text.Trim());
        if (!s.TryNumber(out float n))
        {
            return 0;
        }
        string unit = s.Slice(s.Position, text.Trim().Length);
        return unit switch
        {
            "" or "deg" => n,
            "grad" => n * 180 / 200,
            "rad" => n * 180 / MathF.PI,
            "turn" => n * 360,
            _ => 0,
        };
    }

    private static List<Segment> Segments(SvgPath path)
    {
        var segments = new List<Segment>(path.Verbs.Count);
        int pi = 0;
        Vector2 prev = default, prevMove = default;
        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    prev = prevMove = path.Points[pi++];
                    segments.Add(new Segment(SegmentKind.MoveTo, P: prev));
                    break;
                case PathVerb.LineTo:
                    prev = path.Points[pi++];
                    segments.Add(new Segment(SegmentKind.LineTo, P: prev));
                    break;
                case PathVerb.QuadTo:
                {
                    Vector2 c = path.Points[pi++], p = path.Points[pi++];
                    static float Calc(float n1, float n2) => (n1 + (n2 * 2)) / 3;
                    segments.Add(new Segment(SegmentKind.CubicTo, new Vector2(Calc(prev.X, c.X), Calc(prev.Y, c.Y)), new Vector2(Calc(p.X, c.X), Calc(p.Y, c.Y)), p));
                    prev = p;
                    break;
                }
                case PathVerb.CubicTo:
                {
                    Vector2 c1 = path.Points[pi++], c2 = path.Points[pi++], p = path.Points[pi++];
                    segments.Add(new Segment(SegmentKind.CubicTo, c1, c2, p));
                    prev = p;
                    break;
                }
                case PathVerb.Close:
                    segments.Add(new Segment(SegmentKind.Close));
                    prev = prevMove;
                    break;
            }
        }
        return segments;
    }

    private static void DrawMarkers(List<Segment> path, MarkerKind kind, Action<Vector2, int> draw)
    {
        switch (kind)
        {
            case MarkerKind.Start:
                if (path[0].Kind == SegmentKind.MoveTo)
                {
                    draw(path[0].P, 0);
                }
                break;
            case MarkerKind.Middle:
                for (int i = 1; i < path.Count - 1; i++)
                {
                    if (path[i].Kind != SegmentKind.Close)
                    {
                        draw(path[i].P, i);
                    }
                }
                break;
            case MarkerKind.End:
            {
                int index = path.Count - 1;
                switch (path[index].Kind)
                {
                    case SegmentKind.LineTo or SegmentKind.CubicTo:
                        draw(path[index].P, index);
                        break;
                    case SegmentKind.Close:
                        draw(SubpathStart(path, index), index);
                        break;
                    case SegmentKind.MoveTo:
                        break;
                }
                break;
            }
        }
    }

    private static bool SamePoint(Vector2 a, Vector2 b) => ApproxEqUlps(a.X, b.X) && ApproxEqUlps(a.Y, b.Y);

    /// <summary>float-cmp's <c>approx_eq_ulps(&amp;b, 4)</c>.</summary>
    private static bool ApproxEqUlps(float a, float b)
    {
        if (a == b)
        {
            return true;
        }
        int ia = BitConverter.SingleToInt32Bits(a), ib = BitConverter.SingleToInt32Bits(b);
        if ((ia < 0) != (ib < 0))
        {
            return false;
        }
        return Math.Abs((long)ia - ib) <= 4;
    }

    private static Vector2 SubpathStart(List<Segment> segments, int index)
    {
        for (int i = index - 1; i >= 0; i--)
        {
            if (segments[i].Kind == SegmentKind.MoveTo)
            {
                return segments[i].P;
            }
        }
        return Vector2.Zero;
    }

    private static Vector2 PrevVertex(List<Segment> segments, int index) => segments[index - 1].Kind switch
    {
        SegmentKind.MoveTo or SegmentKind.LineTo or SegmentKind.CubicTo => segments[index - 1].P,
        SegmentKind.Close => SubpathStart(segments, index),
    };

    private static (Vector2 From, Vector2 To)? StartTangent(List<Segment> path, int index)
    {
        Segment s = path[index];
        Vector2[] towards;
        switch (s.Kind)
        {
            case SegmentKind.MoveTo:
                return null;
            case SegmentKind.LineTo:
                towards = [s.P, s.P, s.P];
                break;
            case SegmentKind.CubicTo:
                towards = [s.P1, s.P2, s.P];
                break;
            case SegmentKind.Close:
            {
                Vector2 start = SubpathStart(path, index);
                towards = [start, start, start];
                break;
            }
            default:
                return null;
        }
        Vector2 from = PrevVertex(path, index);
        foreach (Vector2 p in towards)
        {
            if (!SamePoint(from, p))
            {
                return (from, p);
            }
        }
        return null;
    }

    private static (Vector2 From, Vector2 To)? EndTangent(List<Segment> path, int index)
    {
        Segment s = path[index];
        Vector2 to;
        Vector2[] from;
        switch (s.Kind)
        {
            case SegmentKind.MoveTo:
                return null;
            case SegmentKind.LineTo:
            {
                Vector2 prev = PrevVertex(path, index);
                (to, from) = (s.P, [prev, prev, prev]);
                break;
            }
            case SegmentKind.CubicTo:
                (to, from) = (s.P, [s.P2, s.P1, PrevVertex(path, index)]);
                break;
            case SegmentKind.Close:
            {
                Vector2 prev = PrevVertex(path, index);
                (to, from) = (SubpathStart(path, index), [prev, prev, prev]);
                break;
            }
            default:
                return null;
        }
        foreach (Vector2 p in from)
        {
            if (!SamePoint(p, to))
            {
                return (p, to);
            }
        }
        return null;
    }

    private static float[] VertexAngles(List<Segment> path)
    {
        int n = path.Count;
        var precedingEnd = new (Vector2, Vector2)?[n];
        (Vector2, Vector2)? last = null;
        for (int i = 0; i < n; i++)
        {
            if (path[i].Kind == SegmentKind.MoveTo)
            {
                last = null;
                continue;
            }
            precedingEnd[i] = last;
            last = EndTangent(path, i) ?? last;
        }
        var followingStart = new (Vector2, Vector2)?[n];
        (Vector2, Vector2)? next = null;
        for (int i = n - 1; i >= 0; i--)
        {
            if (path[i].Kind == SegmentKind.MoveTo)
            {
                next = null;
                continue;
            }
            followingStart[i] = next;
            next = StartTangent(path, i) ?? next;
        }
        (Vector2, Vector2)? StartDirection(int i) => StartTangent(path, i) ?? precedingEnd[i] ?? followingStart[i];
        (Vector2, Vector2)? EndDirection(int i) => EndTangent(path, i) ?? followingStart[i] ?? precedingEnd[i];
        float[] angles = new float[n];
        int start = 0;
        while (start < n)
        {
            int end = n;
            for (int i = start + 1; i < n; i++)
            {
                if (path[i].Kind == SegmentKind.MoveTo)
                {
                    end = i;
                    break;
                }
            }
            bool closed = path[end - 1].Kind == SegmentKind.Close;
            for (int i = start; i < end; i++)
            {
                int? preceding, following;
                if (closed && path[i].Kind is SegmentKind.MoveTo or SegmentKind.Close)
                {
                    (preceding, following) = (end - 1, start + 1);
                }
                else
                {
                    (preceding, following) = (i > start ? i : null, i + 1 < end ? i + 1 : null);
                }
                (Vector2, Vector2)? incoming = preceding is { } pi ? EndDirection(pi) : null;
                (Vector2, Vector2)? outgoing = following is { } fi && fi < n ? StartDirection(fi) : null;
                angles[i] = (incoming, outgoing) switch
                {
                    ({ } a, { } b) => CalcAngle(a, b),
                    ({ } d, null) => CalcAngle(d, d),
                    (null, { } d) => CalcAngle(d, d),
                    (null, null) => 0,
                };
            }
            start = end;
        }
        return angles;
    }

    private static float CalcAngle((Vector2 A, Vector2 B) incoming, (Vector2 C, Vector2 D) outgoing)
    {
        static float Normalize(float rad)
        {
            float v = rad % (MathF.PI * 2);
            return v < 0 ? v + (MathF.PI * 2) : v;
        }
        static float VectorAngle(float vx, float vy)
        {
            float rad = MathF.Atan2(vy, vx);
            return float.IsNaN(rad) ? 0 : Normalize(rad);
        }
        float inA = VectorAngle(incoming.B.X - incoming.A.X, incoming.B.Y - incoming.A.Y);
        float outA = VectorAngle(outgoing.D.X - outgoing.C.X, outgoing.D.Y - outgoing.C.Y);
        float d = (outA - inA) * 0.5f;
        float angle = inA + d;
        if (MathF.PI / 2 < MathF.Abs(d))
        {
            angle -= MathF.PI;
        }
        return Normalize(angle) * (180 / MathF.PI);
    }
}
