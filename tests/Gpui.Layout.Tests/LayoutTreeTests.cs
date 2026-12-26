using System.Collections.Immutable;
using Gpui.Layout.Tests.Fixtures;

namespace Gpui.Layout.Tests;

public sealed class LayoutTreeTests
{
    private static LayoutStyle Fixed(float width, float height) => new()
    {
        Size = new Size<Dimension>(Dimension.Length(width), Dimension.Length(height)),
    };

    [Fact]
    public void DefaultStyleMatchesTaffyDefaults()
    {
        var style = LayoutStyle.Default;
        Assert.Equal(Display.Flex, style.Display);
        Assert.Equal(Position.Relative, style.Position);
        Assert.Equal(FlexDirection.Row, style.FlexDirection);
        Assert.Equal(FlexWrap.NoWrap, style.FlexWrap);
        Assert.Equal(0f, style.FlexGrow);
        Assert.Equal(1f, style.FlexShrink);
        Assert.True(style.FlexBasis.IsAuto);
        Assert.True(style.Size.Width.IsAuto && style.Size.Height.IsAuto);
        Assert.True(style.MinSize.Width.IsAuto && style.MaxSize.Height.IsAuto);
        Assert.True(style.Inset.Left.IsAuto);
        Assert.Equal(LengthPercentageAuto.Zero, style.Margin.Top);
        Assert.Equal(new Point<Overflow>(Overflow.Visible, Overflow.Visible), style.Overflow);
        Assert.Null(style.AlignItems);
        Assert.Null(style.AspectRatio);
        Assert.Equal(style, new LayoutStyle());
    }

