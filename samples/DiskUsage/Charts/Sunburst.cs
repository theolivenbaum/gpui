namespace Gpui.Samples.DiskUsage;

/// <summary>One ring segment of the sunburst: a node's share of its parent's angle.</summary>
public readonly record struct SunburstSegment(FileNode Node, int Ring, float Start, float End, float Inner, float Outer, Hsla Color)
{
    public float Mid => (Start + End) / 2;
}

/// <summary>
/// The sunburst's geometry (a port of the reference's <c>rings</c> layout and hit test): the zoom root sits in the
/// center hole, its children on the first ring, and so on for <see cref="Rings"/> rings. Angles run clockwise from
/// 12 o'clock in [0, τ). Slivers too thin to see are left out, and so is everything below them.
/// </summary>
public sealed class SunburstLayout
{
    public const int Rings = 6;

    /// <summary>The smallest sweep (radians) drawn; ~0.2°.</summary>
    public const float MinSweep = 0.0035f;

    private readonly List<SunburstSegment> _segments = [];
    // Per ring, the range of _segments it occupies (segments are appended ring by ring, in angle order).
    private readonly (int Start, int End)[] _rings = new (int, int)[Rings];
    private readonly Dictionary<FileNode, int> _indexOf = new(ReferenceEqualityComparer.Instance);

    public IReadOnlyList<SunburstSegment> Segments => _segments;
    public Point<Pixels> Center { get; private set; }
    public float HoleRadius { get; private set; }
    public float Radius { get; private set; }
    public FileNode? Root { get; private set; }

    public void Build(FileNode root, Bounds<Pixels> bounds, ChartPalette palette)
    {
        Root = root;
        _segments.Clear();
        _indexOf.Clear();
        Center = bounds.Center;
        Radius = MathF.Max(0, (MathF.Min(bounds.Size.Width.Value, bounds.Size.Height.Value) / 2) - 8);
        HoleRadius = Radius * 0.22f;
        float width = (Radius - HoleRadius) / Rings;
        if (root.Size <= 0 || width <= 0)
        {
            Array.Clear(_rings);
            return;
        }

        // Breadth-first so each ring's segments are contiguous and sorted by angle, which the hit test relies on.
        List<(FileNode Node, float Start, float End, Hsla Branch)> level = [(root, 0, MathF.Tau, default)];
        List<(FileNode Node, float Start, float End, Hsla Branch)> next = [];
        for (int ring = 0; ring < Rings; ring++)
        {
            int first = _segments.Count;
            next.Clear();
            int branchIndex = 0;
            foreach ((FileNode parent, float start, float end, Hsla branch) in level)
            {
                if (parent.Size <= 0)
                {
                    continue;
                }
                float angle = start;
                double scale = (end - start) / (double)parent.Size;
                foreach (FileNode child in parent.Children)
                {
                    float sweep = (float)(child.Size * scale);
                    if (sweep < MinSweep)
                    {
                        // Children are sorted largest first: the rest are smaller still.
                        break;
                    }
                    Hsla childBranch = ring == 0 ? palette.Branches[branchIndex++ % palette.Branches.Length] : branch;
                    var segment = new SunburstSegment(
                        child, ring, angle, angle + sweep,
                        HoleRadius + (ring * width), HoleRadius + ((ring + 1) * width),
                        palette.Ring(childBranch, ring, child.Kind != NodeKind.Directory));
                    _indexOf[child] = _segments.Count;
                    _segments.Add(segment);
                    if (child.HasChildren)
                    {
                        next.Add((child, angle, angle + sweep, childBranch));
                    }
                    angle += sweep;
                }
            }
            _rings[ring] = (first, _segments.Count);
            (level, next) = (next, level);
        }
    }

    public int IndexOf(FileNode node) => _indexOf.TryGetValue(node, out int index) ? index : -1;

    /// <summary>Whether <paramref name="point"/> is in the center hole (which zooms out).</summary>
    public bool HitsCenter(Point<Pixels> point) => Distance(point) <= HoleRadius;

    /// <summary>The index of the segment under <paramref name="point"/>, or -1.</summary>
    public int HitTest(Point<Pixels> point)
    {
        float r = Distance(point);
        float width = (Radius - HoleRadius) / Rings;
        if (r < HoleRadius || r > Radius || width <= 0)
        {
            return -1;
        }
        int ring = Math.Min(Rings - 1, (int)((r - HoleRadius) / width));
        float angle = AngleOf(point);
        (int start, int end) = _rings[ring];
        // Binary search for the last segment starting at or before the angle.
        int lo = start, hi = end - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_segments[mid].Start <= angle)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return found >= 0 && angle < _segments[found].End ? found : -1;
    }

    /// <summary>The clockwise angle from 12 o'clock, in [0, τ).</summary>
    public float AngleOf(Point<Pixels> point)
    {
        float x = point.X.Value - Center.X.Value, y = point.Y.Value - Center.Y.Value;
        float angle = MathF.Atan2(x, -y);
        return angle < 0 ? angle + MathF.Tau : angle;
    }

    /// <summary>The point at <paramref name="angle"/> (clockwise from 12 o'clock) and <paramref name="radius"/>.</summary>
    public Point<Pixels> PointAt(float angle, float radius) =>
        new(Center.X + (MathF.Sin(angle) * radius), Center.Y - (MathF.Cos(angle) * radius));

    private float Distance(Point<Pixels> point)
    {
        float x = point.X.Value - Center.X.Value, y = point.Y.Value - Center.Y.Value;
        return MathF.Sqrt((x * x) + (y * y));
    }
}

