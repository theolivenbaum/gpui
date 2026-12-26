namespace Gpui.Samples.DiskUsage.Tests;

public class ChartTests
{
    private static readonly Bounds<Pixels> s_bounds = new(new Point<Pixels>(Px(450), Px(46)), new Size<Pixels>(Px(450), Px(600)));

    private static FileNode Demo(out ExtensionStats extensions, out TempTree tree)
    {
        tree = new TempTree();
        DemoTree.Create(tree.Root, DateTime.UtcNow);
        ScanResult result = Scanner.Scan(tree.Root, new ScanProgress(), TestContext.Current.CancellationToken);
        extensions = result.Extensions;
        return result.Root;
    }

    [Fact]
    public void SunburstSegmentsHitThemselvesAndTheCenterIsEmpty()
    {
        FileNode root = Demo(out _, out TempTree tree);
        using (tree)
        {
            var layout = new SunburstLayout();
            layout.Build(root, s_bounds, ChartPalette.Light);
            Assert.NotEmpty(layout.Segments);
            Assert.Equal(-1, layout.HitTest(s_bounds.Center));
            Assert.True(layout.HitsCenter(s_bounds.Center));
            for (int i = 0; i < layout.Segments.Count; i++)
            {
                SunburstSegment s = layout.Segments[i];
                Point<Pixels> mid = layout.PointAt(s.Mid, (s.Inner + s.Outer) / 2);
                Assert.Equal(i, layout.HitTest(mid));
                Assert.Equal(i, layout.IndexOf(s.Node));
                Assert.True(s.End - s.Start >= SunburstLayout.MinSweep);
            }
            // The first ring covers the whole circle in proportion to the children, largest first, from 12 o'clock.
            SunburstSegment first = layout.Segments[0];
            Assert.Same(root.Children[0], first.Node);
            Assert.Equal(0, first.Start);
            Assert.Equal(MathF.Tau * root.Children[0].Size / root.Size, first.End - first.Start, 3);
            Assert.Equal(-1, layout.HitTest(new Point<Pixels>(s_bounds.Left + 1, s_bounds.Top + 1)));
            // Rings stay inside the bounds.
            Assert.True(layout.Radius <= 225);
        }
    }

    [Fact]
    public void SunburstOfAnEmptyFolderHasNoGeometry()
    {
        using var tree = new TempTree();
        tree.Dir("a/b");
        FileNode root = Scanner.Scan(tree.Root, new ScanProgress(), TestContext.Current.CancellationToken).Root;
        var layout = new SunburstLayout();
        layout.Build(root, s_bounds, ChartPalette.Dark);
        Assert.Empty(layout.Segments);
        Assert.Equal(-1, layout.HitTest(layout.PointAt(1, layout.Radius * 0.6f)));
    }

    [Fact]
    public void TreemapCellsTileTheirParentsInProportion()
    {
        FileNode root = Demo(out ExtensionStats extensions, out TempTree tree);
        using (tree)
        {
            var layout = new TreemapLayout();
            layout.Build(root, s_bounds, extensions);
            IReadOnlyList<TreemapCell> cells = layout.Cells;
            Assert.Same(root, cells[0].Node);
            Assert.Equal(cells.Count, cells[0].SubtreeEnd);

            // Children of the root fill it (minus the 1.5 px inset) with areas proportional to their sizes.
            float innerArea = (450 - 3) * (600 - 3);
            // (Slivers thinner than half a pixel are left out.)
            foreach (FileNode child in root.Children.Where(c => innerArea * c.Size / root.Size > 50))
            {
                TreemapCell cell = cells[layout.IndexOf(child)];
                Assert.Equal(innerArea * child.Size / root.Size, cell.W * cell.H, innerArea * 0.002f);
                Assert.True(cell.X >= 450 && cell.Y >= 46 && cell.X + cell.W <= 900.01f && cell.Y + cell.H <= 646.01f);
            }

            // The hit test finds the deepest cell, the same one a brute-force search finds.
            for (float y = 50; y < 646; y += 13)
            {
                for (float x = 452; x < 900; x += 11)
                {
                    var p = new Point<Pixels>(Px(x), Px(y));
                    int expected = -1;
                    for (int i = 0; i < cells.Count; i++)
                    {
                        if (cells[i].Contains(p) && (expected < 0 || cells[i].Depth > cells[expected].Depth))
                        {
                            expected = i;
                        }
                    }
                    Assert.True(expected == layout.HitTest(p), $"{x},{y}: expected {expected} {(expected >= 0 ? cells[expected] : default)}, got {layout.HitTest(p)}");
                }
            }
            Assert.Equal(-1, layout.HitTest(new Point<Pixels>(Px(10), Px(10))));
            // Files take their extension's color; the biggest file type is slot 0.
            TreemapCell vm = cells.First(c => c.Node.Extension == ".qcow2");
            Assert.Equal(0, vm.ColorIndex);
            Assert.True(vm.IsLeaf);
        }
    }

