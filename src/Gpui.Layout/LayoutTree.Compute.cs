namespace Gpui.Layout;

// Port of taffy/src/compute/mod.rs, compute/leaf.rs and the dispatch in tree/taffy_tree.rs (Taffy 0.16.1, with the
// features GPUI enables: flexbox, grid and block layout; no floats, calc(), content sizes or flex-wrap: balance).
public sealed partial class LayoutTree
{
    private void ComputeRootLayout(NodeId root, Size<AvailableSpace> availableSpace)
    {
        ref readonly var style = ref StyleOf(root);
        var position = style.Position;
        var icbSize = availableSpace.ToOptions();

        // An absolutely positioned root with a definite viewport is positioned in the initial containing block like
        // any other absolutely positioned box, its static position being the origin.
        if (position == Position.Absolute && icbSize.Width is { } icbWidth && icbSize.Height is { } icbHeight)
        {
            var candidate = new OofCandidate(
                root,
                0,
                new Point<AxisStaticPosition>(
                    AxisStaticPosition.FromEdge(0f, AxisStaticEdge.Start),
                    AxisStaticPosition.FromEdge(0f, AxisStaticEdge.Start)),
                null);
            // The initial containing block is not a scroll container.
            LayoutOofBox(candidate, new Size<float>(icbWidth, icbHeight), default, new Point<Overflow>(Overflow.Visible, Overflow.Visible));
        }
        else
        {
            ComputeInFlowRootLayout(root, availableSpace);
        }

        // Every node GPUI builds is relatively or absolutely positioned, so each one is the containing block of its
        // absolutely positioned children and claims them (Taffy's ContainingBlockClaims); none reach the root's
        // final positioning pass.
        System.Diagnostics.Debug.Assert(_oofCount == 0, "every out-of-flow candidate is claimed by its parent");
    }

    private void ComputeInFlowRootLayout(NodeId root, Size<AvailableSpace> availableSpace)
    {
        Size<float?> knownDimensions = default;
        var parentSize = availableSpace.ToOptions();
        ref readonly var style = ref StyleOf(root);

        // The available space passed to the root excludes the root's margins.
        var rootMargin = style.Margin.ResolveOrZero(availableSpace.Width.AsOption());
        var rootAvailableSpace = availableSpace.MaybeSub(rootMargin.SumAxes()).MaybeMax(default(Size<float>));

        if (style.Display == Display.Block)
        {
            var aspectRatio = style.AspectRatio;
            var padding = style.Padding.ResolveOrZero(parentSize.Width);
            var border = style.Border.ResolveOrZero(parentSize.Width);
            var paddingBorderSize = padding.Add(border).SumAxes();
            var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;
            var minSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
            var maxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
            var clampedStyleSize = style.Size.MaybeResolve(parentSize)
                .MaybeApplyAspectRatio(aspectRatio)
                .MaybeAdd(boxSizingAdjustment)
                .MaybeClamp(minSize, maxSize);
            var minMaxDefiniteSize = MinMaxDefiniteSize(minSize, maxSize);
            // Block nodes automatically stretch fit their width to fit available space if available space is definite.
            var availableSpaceBasedSize = new Size<float?>(rootAvailableSpace.Width.AsOption(), null);
            knownDimensions = knownDimensions
                .Or(minMaxDefiniteSize)
                .Or(clampedStyleSize)
                .Or(availableSpaceBasedSize)
                .MaybeMax(paddingBorderSize);
        }

        var inputs = new LayoutInput(
            RunMode.PerformLayout,
            SizingMode.InherentSize,
            RequestedAxis.Both,
            knownDimensions,
            LayoutInput.BothDefinite,
            parentSize,
            rootAvailableSpace,
            default);
        var output = ComputeChildLayout(root, inputs);

        style = ref StyleOf(root);
        var rootPadding = style.Padding.ResolveOrZero(availableSpace.Width.AsOption());
        var rootBorder = style.Border.ResolveOrZero(availableSpace.Width.AsOption());

        // The root's margin box is placed at the origin of the initial containing block.
        var location = new Point<float>(rootMargin.Left, rootMargin.Top);
        // A relatively positioned root is offset by its insets (resolved against the initial containing block).
        if (style.Position == Position.Relative)
        {
            var inset = style.Inset;
            var left = inset.Left.MaybeResolve(parentSize.Width);
            var right = inset.Right.MaybeResolve(parentSize.Width);
            var top = inset.Top.MaybeResolve(parentSize.Height);
            var bottom = inset.Bottom.MaybeResolve(parentSize.Height);
            location = new Point<float>(
                location.X + (left ?? -right ?? 0f),
                location.Y + (top ?? -bottom ?? 0f));
        }

        SetUnroundedLayout(root, new NodeLayout
        {
            Order = 0,
            Location = location,
            Size = output.Size,
            ScrollbarSize = LayoutMath.ScrollbarSize(style.Overflow, style.ScrollbarWidth),
            Padding = rootPadding,
            Border = rootBorder,
            Margin = rootMargin,
        });
    }