/// <summary>
/// Paints a <see cref="SunburstLayout"/>. The ring paths are built once per (root, bounds, tree version, palette) and
/// replayed every frame; hover and selection only add overlays, so moving the mouse builds nothing.
/// </summary>
public sealed class SunburstChart : IDisposable
{
    private readonly List<PathBuilder> _paths = [];
    private (FileNode? Root, Bounds<Pixels> Bounds, int Version, ChartPalette? Palette) _key;
    private PathBuilder? _selectionOutline;
    private int _selectionIndex = -1;

    public SunburstLayout Layout { get; } = new();

    /// <summary>How many times the geometry was rebuilt (tests check that steady frames reuse it).</summary>
    public int BuildCount { get; private set; }

    /// <summary>How many times the selection outline was stroked (once per selection change).</summary>
    public int SelectionBuildCount { get; private set; }

    /// <summary>Rebuilds the geometry if the zoom root, bounds, tree or palette changed.</summary>
    public void Prepare(FileNode root, Bounds<Pixels> bounds, int version, ChartPalette palette)
    {
        if (ReferenceEquals(_key.Root, root) && _key.Bounds == bounds && _key.Version == version && ReferenceEquals(_key.Palette, palette))
        {
            return;
        }
        _key = (root, bounds, version, palette);
        BuildCount++;
        Layout.Build(root, bounds, palette);
        DisposePaths();
        foreach (SunburstSegment segment in Layout.Segments)
        {
            _paths.Add(SegmentPath(segment, 0));
        }
    }

    public void Paint(Window window, ChartPalette palette, int hovered, int selected, Hsla selectionColor)
    {
        IReadOnlyList<SunburstSegment> segments = Layout.Segments;
        for (int i = 0; i < _paths.Count; i++)
        {
            window.PaintPath(_paths[i], Background.Solid(segments[i].Color));
        }
        if (hovered >= 0 && hovered < _paths.Count)
        {
            window.PaintPath(_paths[hovered], Background.Solid(palette.Hover));
        }
        if (selected >= 0 && selected < _paths.Count)
        {
            if (selected != _selectionIndex || _selectionOutline is null)
            {
                _selectionOutline?.Dispose();
                _selectionOutline = SelectionOutline(segments[selected]);
                SelectionBuildCount++;
                _selectionIndex = selected;
            }
            window.PaintPath(_selectionOutline, Background.Solid(selectionColor));
        }
    }

    /// <summary>The segment's outline polygon, inset to leave a hairline gap between neighbours.</summary>
    private PathBuilder SegmentPath(SunburstSegment s, float grow)
    {
        var builder = PathBuilder.Fill();
        AddRing(builder, s, grow);
        return builder;
    }

    /// <summary>
    /// The selection outline: a 2 px stroke with round joins along the segment's edge, 1 px out (so it covers the gap
    /// and doesn't eat into the segment). Tessellated once into a fill path, since <c>window.PaintPath</c> would
    /// re-outline a stroke builder every frame.
    /// </summary>
    private PathBuilder SelectionOutline(SunburstSegment s)
    {
        using PathBuilder stroke = PathBuilder.Stroke(Units.Px(2)).WithStyle(new StrokeOptions(2, LineJoin.Round));
        AddRing(stroke, s, 1);
        return stroke.StrokeOutline();
    }

    private void AddRing(PathBuilder builder, SunburstSegment s, float grow)
    {
        float inner = s.Inner + 0.75f - grow, outer = s.Outer - 0.75f + grow;
        float sweep = s.End - s.Start;
        // A ~1 px gap at the outer edge, never more than a fifth of a thin sliver.
        float gap = MathF.Min(0.75f / outer, sweep * 0.2f) - (grow / outer);
        float start = s.Start + gap, end = s.End - gap;
        if (s.Ring == 0 && sweep >= MathF.Tau - 0.0001f && grow == 0)
        {
            start = s.Start;
            end = s.End;
        }
        int steps = Math.Max(2, (int)MathF.Ceiling((end - start) * outer / 4));
        for (int i = 0; i <= steps; i++)
        {
            Point<Pixels> p = Layout.PointAt(start + ((end - start) * i / steps), outer);
            if (i == 0)
            {
                builder.MoveTo(p);
            }
            else
            {
                builder.LineTo(p);
            }
        }
        for (int i = steps; i >= 0; i--)
        {
            builder.LineTo(Layout.PointAt(start + ((end - start) * i / steps), MathF.Max(0, inner)));
        }
        builder.Close();
    }

    private void DisposePaths()
    {
        foreach (PathBuilder path in _paths)
        {
            path.Dispose();
        }
        _paths.Clear();
        _selectionOutline?.Dispose();
        _selectionOutline = null;
        _selectionIndex = -1;
    }

    public void Dispose() => DisposePaths();
}