    [Fact]
    public void FlexGrowDistributesFreeSpace()
    {
        var tree = new LayoutTree();
        var a = tree.NewLeaf(new LayoutStyle { FlexGrow = 1 });
        var b = tree.NewLeaf(new LayoutStyle { FlexGrow = 3 });
        var root = tree.NewWithChildren(Fixed(400, 100), [a, b]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        Assert.Equal(new Size<float>(100, 100), tree.GetLayout(a).Size);
        Assert.Equal(new Size<float>(300, 100), tree.GetLayout(b).Size);
        Assert.Equal(new Point<float>(100, 0), tree.GetLayout(b).Location);
    }

    [Fact]
    public void LocationIsRelativeToParentBorderBox()
    {
        var tree = new LayoutTree();
        var leaf = tree.NewLeaf(Fixed(10, 10));
        var inner = tree.NewWithChildren(
            new LayoutStyle
            {
                Padding = new Rect<LengthPercentage>(LengthPercentage.Length(5), LengthPercentage.Zero, LengthPercentage.Length(7), LengthPercentage.Zero),
                Border = new Rect<LengthPercentage>(LengthPercentage.Length(1), LengthPercentage.Length(1), LengthPercentage.Length(2), LengthPercentage.Length(2)),
            },
            [leaf]);
        var root = tree.NewWithChildren(
            new LayoutStyle { Padding = new Rect<LengthPercentage>(LengthPercentage.Length(20), LengthPercentage.Zero, LengthPercentage.Length(30), LengthPercentage.Zero) },
            [inner]);
        tree.ComputeLayout(root, LayoutSize.Definite(200, 200));

        Assert.Equal(new Point<float>(20, 30), tree.GetLayout(inner).Location);
        Assert.Equal(new Point<float>(6, 9), tree.GetLayout(leaf).Location);
        Assert.Equal(1f, tree.GetLayout(inner).Border.Left);
        Assert.Equal(5f, tree.GetLayout(inner).Padding.Left);
    }

    [Fact]
    public void MeasureFunctionSizesLeafAndWrapsUnderDefiniteWidth()
    {
        var tree = new LayoutTree();
        // Ten 3-letter words: 300 wide on one line, 30 wide at min-content.
        var text = tree.NewLeafWithMeasure(new LayoutStyle(), new AhemTextMeasure(string.Join('\u200b', Enumerable.Repeat("HHH", 10)), WritingMode.Horizontal));
        var root = tree.NewWithChildren(new LayoutStyle { Size = new Size<Dimension>(Dimension.Length(100), Dimension.Auto), FlexDirection = FlexDirection.Column }, [text]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        // Three words per line at 100 wide: ten words wrap onto four lines.
        Assert.Equal(new Size<float>(100, 40), tree.GetLayout(text).Size);
        Assert.Equal(new Size<float>(100, 40), tree.GetLayout(root).Size);
    }

    [Fact]
    public void MeasureResultsAreCachedWithinALayoutPass()
    {
        var tree = new LayoutTree();
        var measure = new AhemTextMeasure("HHHH\u200bHHHH", WritingMode.Horizontal);
        var text = tree.NewLeafWithMeasure(new LayoutStyle(), measure);
        var root = tree.NewWithChildren(new LayoutStyle(), [text]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        var afterFirst = measure.Count;
        // Exact cache keys (Taffy 0.16) measure each distinct probe once.
        Assert.InRange(afterFirst, 1, 8);

        // Same inputs: every result comes from the cache.
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.Equal(afterFirst, measure.Count);

        // A style change invalidates the node and its ancestors.
        tree.SetStyle(text, new LayoutStyle { FlexGrow = 1 });
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.True(measure.Count > afterFirst);
    }

    [Fact]
    public void DisplayNoneHidesSubtree()
    {
        var tree = new LayoutTree();
        var grandchild = tree.NewLeaf(Fixed(50, 50));
        var hidden = tree.NewWithChildren(new LayoutStyle { Display = Display.None, Size = new Size<Dimension>(Dimension.Length(80), Dimension.Length(80)) }, [grandchild]);
        var visible = tree.NewLeaf(Fixed(30, 30));
        var root = tree.NewWithChildren(new LayoutStyle(), [hidden, visible]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        Assert.Equal(default, tree.GetLayout(hidden).Size);
        Assert.Equal(default, tree.GetLayout(grandchild).Size);
        Assert.Equal(default, tree.GetLayout(grandchild).Location);
        Assert.Equal(new Point<float>(0, 0), tree.GetLayout(visible).Location);
        Assert.Equal(new Size<float>(30, 30), tree.GetLayout(root).Size);
    }

    [Fact]
    public void AbsoluteChildIsPositionedByInsetsAndDoesNotAffectFlow()
    {
        var tree = new LayoutTree();
        var abs = tree.NewLeaf(new LayoutStyle
        {
            Position = Position.Absolute,
            Size = new Size<Dimension>(Dimension.Length(10), Dimension.Length(10)),
            Inset = new Rect<LengthPercentageAuto>(LengthPercentageAuto.Auto, LengthPercentageAuto.Length(5), LengthPercentageAuto.Auto, LengthPercentageAuto.Percent(0.1f)),
        });
        var inFlow = tree.NewLeaf(Fixed(20, 20));
        var root = tree.NewWithChildren(Fixed(100, 100), [abs, inFlow]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        Assert.Equal(new Point<float>(85, 80), tree.GetLayout(abs).Location);
        Assert.Equal(new Point<float>(0, 0), tree.GetLayout(inFlow).Location);
    }

    [Fact]
    public void ScrollContainerHasZeroAutomaticMinimumSize()
    {
        var tree = new LayoutTree();
        var content = tree.NewLeaf(Fixed(50, 300) with { FlexShrink = 0 });
        var scroller = tree.NewWithChildren(
            new LayoutStyle { FlexGrow = 1, Overflow = new Point<Overflow>(Overflow.Visible, Overflow.Scroll), ScrollbarWidth = 8, FlexDirection = FlexDirection.Column },
            [content]);
        var root = tree.NewWithChildren(new LayoutStyle { Size = new Size<Dimension>(Dimension.Length(100), Dimension.Length(100)), FlexDirection = FlexDirection.Column }, [scroller]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        ref readonly var layout = ref tree.GetLayout(scroller);
        Assert.Equal(new Size<float>(100, 100), layout.Size);
        Assert.Equal(new Size<float>(8, 0), layout.ScrollbarSize);

        // Without overflow the content's min-content size keeps the item from shrinking.
        tree.SetStyle(scroller, new LayoutStyle { FlexGrow = 1, FlexDirection = FlexDirection.Column });
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.Equal(300f, tree.GetLayout(scroller).Size.Height);
    }

    [Fact]
    public void RoundingCanBeDisabled()
    {
        var tree = new LayoutTree { UseRounding = false };
        var a = tree.NewLeaf(new LayoutStyle { FlexGrow = 1 });
        var b = tree.NewLeaf(new LayoutStyle { FlexGrow = 1 });
        var c = tree.NewLeaf(new LayoutStyle { FlexGrow = 1 });
        var root = tree.NewWithChildren(Fixed(100, 10), [a, b, c]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.Equal(100f / 3f, tree.GetLayout(a).Size.Width, 0.0001f);
        Assert.Equal(200f / 3f, tree.GetLayout(c).Location.X, 0.0001f);

        tree.UseRounding = true;
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.Equal(33f, tree.GetLayout(a).Size.Width);
        Assert.Equal(34f, tree.GetLayout(b).Size.Width);
        Assert.Equal(67f, tree.GetLayout(c).Location.X);
    }

    [Fact]
    public void BaselineFromMeasureAlignsItems()
    {
        var tree = new LayoutTree();
        var small = tree.NewLeafWithMeasure(new LayoutStyle(), new BaselineMeasure(new Size<float>(20, 10), 8));
        var large = tree.NewLeafWithMeasure(
            new LayoutStyle { Padding = new Rect<LengthPercentage>(LengthPercentage.Zero, LengthPercentage.Zero, LengthPercentage.Length(4), LengthPercentage.Zero) },
            new BaselineMeasure(new Size<float>(20, 30), 24));
        var root = tree.NewWithChildren(new LayoutStyle { AlignItems = AlignItems.Baseline }, [small, large]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        // The large item's baseline is 4 + 24 = 28 from its top; the small one's is 8.
        Assert.Equal(20f, tree.GetLayout(small).Location.Y);
        Assert.Equal(0f, tree.GetLayout(large).Location.Y);
        Assert.Equal(34f, tree.GetLayout(root).Size.Height);
    }

    [Fact]
    public void MeasureSeesFinalLayoutMode()
    {
        var tree = new LayoutTree();
        var measure = new BaselineMeasure(new Size<float>(20, 10), null);
        var leaf = tree.NewLeafWithMeasure(new LayoutStyle(), measure);
        var root = tree.NewWithChildren(new LayoutStyle(), [leaf]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.Equal(1, measure.FinalLayoutCalls);
    }

    [Fact]
    public void TreeStructureQueries()
    {
        var tree = new LayoutTree(initialCapacity: 1);
        var a = tree.NewLeaf(new LayoutStyle());
        var b = tree.NewLeaf(new LayoutStyle());
        var root = tree.NewWithChildren(new LayoutStyle(), [a, b]);

        Assert.Equal(3, tree.Count);
        Assert.Equal([a, b], tree.GetChildren(root).ToArray());
        Assert.Equal(root, tree.GetParent(a));
        Assert.Null(tree.GetParent(root));
        Assert.Throws<InvalidOperationException>(() => tree.NewWithChildren(new LayoutStyle(), [a]));

        tree.Clear();
        Assert.Equal(0, tree.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => tree.GetLayout(a));
    }

    [Fact]
    public void MeasureCannotMutateTreeDuringLayout()
    {
        var tree = new LayoutTree();
        var leaf = tree.NewLeafWithMeasure(new LayoutStyle(), new MutatingMeasure(tree));
        Assert.Throws<InvalidOperationException>(() => tree.ComputeLayout(leaf, LayoutSize.MaxContent));

        // The tree is usable again afterwards.
        tree.Clear();
        var ok = tree.NewLeaf(Fixed(1, 1));
        tree.ComputeLayout(ok, LayoutSize.MaxContent);
        Assert.Equal(new Size<float>(1, 1), tree.GetLayout(ok).Size);
    }

    [Fact]
    public void RebuildingTheTreeEveryFrameDoesNotAllocate()
    {
        var tree = new LayoutTree();
        var measure = new BaselineMeasure(new Size<float>(40, 12), 10);

        void BuildAndLayout()
        {
            tree.Clear();
            Span<NodeId> row = stackalloc NodeId[8];
            for (var i = 0; i < row.Length; i++)
            {
                var text = tree.NewLeafWithMeasure(new LayoutStyle { FlexShrink = 1 }, measure);
                var block = tree.NewWithChildren(new LayoutStyle { Display = Display.Block, Margin = new Rect<LengthPercentageAuto>(LengthPercentageAuto.Zero, LengthPercentageAuto.Zero, LengthPercentageAuto.Length(3), LengthPercentageAuto.Length(3)) }, [text]);
                row[i] = tree.NewWithChildren(new LayoutStyle { FlexGrow = 1, FlexWrap = FlexWrap.Wrap, Gap = new Size<LengthPercentage>(LengthPercentage.Length(2), LengthPercentage.Length(2)) }, [block]);
            }

            var abs = tree.NewLeaf(new LayoutStyle { Position = Position.Absolute, Inset = new Rect<LengthPercentageAuto>(LengthPercentageAuto.Length(0), LengthPercentageAuto.Length(0), LengthPercentageAuto.Auto, LengthPercentageAuto.Auto) });
            var body = tree.NewWithChildren(new LayoutStyle { FlexWrap = FlexWrap.Wrap, AlignItems = AlignItems.Baseline }, row);
            var root = tree.NewWithChildren(new LayoutStyle { FlexDirection = FlexDirection.Column, Size = new Size<Dimension>(Dimension.Length(300), Dimension.Length(200)) }, [body, abs]);
            tree.ComputeLayout(root, LayoutSize.Definite(300, 200));
        }

        // Warm up: grow the node arrays and the array pools.
        for (var i = 0; i < 3; i++)
        {
            BuildAndLayout();
        }

        // One-time runtime allocations (tiered JIT, a thread's first ArrayPool bucket when the test
        // runner moves us to a new thread) can land in any single window, so a steady state is any
        // window that allocates nothing.
        long allocated = long.MaxValue;
        for (var attempt = 0; attempt < 5 && allocated != 0; attempt++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 10; i++)
            {
                BuildAndLayout();
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void GridWithoutTemplateStacksItemsInImplicitRows()
    {
        var tree = new LayoutTree();
        var a = tree.NewLeaf(Fixed(10, 10));
        var b = tree.NewLeaf(Fixed(10, 10));
        var root = tree.NewWithChildren(new LayoutStyle { Display = Display.Grid }, [a, b]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.Equal(new Point<float>(0, 10), tree.GetLayout(b).Location);
        Assert.Equal(new Size<float>(10, 20), tree.GetLayout(root).Size);
    }

    private static readonly System.Collections.Immutable.ImmutableArray<GridTemplateComponent> s_columns =
        [GridTemplateComponent.Track(TrackSizingFunction.Length(40)), GridTemplateComponent.Repeat(RepetitionCount.AutoFill, TrackSizingFunction.MinMax(MinTrackSizingFunction.Length(20), MaxTrackSizingFunction.Fr(1)))];

    private static readonly System.Collections.Immutable.ImmutableArray<GridTemplateComponent> s_rows =
        [GridTemplateComponent.Repeat(RepetitionCount.Count(2), TrackSizingFunction.FitContent(LengthPercentage.Length(30)), TrackSizingFunction.MinContent)];

    private static readonly System.Collections.Immutable.ImmutableArray<TrackSizingFunction> s_autoRows =
        [TrackSizingFunction.Auto, TrackSizingFunction.MaxContent];

    [Fact]
    public void RebuildingAGridEveryFrameDoesNotAllocate()
    {
        var tree = new LayoutTree();
        var measure = new BaselineMeasure(new Size<float>(25, 12), 10);

        void BuildAndLayout()
        {
            tree.Clear();
            Span<NodeId> cells = stackalloc NodeId[24];
            for (var i = 0; i < cells.Length; i++)
            {
                var style = new LayoutStyle
                {
                    AlignSelf = i % 5 == 0 ? AlignSelf.Baseline : null,
                    GridColumn = i % 7 == 0 ? new Line<GridPlacement>(GridPlacement.Span(2), GridPlacement.Auto) : default,
                    GridRow = i == 3 ? new Line<GridPlacement>(GridPlacement.Line(-1), GridPlacement.Auto) : default,
                };
                cells[i] = i % 3 == 0
                    ? tree.NewLeafWithMeasure(style, measure)
                    : tree.NewWithChildren(style with { Display = Display.Grid, GridTemplateColumns = s_columns }, [tree.NewLeafWithMeasure(new LayoutStyle(), measure)]);
            }

            var abs = tree.NewLeaf(new LayoutStyle
            {
                Position = Position.Absolute,
                GridColumn = new Line<GridPlacement>(GridPlacement.Line(2), GridPlacement.Span(2)),
                Inset = new Rect<LengthPercentageAuto>(LengthPercentageAuto.Length(1), LengthPercentageAuto.Length(1), LengthPercentageAuto.Auto, LengthPercentageAuto.Auto),
            });
            var grid = tree.NewWithChildren(
                new LayoutStyle
                {
                    Display = Display.Grid,
                    GridTemplateColumns = s_columns,
                    GridTemplateRows = s_rows,
                    GridAutoRows = s_autoRows,
                    GridAutoFlow = GridAutoFlow.RowDense,
                    Gap = new Size<LengthPercentage>(LengthPercentage.Length(2), LengthPercentage.Percent(0.01f)),
                    JustifyItems = AlignItems.Center,
                    Size = new Size<Dimension>(Dimension.Length(300), Dimension.Auto),
                },
                cells);
            var root = tree.NewWithChildren(new LayoutStyle { FlexDirection = FlexDirection.Column }, [grid, abs]);
            tree.ComputeLayout(root, LayoutSize.Definite(300, 200));
        }

        for (var i = 0; i < 3; i++)
        {
            BuildAndLayout();
        }

        long allocated = long.MaxValue;
        for (var attempt = 0; attempt < 5 && allocated != 0; attempt++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 10; i++)
            {
                BuildAndLayout();
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void GridBaselineComesFromTheFirstBaselineAlignedItemOfTheFirstRow()
    {
        var tree = new LayoutTree();
        var tall = tree.NewLeaf(Fixed(10, 30));
        var b = tree.NewLeaf(Fixed(10, 20) with { AlignSelf = AlignSelf.Baseline });
        var grid = tree.NewWithChildren(
            new LayoutStyle
            {
                Display = Display.Grid,
                AlignItems = AlignItems.Start,
                GridTemplateColumns = [GridTemplateComponent.Repeat(RepetitionCount.Count(2), TrackSizingFunction.Length(10))],
            },
            [tall, b]);
        var sibling = tree.NewLeaf(Fixed(10, 10));
        var root = tree.NewWithChildren(new LayoutStyle { AlignItems = AlignItems.Baseline }, [grid, sibling]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        // Without a baseline of its own, b's baseline is its bottom edge (20), not the first item's (30).
        Assert.Equal(new Point<float>(0, 0), tree.GetLayout(grid).Location);
        Assert.Equal(new Point<float>(20, 10), tree.GetLayout(sibling).Location);
    }

    [Fact]
    public void GridStylesCompareByTrackContents()
    {
        var a = new LayoutStyle { Display = Display.Grid, GridTemplateColumns = [GridTemplateComponent.Repeat(RepetitionCount.Count(3), TrackSizingFunction.Fr(1))] };
        var b = new LayoutStyle { Display = Display.Grid, GridTemplateColumns = [GridTemplateComponent.Repeat(RepetitionCount.Count(3), TrackSizingFunction.Fr(1))] };
        var c = new LayoutStyle { Display = Display.Grid, GridTemplateColumns = [GridTemplateComponent.Repeat(RepetitionCount.Count(4), TrackSizingFunction.Fr(1))] };
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
        Assert.Equal(new LayoutStyle(), new LayoutStyle { GridTemplateRows = [] });
    }

    [Fact]
    public void GridAutoTrackListsKeepTheirValuesWhenSetInAnyOrder()
    {
        ImmutableArray<TrackSizingFunction> rows = [TrackSizingFunction.Length(10)];
        ImmutableArray<TrackSizingFunction> columns = [TrackSizingFunction.Fr(1), TrackSizingFunction.Length(5)];

        var none = new LayoutStyle();
        Assert.True(none.GridAutoRows.IsDefault);
        Assert.True(none.GridAutoColumns.IsDefault);

        var rowsOnly = new LayoutStyle { GridAutoRows = rows };
        Assert.Equal(rows, rowsOnly.GridAutoRows);
        Assert.True(rowsOnly.GridAutoColumns.IsDefault);

        var columnsOnly = new LayoutStyle { GridAutoColumns = columns };
        Assert.True(columnsOnly.GridAutoRows.IsDefault);
        Assert.Equal(columns, columnsOnly.GridAutoColumns);

        var both = new LayoutStyle { GridAutoColumns = columns, GridAutoRows = rows };
        Assert.Equal(rows, both.GridAutoRows);
        Assert.Equal(columns, both.GridAutoColumns);

        // A copy is independent of the original.
        var copy = both;
        copy.GridAutoColumns = default;
        Assert.Equal(columns, both.GridAutoColumns);
        Assert.True(copy.GridAutoColumns.IsDefault);
        Assert.Equal(rows, copy.GridAutoRows);
        Assert.Equal(rowsOnly, copy);
        Assert.NotEqual(rowsOnly, both);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MeasuredLeafKeepsTheSizeOfItsFinalLayout(bool definiteHostHeight)
    {
        // Baseline alignment lays the items out once more to find their baselines (also at min-content width), and
        // Taffy 0.16.1 (so Rust GPUI) leaves the text at 30x54, the size of its last min-content pass, inside a
        // 100x18 holder. Deliberate deviation: a node's layout always comes from its parent's final layout.
        var tree = new LayoutTree { UseRounding = false };
        var text = new WrappingMeasure();
        var leaf = tree.NewLeafWithMeasure(new LayoutStyle(), text);
        var holder = tree.NewWithChildren(new LayoutStyle(), [leaf]);
        var row = tree.NewWithChildren(new LayoutStyle { AlignItems = AlignItems.Baseline }, [holder, tree.NewLeaf(Fixed(1, 10))]);
        var column = tree.NewWithChildren(new LayoutStyle { FlexDirection = FlexDirection.Column }, [row]);
        var host = tree.NewWithChildren(
            new LayoutStyle
            {
                AlignItems = AlignItems.Baseline,
                Size = new Size<Dimension>(Dimension.Auto, definiteHostHeight ? Dimension.Length(150) : Dimension.Auto),
            },
            [column, tree.NewLeaf(Fixed(1, 10))]);
        var root = tree.NewWithChildren(
            new LayoutStyle { FlexDirection = FlexDirection.Column, Size = new Size<Dimension>(Dimension.Length(800), Dimension.Auto) },
            [host]);

        tree.ComputeLayout(root, LayoutSize.MaxContent);

        Assert.Equal(new Size<float>(100, 18), tree.GetLayout(holder).Size);
        Assert.Equal(new Size<float>(100, 18), tree.GetLayout(leaf).Size);
    }

    // Text that is 100x18 on one line and wraps to 30x54 at its min-content width.
    private sealed class WrappingMeasure : ILayoutMeasure
    {
        public Size<float> Measure(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace)
        {
            var width = knownDimensions.Width ?? availableSpace.Width.Kind switch
            {
                AvailableSpaceKind.MinContent => 30f,
                AvailableSpaceKind.MaxContent => 100f,
                AvailableSpaceKind.Definite => Math.Clamp(availableSpace.Width.Value, 30f, 100f),
            };
            return new Size<float>(width, knownDimensions.Height ?? (width >= 100 ? 18 : 54));
        }
    }

    private sealed class BaselineMeasure(Size<float> size, float? baseline) : ILayoutMeasure
    {
        public int FinalLayoutCalls { get; private set; }

        public Size<float> Measure(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace) =>
            new(knownDimensions.Width ?? size.Width, knownDimensions.Height ?? size.Height);

        public LeafMeasurement MeasureLeaf(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace, LeafMeasureMode mode)
        {
            if (mode == LeafMeasureMode.PerformLayout)
            {
                FinalLayoutCalls++;
            }

            return new LeafMeasurement(Measure(knownDimensions, availableSpace), baseline);
        }
    }

    private sealed class MutatingMeasure(LayoutTree tree) : ILayoutMeasure
    {
        public Size<float> Measure(Size<float?> knownDimensions, Size<AvailableSpace> availableSpace)
        {
            tree.NewLeaf(new LayoutStyle());
            return default;
        }
    }

    // Taffy 0.16 (GPUI's version): a 160 px box with 10% padding in a 200 px parent is inset by 20 px,
    // not 10% of its own width.
    [Fact]
    public void BlockPercentagePaddingResolvesAgainstTheContainingBlockWidth()
    {
        var tree = new LayoutTree();
        var leaf = tree.NewLeaf(new LayoutStyle { Display = Display.Block, Size = new Size<Dimension>(Dimension.Auto, Dimension.Length(24)) });
        var p = LengthPercentage.Percent(0.1f);
        var padded = tree.NewWithChildren(new LayoutStyle { Display = Display.Block, Size = new Size<Dimension>(Dimension.Length(160), Dimension.Length(64)), Padding = new Rect<LengthPercentage>(p, p, p, p) }, [leaf]);
        var parent = tree.NewWithChildren(new LayoutStyle { Display = Display.Block, Position = Position.Relative, Size = new Size<Dimension>(Dimension.Length(200), Dimension.Auto) }, [padded]);
        var root = tree.NewWithChildren(new LayoutStyle { Display = Display.Block, Size = new Size<Dimension>(Dimension.Length(400), Dimension.Length(400)) }, [parent]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.Equal(new Point<float>(20, 20), tree.GetLayout(leaf).Location);
    }
    // Port-only: calc() lengths resolve as fraction × basis + offset wherever a percentage would, and stay
    // unresolved (auto) against an indefinite basis.
    [Fact]
    public void CalcLengthsResolveLikePercentagesPlusAnOffset()
    {
        var tree = new LayoutTree();
        var sized = tree.NewLeaf(new LayoutStyle
        {
            Size = new Size<Dimension>(Dimension.Calc(1f, -12f), Dimension.Calc(0.5f, 5f)),
            Margin = new Rect<LengthPercentageAuto>(LengthPercentageAuto.Calc(0.1f, 2f), LengthPercentageAuto.Zero, LengthPercentageAuto.Zero, LengthPercentageAuto.Zero),
            FlexShrink = 0,
        });
        var abs = tree.NewLeaf(new LayoutStyle
        {
            Position = Position.Absolute,
            Size = new Size<Dimension>(Dimension.Length(10), Dimension.Length(10)),
            Inset = new Rect<LengthPercentageAuto>(LengthPercentageAuto.Calc(0.5f, -5f), LengthPercentageAuto.Auto, LengthPercentageAuto.Calc(1f, -10f), LengthPercentageAuto.Auto),
        });
        var root = tree.NewWithChildren(new LayoutStyle
        {
            Size = new Size<Dimension>(Dimension.Length(200), Dimension.Length(100)),
            // The root's own padding resolves against its indefinite parent: unresolved, so zero.
            Padding = new Rect<LengthPercentage>(LengthPercentage.Calc(0.05f, 1f), LengthPercentage.Zero, LengthPercentage.Zero, LengthPercentage.Zero),
        }, [sized, abs]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        // 200 - 12 by 0.5 × 100 + 5, after a margin of 0.1 × 200 + 2.
        Assert.Equal(new Size<float>(188, 55), tree.GetLayout(sized).Size);
        Assert.Equal(22f, tree.GetLayout(sized).Location.X, 3);
        // Absolute insets resolve against the containing block's padding box (200 × 100).
        Assert.Equal(new Point<float>(95, 90), tree.GetLayout(abs).Location);
    }

    [Fact]
    public void CalcValuesKeepTheDimensionTypesEightBytes()
    {
        Assert.Equal(8, System.Runtime.CompilerServices.Unsafe.SizeOf<Dimension>());
        Assert.Equal(8, System.Runtime.CompilerServices.Unsafe.SizeOf<LengthPercentage>());
        Assert.Equal(8, System.Runtime.CompilerServices.Unsafe.SizeOf<LengthPercentageAuto>());
        // The offset is fixed-point (1/256 steps); the fraction is a float like a percentage's.
        Assert.Equal(0.1f, LengthPercentageAuto.Calc(0.1f, 7.25f).Value);
        Assert.Equal(7.25f, LengthPercentageAuto.Calc(0.1f, 7.25f).Offset);
        Assert.Equal(-12.5f, LengthPercentage.Calc(1f, -12.5f).Offset);
        Assert.Equal(1f / 256, Dimension.Calc(1f, 0.003f).Offset);
        Assert.Equal(0f, Dimension.Percent(0.5f).Offset);
        Assert.NotEqual(Dimension.Calc(0.5f, 0f), Dimension.Percent(0.5f));
    }

    [Fact]
    public void CalcOfAnIndefiniteBasisIsUnresolved()
    {
        Assert.Null(Dimension.Calc(1f, -12f).MaybeResolve(null));
        Assert.Equal(0f, LengthPercentage.Calc(1f, -12f).ResolveOrZero(null));
        Assert.Equal(88f, LengthPercentageAuto.Calc(1f, -12f).ResolveToOption(100f));
        Dimension converted = LengthPercentage.Calc(0.5f, 3f);
        Assert.Equal(Dimension.Calc(0.5f, 3f), converted);
    }
    // A flex (or grid) container with aspect-ratio 2 whose width comes from its content (a 100 × 20 leaf plus 5 px of
    // padding), as Taffy 0.16.1 lays it out (checked against the crate): the ratio is ignored, 110 × 30. Port-only
    // AspectRatioTransfer.AnySize transfers the content-based width as CSS (Chromium) does: 110 × 55.
    private static Size<float> ContentSizedRatioBox(Display display, FlexDirection parentDirection, AspectRatioTransfer transfer, float leafHeight = 20)
    {
        var tree = new LayoutTree();
        var leaf = tree.NewLeaf(Fixed(100, leafHeight));
        var five = LengthPercentage.Length(5);
        var box = tree.NewWithChildren(new LayoutStyle
        {
            Display = display,
            AspectRatio = 2,
            AspectRatioTransfer = transfer,
            Padding = new Rect<LengthPercentage>(five, five, five, five),
        }, [leaf]);
        var root = tree.NewWithChildren(new LayoutStyle
        {
            FlexDirection = parentDirection,
            AlignItems = AlignItems.FlexStart,
            Size = new Size<Dimension>(Dimension.Length(500), Dimension.Length(500)),
        }, [box]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        return tree.GetLayout(box).Size;
    }

    [Theory]
    [InlineData(Display.Flex, FlexDirection.Row)]
    [InlineData(Display.Flex, FlexDirection.Column)]
    [InlineData(Display.Grid, FlexDirection.Row)]
    public void TaffyIgnoresTheAspectRatioOfContentSizedContainers(Display display, FlexDirection direction) =>
        Assert.Equal(new Size<float>(110, 30), ContentSizedRatioBox(display, direction, AspectRatioTransfer.DefiniteSizes));

    [Theory]
    [InlineData(Display.Flex, FlexDirection.Row)]
    [InlineData(Display.Flex, FlexDirection.Column)]
    [InlineData(Display.Grid, FlexDirection.Row)]
    [InlineData(Display.Grid, FlexDirection.Column)]
    public void AnySizeTransfersAContentBasedWidthThroughTheRatio(Display display, FlexDirection direction) =>
        Assert.Equal(new Size<float>(110, 55), ContentSizedRatioBox(display, direction, AspectRatioTransfer.AnySize));

    [Fact]
    public void TransferredHeightIsAMinimumForTallerContent() =>
        // CSS's automatic minimum size: content taller than the ratio height (55) keeps the box tall enough.
        Assert.Equal(new Size<float>(110, 90), ContentSizedRatioBox(Display.Flex, FlexDirection.Row, AspectRatioTransfer.AnySize, leafHeight: 80));

    [Fact]
    public void AnySizeTransfersAtTheRootToo()
    {
        var tree = new LayoutTree();
        var leaf = tree.NewLeaf(Fixed(100, 20));
        var root = tree.NewWithChildren(new LayoutStyle { AspectRatio = 0.5f, AspectRatioTransfer = AspectRatioTransfer.AnySize }, [leaf]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.Equal(new Size<float>(100, 200), tree.GetLayout(root).Size);
    }
}
