namespace Gpui.Samples.DiskUsage;

/// <summary>
/// One treemap cell. Cells are stored depth-first: a directory's descendants follow it, up to <see cref="SubtreeEnd"/>.
/// Leaves (files, and folders too small to subdivide) are what gets painted.
/// </summary>
public readonly record struct TreemapCell(FileNode Node, float X, float Y, float W, float H, int Depth, int SubtreeEnd, bool IsLeaf, int ColorIndex)
{
    public bool Contains(Point<Pixels> p) => p.X.Value >= X && p.X.Value < X + W && p.Y.Value >= Y && p.Y.Value < Y + H;

    public Bounds<Pixels> Bounds => new(new Point<Pixels>(Units.Px(X), Units.Px(Y)), new Size<Pixels>(Units.Px(W), Units.Px(H)));
}

/// <summary>
/// A squarified treemap (Bruls, Huizing and van Wijk) of every file below the zoom root, as WinDirStat draws it:
/// each file is a rectangle whose area is its size, colored by its extension. Folders nest their contents with a small
/// inset near the top so the hierarchy reads, and stop subdividing when their cell gets too small to show more.
/// </summary>
public sealed class TreemapLayout
{
    /// <summary>Folders smaller than this (either side, px) are drawn as one cell.</summary>
    public const float MinSubdivide = 6;

    private readonly List<TreemapCell> _cells = [];
    private readonly Dictionary<FileNode, int> _indexOf = new(ReferenceEqualityComparer.Instance);
    private readonly List<FileNode> _row = [];
    private ExtensionStats _extensions = ExtensionStats.Empty;

    public IReadOnlyList<TreemapCell> Cells => _cells;
    public FileNode? Root { get; private set; }

    public void Build(FileNode root, Bounds<Pixels> bounds, ExtensionStats extensions)
    {
        Root = root;
        _extensions = extensions;
        _cells.Clear();
        _indexOf.Clear();
        if (root.Size <= 0 || bounds.Size.Width.Value < 1 || bounds.Size.Height.Value < 1)
        {
            return;
        }
        Add(root, bounds.Origin.X.Value, bounds.Origin.Y.Value, bounds.Size.Width.Value, bounds.Size.Height.Value, 0);
    }

    public int IndexOf(FileNode node) => _indexOf.TryGetValue(node, out int index) ? index : -1;

    /// <summary>The deepest cell under <paramref name="point"/>, or -1. Walks down the tree, skipping sibling subtrees.</summary>
    public int HitTest(Point<Pixels> point)
    {
        int found = -1, i = 0;
        while (i < _cells.Count)
        {
            TreemapCell cell = _cells[i];
            if (cell.Contains(point))
            {
                found = i;
                i++;
            }
            else
            {
                i = cell.SubtreeEnd;
            }
            if (found >= 0 && i >= _cells[found].SubtreeEnd)
            {
                break;
            }
        }
        return found;
    }

    private void Add(FileNode node, float x, float y, float w, float h, int depth)
    {
        int index = _cells.Count;
        bool subdivide = node.HasChildren && w >= MinSubdivide && h >= MinSubdivide;
        _indexOf[node] = index;
        _cells.Add(new TreemapCell(node, x, y, w, h, depth, index + 1, !subdivide, ColorOf(node)));
        if (subdivide)
        {
            // Top-level folders get a 1 px inset so their outlines read; deeper ones pack tightly, like WinDirStat.
            float inset = depth < 2 && w > 24 && h > 24 ? 1.5f : 0;
            Squarify(node, x + inset, y + inset, w - (2 * inset), h - (2 * inset), depth + 1);
        }
        _cells[index] = _cells[index] with { SubtreeEnd = _cells.Count };
    }

    private void Squarify(FileNode parent, float x, float y, float w, float h, int depth)
    {
        IReadOnlyList<FileNode> children = parent.Children;
        double total = 0;
        foreach (FileNode child in children)
        {
            total += Math.Max(0, child.Size);
        }
        if (total <= 0 || w <= 0 || h <= 0)
        {
            return;
        }
        double scale = w * (double)h / total;
        int i = 0;
        while (i < children.Count && children[i].Size > 0)
        {
            // Grow the row while it makes the worst aspect ratio better (children are sorted largest first).
            double side = Math.Min(w, h);
            _row.Clear();
            double rowArea = 0, worst = double.MaxValue;
            while (i < children.Count && children[i].Size > 0)
            {
                double area = children[i].Size * scale;
                double candidate = Worst(rowArea + area, _row.Count == 0 ? area : children[i - _row.Count].Size * scale, area, side);
                if (_row.Count > 0 && candidate > worst)
                {
                    break;
                }
                worst = candidate;
                rowArea += area;
                _row.Add(children[i]);
                i++;
            }
            // Lay the row along the shorter side.
            FileNode[] row = [.. _row];
            if (w >= h)
            {
                float rowWidth = (float)(rowArea / h);
                float cy = y;
                for (int r = 0; r < row.Length; r++)
                {
                    float ch = r == row.Length - 1 ? y + h - cy : (float)(row[r].Size * scale / rowWidth);
                    Add(row[r], x, cy, rowWidth, ch, depth);
                    cy += ch;
                }
                x += rowWidth;
                w -= rowWidth;
            }
            else
            {
                float rowHeight = (float)(rowArea / w);
                float cx = x;
                for (int r = 0; r < row.Length; r++)
                {
                    float cw = r == row.Length - 1 ? x + w - cx : (float)(row[r].Size * scale / rowHeight);
                    Add(row[r], cx, y, cw, rowHeight, depth);
                    cx += cw;
                }
                y += rowHeight;
                h -= rowHeight;
            }
            if (w < 0.5f || h < 0.5f)
            {
                break;
            }
        }
    }