    /// <summary>The size given by a min-size that is at least the max-size, per axis.</summary>
    private bool TransfersAnySize(NodeId node, in LayoutInput inputs)
    {
        ref readonly var style = ref StyleOf(node);
        return style.AspectRatioTransfer == AspectRatioTransfer.AnySize && style.AspectRatio is not null && inputs.RunMode != RunMode.PerformHiddenLayout;
    }

    /// <summary>
    /// Port-only (<see cref="AspectRatioTransfer.AnySize"/>): a flex or grid container that knows its size in only one
    /// axis (from its parent, its style or, when it knows neither, its content's width) gets the other through its
    /// aspect ratio, at least as large as its content needs there and clamped by its min/max sizes, before laying out
    /// as Taffy does with both sizes known.
    /// </summary>
    private LayoutOutput ComputeWithTransferredAspectRatio(NodeId node, in LayoutInput inputs, Func<LayoutTree, NodeId, LayoutInput, LayoutOutput> compute)
    {
        ref readonly var style = ref StyleOf(node);
        float ratio = style.AspectRatio!.Value;
        var parentSize = inputs.ParentSize;
        var paddingBorderSum = style.Padding.ResolveOrZero(parentSize.Width).SumAxes().Add(style.Border.ResolveOrZero(parentSize.Width).SumAxes());
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSum : default;
        var minSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(ratio).MaybeAdd(boxSizingAdjustment);
        var maxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(ratio).MaybeAdd(boxSizingAdjustment);
        // Style sizes count only for the box's own inherent size; a parent measuring its content passes them as known.
        var known = inputs.SizingMode == SizingMode.InherentSize
            ? inputs.KnownDimensions.Or(style.Size.MaybeResolve(parentSize).MaybeApplyAspectRatio(ratio).MaybeAdd(boxSizingAdjustment).MaybeClamp(minSize, maxSize))
            : inputs.KnownDimensions;
        if (known.Width is not null && known.Height is not null)
        {
            return compute(this, node, inputs);
        }

        // Sizing passes must not leave out-of-flow candidates behind for the final pass.
        var oofMark = _oofCount;
        if (known.Width is null && known.Height is null)
        {
            var width = compute(this, node, inputs with { RunMode = RunMode.ComputeSize, Axis = RequestedAxis.Horizontal, KnownDimensions = known }).Size.Width;
            _oofCount = oofMark;
            known = known with { Width = width };
        }
        var content = compute(this, node, inputs with { RunMode = RunMode.ComputeSize, Axis = RequestedAxis.Both, KnownDimensions = known }).Size;
        _oofCount = oofMark;
        var definite = inputs.KnownDimensionsAreDefinite;
        if (known.Width is { } w)
        {
            known = known with { Height = LayoutMath.Max(w / ratio, content.Height).MaybeClamp(minSize.Height, maxSize.Height).MaybeMax(paddingBorderSum.Height) };
            definite = definite with { Height = true };
        }
        else
        {
            known = known with { Width = LayoutMath.Max(known.Height!.Value * ratio, content.Width).MaybeClamp(minSize.Width, maxSize.Width).MaybeMax(paddingBorderSum.Width) };
            definite = definite with { Width = true };
        }
        return compute(this, node, inputs with { KnownDimensions = known, KnownDimensionsAreDefinite = definite });
    }

    private static Size<float?> MinMaxDefiniteSize(Size<float?> min, Size<float?> max) => new(
        min.Width is { } minW && max.Width is { } maxW && maxW <= minW ? minW : null,
        min.Height is { } minH && max.Height is { } maxH && maxH <= minH ? minH : null);