    private sealed class ChartHost(Action<Window> paint) : IRender<ChartHost>
    {
        public IIntoElement Render(Window window, Context<ChartHost> cx) => Elements.Div().SizeFull().Child(Elements.Canvas((_, w, _) => paint(w)).SizeFull());
    }

    [Fact]
    public void TheSelectionOutlineIsAStrokeBuiltOnceAndPaintedWithoutAllocating()
    {
        FileNode root = Demo(out _, out TempTree tree);
        using (tree)
        {
            using var sunburst = new SunburstChart();
            sunburst.Prepare(root, s_bounds, 0, ChartPalette.Light);
            int selected = sunburst.Layout.IndexOf(root.Children[0]);
            Assert.True(selected >= 0);
            int frame = 0;
            long allocated = 0;
            var cx = new TestAppContext(0);
            TestWindowHandle<ChartHost> window = cx.OpenWindow((_, app) => app.New(() => new ChartHost(w =>
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                sunburst.Paint(w, ChartPalette.Light, -1, selected, Hsla.Black);
                if (frame++ >= 2)
                {
                    allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                }
            })), new Size<Pixels>(Px(1000), Px(700)));
            cx.RunUntilParked();
            window.DrawIfDirty();
            // One path per segment plus the outline.
            Assert.Equal(sunburst.Layout.Segments.Count + 1, window.Scene.Paths.Count);
            for (int i = 0; i < 6; i++)
            {
                window.Refresh();
                window.DrawIfDirty();
            }
            Assert.True(frame >= 7, $"{frame} frames");
            Assert.Equal(0, allocated);
            Assert.Equal(1, sunburst.SelectionBuildCount);
        }
    }

    [Fact]
    public void ChartsReuseGeometryUntilTheViewChanges()
    {
        FileNode root = Demo(out ExtensionStats extensions, out TempTree tree);
        using (tree)
        {
            using var sunburst = new SunburstChart();
            var treemap = new TreemapChart();
            sunburst.Prepare(root, s_bounds, 0, ChartPalette.Light);
            treemap.Prepare(root, s_bounds, 0, ChartPalette.Light, extensions);
            Point<Pixels> probe = sunburst.Layout.PointAt(1f, sunburst.Layout.Radius * 0.5f);

            // Steady frames: no rebuild, and preparing plus hit testing allocates nothing once warm.
            long before = 0;
            for (int i = 0; i < 101; i++)
            {
                if (i == 1)
                {
                    before = GC.GetAllocatedBytesForCurrentThread();
                }
                sunburst.Prepare(root, s_bounds, 0, ChartPalette.Light);
                treemap.Prepare(root, s_bounds, 0, ChartPalette.Light, extensions);
                _ = sunburst.Layout.HitTest(probe);
                _ = treemap.Layout.HitTest(probe);
                _ = sunburst.Layout.IndexOf(root.Children[0]);
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal(1, sunburst.BuildCount);
            Assert.Equal(1, treemap.BuildCount);

            // Resizing, zooming, a changed tree or a theme change rebuild.
            Bounds<Pixels> resized = s_bounds with { Size = new Size<Pixels>(Px(470), Px(600)) };
            sunburst.Prepare(root, resized, 0, ChartPalette.Light);
            sunburst.Prepare(root.Children[0], resized, 0, ChartPalette.Light);
            sunburst.Prepare(root.Children[0], resized, 1, ChartPalette.Light);
            sunburst.Prepare(root.Children[0], resized, 1, ChartPalette.Dark);
            Assert.Equal(5, sunburst.BuildCount);
            treemap.Prepare(root, s_bounds, 0, ChartPalette.Light, ExtensionStats.From(root));
            Assert.Equal(2, treemap.BuildCount);
        }
    }
}