    /// <summary>The worst aspect ratio of a row with total area <paramref name="sum"/>, largest and smallest areas, along <paramref name="side"/>.</summary>
    private static double Worst(double sum, double largest, double smallest, double side)
    {
        double s2 = sum * sum, w2 = side * side;
        return Math.Max(w2 * largest / s2, s2 / (w2 * smallest));
    }

    /// <summary>The file's extension slot; a folder drawn as one cell takes the color of its largest file.</summary>
    private int ColorOf(FileNode node)
    {
        FileNode n = node;
        while (n.Kind == NodeKind.Directory && n.HasChildren)
        {
            n = n.Children[0];
        }
        return n.Kind == NodeKind.File ? _extensions.ColorIndex(n.Extension) : -1;
    }
}

/// <summary>
/// Paints a <see cref="TreemapLayout"/> with cushion-like shading: every leaf is a soft diagonal gradient, lighter at its
/// top-left, separated from its neighbours by a hairline of background. Fills are computed once per layout.
/// </summary>
public sealed class TreemapChart
{
    private readonly List<(Bounds<Pixels> Bounds, Background Fill)> _quads = [];
    private (FileNode? Root, Bounds<Pixels> Bounds, int Version, ChartPalette? Palette, ExtensionStats? Extensions) _key;

    public TreemapLayout Layout { get; } = new();

    public int BuildCount { get; private set; }

    public void Prepare(FileNode root, Bounds<Pixels> bounds, int version, ChartPalette palette, ExtensionStats extensions)
    {
        if (ReferenceEquals(_key.Root, root) && _key.Bounds == bounds && _key.Version == version
            && ReferenceEquals(_key.Palette, palette) && ReferenceEquals(_key.Extensions, extensions))
        {
            return;
        }
        _key = (root, bounds, version, palette, extensions);
        BuildCount++;
        Layout.Build(root, bounds, extensions);
        _quads.Clear();
        Hsla light = Hsla.White, dark = Hsla.Black;
        foreach (TreemapCell cell in Layout.Cells)
        {
            if (!cell.IsLeaf || cell.W < 0.75f || cell.H < 0.75f)
            {
                continue;
            }
            Hsla color = palette.Extension(cell.ColorIndex);
            // The cushion: a gentle highlight at the top-left falling to a gentle shade at the bottom-right.
            Hsla top = ChartPalette.Mix(color, light, palette.IsDark ? 0.12f : 0.22f);
            Hsla bottom = ChartPalette.Mix(color, dark, palette.IsDark ? 0.28f : 0.16f);
            float gap = cell.W > 3 && cell.H > 3 ? 0.5f : 0;
            var quad = new Bounds<Pixels>(
                new Point<Pixels>(Units.Px(cell.X + gap), Units.Px(cell.Y + gap)),
                new Size<Pixels>(Units.Px(cell.W - (2 * gap)), Units.Px(cell.H - (2 * gap))));
            _quads.Add((quad, Background.LinearGradient(135, new LinearColorStop(top, 0), new LinearColorStop(bottom, 1))));
        }
    }

    public void Paint(Window window, ChartPalette palette, int hovered, int selected, Hsla selectionColor)
    {
        foreach ((Bounds<Pixels> bounds, Background fill) in _quads)
        {
            window.PaintQuad(PaintQuad.Fill(bounds, fill));
        }
        IReadOnlyList<TreemapCell> cells = Layout.Cells;
        if (hovered >= 0 && hovered < cells.Count)
        {
            window.PaintQuad(PaintQuad.Fill(cells[hovered].Bounds, Background.Solid(palette.Hover)));
        }
        if (selected >= 0 && selected < cells.Count)
        {
            Bounds<Pixels> b = cells[selected].Bounds;
            window.PaintQuad(PaintQuad.Outline(b, selectionColor) with { BorderWidths = Edges<Pixels>.All(Units.Px(2)) });
        }
    }
}