    private float MeasureChildSize(
        NodeId node,
        Size<float?> knownDimensions,
        Size<float?> parentSize,
        Size<AvailableSpace> availableSpace,
        SizingMode sizingMode,
        AbsoluteAxis axis,
        Line<bool> verticalMarginsAreCollapsible)
    {
        var requested = axis switch
        {
            AbsoluteAxis.Horizontal => RequestedAxis.Horizontal,
            AbsoluteAxis.Vertical => RequestedAxis.Vertical,
            _ => throw new ArgumentOutOfRangeException(nameof(axis)),
        };
        var input = new LayoutInput(RunMode.ComputeSize, sizingMode, requested, knownDimensions, LayoutInput.BothDefinite, parentSize, availableSpace, verticalMarginsAreCollapsible);
        return ComputeChildLayout(node, input).Size.Get(axis);
    }

    private Size<float> MeasureChildSizeBoth(
        NodeId node,
        Size<float?> knownDimensions,
        Size<float?> parentSize,
        Size<AvailableSpace> availableSpace,
        SizingMode sizingMode,
        Line<bool> verticalMarginsAreCollapsible)
    {
        var input = new LayoutInput(RunMode.ComputeSize, sizingMode, RequestedAxis.Both, knownDimensions, LayoutInput.BothDefinite, parentSize, availableSpace, verticalMarginsAreCollapsible);
        return ComputeChildLayout(node, input).Size;
    }

    private LayoutOutput PerformChildLayout(
        NodeId node,
        Size<float?> knownDimensions,
        Size<float?> parentSize,
        Size<AvailableSpace> availableSpace,
        SizingMode sizingMode,
        Line<bool> verticalMarginsAreCollapsible)
    {
        var input = new LayoutInput(RunMode.PerformLayout, sizingMode, RequestedAxis.Both, knownDimensions, LayoutInput.BothDefinite, parentSize, availableSpace, verticalMarginsAreCollapsible);
        return ComputeChildLayout(node, input);
    }

    // TaffyView::compute_child_layout + compute_cached_layout.
    private LayoutOutput ComputeChildLayout(NodeId node, in LayoutInput inputs, bool inheritedBlockContext = false)
    {
        if (inputs.RunMode == RunMode.PerformHiddenLayout)
        {
            _nodes[node.Index].FinalLayout = NodeLayout.WithOrder(0);
            return ComputeHiddenLayout(node);
        }

        if (_nodes[node.Index].Cache.TryGet(inputs, out var cached))
        {
            return cached;
        }

        var oofMark = _oofCount;
        var writes = _layoutWrites;
        var output = ComputeUncachedLayout(node, inputs, inheritedBlockContext);
        if (inputs.RunMode == RunMode.PerformLayout)
        {
            ComputeOofLayout(node, output, oofMark);
        }

        // Candidates collected while only sizing are dropped with the output they came with.
        _oofCount = oofMark;
        ref var cache = ref _nodes[node.Index].Cache;
        cache.Store(inputs, output);

        // Deliberate deviation from Taffy 0.16.1: sizing a node can lay out its descendants for real (a baseline-
        // aligned flex row lays its items out to find their baselines, a block lays out its children), which
        // overwrites the layouts the node's last final layout left in its subtree. Its final-layout entry no longer
        // describes the tree, so drop it and let the parent's final layout run it again. Taffy keeps the entry and
        // leaves descendants with the layout of the last probe (e.g. text wrapped at its min-content width inside a
        // box laid out at its max-content width).
        if (inputs.RunMode == RunMode.ComputeSize && _layoutWrites != writes)
        {
            cache.ClearFinalLayout();
        }

        return output;
    }

    private LayoutOutput ComputeUncachedLayout(NodeId node, in LayoutInput inputs, bool inheritedBlockContext)
    {
        _nodes[node.Index].HiddenLayout = false;
        var display = StyleOf(node).Display;
        var hasChildren = ChildCountOf(node) > 0;
        return (display, hasChildren) switch
        {
            (Display.None, _) => ComputeHiddenLayout(node),
            (Display.Block, true) => ComputeBlockLayout(node, inputs, inheritedBlockContext),
            (Display.Flex, true) => TransfersAnySize(node, inputs)
                ? ComputeWithTransferredAspectRatio(node, inputs, static (tree, n, i) => tree.ComputeFlexboxLayout(n, i))
                : ComputeFlexboxLayout(node, inputs),
            (Display.Grid, true) => TransfersAnySize(node, inputs)
                ? ComputeWithTransferredAspectRatio(node, inputs, static (tree, n, i) => tree.ComputeGridLayout(n, i))
                : ComputeGridLayout(node, inputs),
            (Display.Block or Display.Flex or Display.Grid, false) => ComputeLeafLayout(node, inputs),
            _ => throw new InvalidOperationException("invalid display"),
        };
    }

    private LayoutOutput ComputeHiddenLayout(NodeId node)
    {
        // Clear cache and set zeroed-out layout for the node.
        _nodes[node.Index].Cache.Clear();
        _nodes[node.Index].HiddenLayout = true;
        SetUnroundedLayout(node, NodeLayout.WithOrder(0));
        var count = ChildCountOf(node);
        for (var i = 0; i < count; i++)
        {
            ComputeChildLayout(ChildAt(node, i), LayoutInput.Hidden);
        }

        return LayoutOutput.Hidden;
    }

    // compute_leaf_layout, with the measure function GPUI passes (taffy.rs): the measured first baseline is relative
    // to the content box top.
    private LayoutOutput ComputeLeafLayout(NodeId node, in LayoutInput inputs)
    {
        ref readonly var style = ref StyleOf(node);
        var knownDimensions = inputs.KnownDimensions;
        var parentSize = inputs.ParentSize;
        var runMode = inputs.RunMode;

        // Both horizontal and vertical percentage padding and borders resolve against the container's width.
        var padding = style.Padding.ResolveOrZero(parentSize.Width);
        var border = style.Border.ResolveOrZero(parentSize.Width);
        var paddingBorder = padding.Add(border);
        var pbSum = paddingBorder.SumAxes();
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? pbSum : default;

        // For ContentSize mode, the node's size styles are ignored.
        Size<float?> nodeSize;
        Size<float?> nodeMinSize;
        Size<float?> nodeMaxSize;
        float? aspectRatio;
        switch (inputs.SizingMode)
        {
            case SizingMode.ContentSize:
                nodeSize = knownDimensions;
                nodeMinSize = default;
                nodeMaxSize = default;
                aspectRatio = null;
                break;
            case SizingMode.InherentSize:
                aspectRatio = style.AspectRatio;
                var styleSize = style.Size.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
                nodeMinSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
                nodeMaxSize = style.MaxSize.MaybeResolve(parentSize).MaybeAdd(boxSizingAdjustment);
                nodeSize = knownDimensions.Or(styleSize);
                break;
            default:
                throw new InvalidOperationException("invalid sizing mode");
        }

        // Scrollbar gutters are reserved in the opposite axis to the one that scrolls.
        var scrollbarGutter = LayoutMath.ScrollbarGutter(style);
        var contentBoxInset = paddingBorder with
        {
            Right = paddingBorder.Right + scrollbarGutter.X,
            Bottom = paddingBorder.Bottom + scrollbarGutter.Y,
        };

        var hasStylesPreventingBeingCollapsedThrough = style.Display != Display.Block
            || style.Overflow.X.IsScrollContainer()
            || style.Overflow.Y.IsScrollContainer()
            || style.Position == Position.Absolute
            || padding.Top > 0f
            || padding.Bottom > 0f
            || border.Top > 0f
            || border.Bottom > 0f
            || nodeSize.Height is > 0f
            || nodeMinSize.Height is > 0f;

        // Return early if both width and height are known.
        if (runMode == RunMode.ComputeSize && hasStylesPreventingBeingCollapsedThrough
            && nodeSize.Width is { } fixedWidth && nodeSize.Height is { } fixedHeight)
        {
            var fixedSize = new Size<float>(fixedWidth, fixedHeight)
                .MaybeClamp(nodeMinSize, nodeMaxSize)
                .MaybeMax(pbSum.ToOptions());
            return LayoutOutput.FromOuterSize(fixedSize);
        }

        var availableWidth = (knownDimensions.Width is { } kw ? AvailableSpace.Definite(kw) : inputs.AvailableSpace.Width)
            .MaybeSet(knownDimensions.Width)
            .MaybeSet(nodeSize.Width);
        if (availableWidth.IsDefinite)
        {
            availableWidth = AvailableSpace.Definite(
                availableWidth.Value.MaybeClamp(nodeMinSize.Width, nodeMaxSize.Width) - contentBoxInset.HorizontalSum());
        }

        var availableHeight = (knownDimensions.Height is { } kh ? AvailableSpace.Definite(kh) : inputs.AvailableSpace.Height)
            .MaybeSet(knownDimensions.Height)
            .MaybeSet(nodeSize.Height);
        if (availableHeight.IsDefinite)
        {
            availableHeight = AvailableSpace.Definite(
                availableHeight.Value.MaybeClamp(nodeMinSize.Height, nodeMaxSize.Height) - contentBoxInset.VerticalSum());
        }

        var measureKnown = runMode switch
        {
            RunMode.ComputeSize => knownDimensions,
            RunMode.PerformLayout => default,
            RunMode.PerformHiddenLayout => throw new InvalidOperationException("hidden layout reached the leaf algorithm"),
            _ => throw new InvalidOperationException("invalid run mode"),
        };
        var measureMode = runMode == RunMode.PerformLayout ? LeafMeasureMode.PerformLayout : LeafMeasureMode.ComputeSize;
        var measure = _nodes[node.Index].Measure;
        var measurement = measure is null
            ? new LeafMeasurement(new Size<float>(measureKnown.Width ?? 0f, measureKnown.Height ?? 0f))
            : measure.MeasureLeaf(measureKnown, new Size<AvailableSpace>(availableWidth, availableHeight), measureMode);
        var measuredSize = measurement.Size;

        var clampedSize = knownDimensions
            .Or(nodeSize)
            .UnwrapOr(measuredSize.Add(contentBoxInset.SumAxes()))
            .MaybeClamp(nodeMinSize, nodeMaxSize);
        var size = new Size<float>(
            clampedSize.Width,
            LayoutMath.Max(clampedSize.Height, aspectRatio is { } ratio ? clampedSize.Width / ratio : 0f));
        size = size.MaybeMax(pbSum.ToOptions());

        // Taffy's leaf reports no baselines; GPUI's measure closure (and the fixtures' test measure) add the
        // measured ones, relative to the content box.
        float? firstBaseline = measurement.FirstBaseline is { } first ? padding.Top + border.Top + first : null;
        float? lastBaseline = null;
        if (measurement.LastBaselineFromBottom is { } fromBottom)
        {
            var last = size.Height - padding.Bottom - border.Bottom - fromBottom;
            lastBaseline = firstBaseline is { } f ? LayoutMath.Max(last, f) : last;
        }

        return new LayoutOutput(
            size,
            new Baselines(firstBaseline, lastBaseline),
            default,
            default,
            !hasStylesPreventingBeingCollapsedThrough && size.Height == 0f && measuredSize.Height == 0f,
            null);
    }

    // round_layout: positions are rounded in cumulative coordinates, so rounded children always tile exactly within
    // their rounded parent. Taffy visits out-of-flow children through their containing block's hoisted list; every
    // GPUI node is the containing block of its own absolutely positioned children, so that is the same visit.
    private void RoundLayout(NodeId node, float parentX, float parentY)
    {
        ref var n = ref _nodes[node.Index];
        var u = n.UnroundedLayout;
        var cumulativeX = parentX + u.Location.X;
        var cumulativeY = parentY + u.Location.Y;
        static float R(float v) => LayoutMath.Round(v);

        n.FinalLayout = u with
        {
            Location = new Point<float>(R(cumulativeX) - R(parentX), R(cumulativeY) - R(parentY)),
            Size = new Size<float>(
                R(cumulativeX + u.Size.Width) - R(cumulativeX),
                R(cumulativeY + u.Size.Height) - R(cumulativeY)),
            ScrollbarSize = new Size<float>(R(u.ScrollbarSize.Width), R(u.ScrollbarSize.Height)),
            Border = new Rect<float>(
                R(cumulativeX + u.Border.Left) - R(cumulativeX),
                R(cumulativeX + u.Size.Width) - R(cumulativeX + u.Size.Width - u.Border.Right),
                R(cumulativeY + u.Border.Top) - R(cumulativeY),
                R(cumulativeY + u.Size.Height) - R(cumulativeY + u.Size.Height - u.Border.Bottom)),
            Padding = new Rect<float>(
                R(cumulativeX + u.Padding.Left) - R(cumulativeX),
                R(cumulativeX + u.Size.Width) - R(cumulativeX + u.Size.Width - u.Padding.Right),
                R(cumulativeY + u.Padding.Top) - R(cumulativeY),
                R(cumulativeY + u.Size.Height) - R(cumulativeY + u.Size.Height - u.Padding.Bottom)),
        };

        var count = n.ChildCount;
        for (var i = 0; i < count; i++)
        {
            RoundLayout(ChildAt(node, i), cumulativeX, cumulativeY);
        }
    }
}
