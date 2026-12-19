namespace Gpui.Layout;

// Port of taffy/src/compute/mod.rs, compute/leaf.rs and the dispatch in tree/taffy_tree.rs (Taffy 0.9.2).
public sealed partial class LayoutTree
{
    private void ComputeRootLayout(NodeId root, Size<AvailableSpace> availableSpace)
    {
        Size<float?> knownDimensions = default;
        var parentSize = availableSpace.ToOptions();
        ref readonly var style = ref StyleOf(root);

        if (style.Display == Display.Block)
        {
            var aspectRatio = style.AspectRatio;
            var margin = style.Margin.ResolveOrZero(parentSize.Width);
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
            var availableSpaceBasedSize = new Size<float?>(availableSpace.Width.AsOption().MaybeSub(margin.HorizontalSum()), null);
            knownDimensions = knownDimensions
                .Or(minMaxDefiniteSize)
                .Or(clampedStyleSize)
                .Or(availableSpaceBasedSize)
                .MaybeMax(paddingBorderSize);
        }

        var output = PerformChildLayout(root, knownDimensions, parentSize, availableSpace, SizingMode.InherentSize, default);

        style = ref StyleOf(root);
        var rootPadding = style.Padding.ResolveOrZero(parentSize.Width);
        var rootBorder = style.Border.ResolveOrZero(parentSize.Width);
        var rootMargin = style.Margin.ResolveOrZero(parentSize.Width);
        SetUnroundedLayout(root, new NodeLayout
        {
            Order = 0,
            Location = default,
            Size = output.Size,
            ContentSize = output.ContentSize,
            ScrollbarSize = LayoutMath.ScrollbarSize(style.Overflow, style.ScrollbarWidth),
            Padding = rootPadding,
            Border = rootBorder,
            Margin = rootMargin,
        });
    }

    /// <summary>The size given by a min-size that is at least the max-size, per axis.</summary>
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
        var input = new LayoutInput(RunMode.ComputeSize, sizingMode, requested, knownDimensions, parentSize, availableSpace, verticalMarginsAreCollapsible);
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
        var input = new LayoutInput(RunMode.ComputeSize, sizingMode, RequestedAxis.Both, knownDimensions, parentSize, availableSpace, verticalMarginsAreCollapsible);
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
        var input = new LayoutInput(RunMode.PerformLayout, sizingMode, RequestedAxis.Both, knownDimensions, parentSize, availableSpace, verticalMarginsAreCollapsible);
        return ComputeChildLayout(node, input);
    }

    private LayoutOutput ComputeChildLayout(NodeId node, in LayoutInput inputs)
    {
        if (inputs.RunMode == RunMode.PerformHiddenLayout)
        {
            return ComputeHiddenLayout(node);
        }

        if (_nodes[node.Index].Cache.TryGet(inputs, out var cached))
        {
            return cached;
        }

        ref var entry = ref _nodes[node.Index];
        if (entry.ChildCount > 0)
        {
            InvalidateFinalLayoutsAbove(node, inputs.RunMode);
        }

        var previousMode = entry.ActiveMode;
        entry.ActiveMode = inputs.RunMode == RunMode.PerformLayout ? ActiveRunMode.PerformLayout : ActiveRunMode.ComputeSize;
        var output = ComputeUncachedLayout(node, inputs);
        entry = ref _nodes[node.Index];
        entry.ActiveMode = previousMode;
        entry.Cache.Store(inputs, output);
        return output;
    }

    /// <summary>
    /// Laying out a node with children writes the layouts of its subtree. Unlike Taffy 0.16, whose algorithms
    /// defer child layouts while only sizing a node, the 0.9.2 algorithms ported here also write them while
    /// sizing (block containers lay their children out to measure them). A final layout cached for the node, or
    /// for an ancestor that is only being sized, would then be served without laying the subtree out again,
    /// leaving those layouts behind; this drops those entries. Ancestors that are performing their final layout
    /// place the subtree again themselves, and so do theirs.
    /// </summary>
    private void InvalidateFinalLayoutsAbove(NodeId node, RunMode runMode)
    {
        if (runMode == RunMode.ComputeSize)
        {
            _nodes[node.Index].Cache.ClearFinalLayout();
        }

        var index = _nodes[node.Index].Parent;
        while (index != NoParent)
        {
            ref var ancestor = ref _nodes[index];
            if (ancestor.ActiveMode == ActiveRunMode.PerformLayout)
            {
                break;
            }

            ancestor.Cache.ClearFinalLayout();
            index = ancestor.Parent;
        }
    }

    private LayoutOutput ComputeUncachedLayout(NodeId node, in LayoutInput inputs)
    {
        _nodes[node.Index].HiddenLayout = false;
        var display = StyleOf(node).Display;
        var hasChildren = ChildCountOf(node) > 0;
        if (!hasChildren)
        {
            return display switch
            {
                Display.None => ComputeHiddenLayout(node),
                Display.Block or Display.Flex or Display.Grid => ComputeLeafLayout(node, inputs),
                _ => throw new InvalidOperationException("invalid display"),
            };
        }

        return display switch
        {
            Display.None => ComputeHiddenLayout(node),
            Display.Block => ComputeBlockLayout(node, inputs),
            Display.Flex => ComputeFlexboxLayout(node, inputs),
            Display.Grid => ComputeGridLayout(node, inputs),
            _ => throw new InvalidOperationException("invalid display"),
        };
    }

    private LayoutOutput ComputeHiddenLayout(NodeId node)
    {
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

    private LayoutOutput ComputeLeafLayout(NodeId node, in LayoutInput inputs)
    {
        ref readonly var style = ref StyleOf(node);
        var knownDimensions = inputs.KnownDimensions;
        var parentSize = inputs.ParentSize;
        var runMode = inputs.RunMode;

        var margin = style.Margin.ResolveOrZero(parentSize.Width);
        var padding = style.Padding.ResolveOrZero(parentSize.Width);
        var border = style.Border.ResolveOrZero(parentSize.Width);
        var paddingBorder = padding.Add(border);
        var pbSum = paddingBorder.SumAxes();
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? pbSum : default;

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

        if (runMode == RunMode.ComputeSize && hasStylesPreventingBeingCollapsedThrough
            && nodeSize.Width is { } fixedWidth && nodeSize.Height is { } fixedHeight)
        {
            var fixedSize = new Size<float>(fixedWidth, fixedHeight)
                .MaybeClamp(nodeMinSize, nodeMaxSize)
                .MaybeMax(pbSum.ToOptions());
            return LayoutOutput.FromOuterSize(fixedSize);
        }

        var availableWidth = (knownDimensions.Width is { } kw ? AvailableSpace.Definite(kw) : inputs.AvailableSpace.Width)
            .MaybeSub(margin.HorizontalSum())
            .MaybeSet(knownDimensions.Width)
            .MaybeSet(nodeSize.Width);
        if (availableWidth.IsDefinite)
        {
            availableWidth = AvailableSpace.Definite(
                availableWidth.Value.MaybeClamp(nodeMinSize.Width, nodeMaxSize.Width) - contentBoxInset.HorizontalSum());
        }

        var availableHeight = (knownDimensions.Height is { } kh ? AvailableSpace.Definite(kh) : inputs.AvailableSpace.Height)
            .MaybeSub(margin.VerticalSum())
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

        // GPUI: the measured baseline is relative to the content box top.
        Point<float?> baselines = measurement.FirstBaseline is { } baseline
            ? new(null, padding.Top + border.Top + baseline)
            : default;

        return new LayoutOutput(
            size,
            measuredSize.Add(padding.SumAxes()),
            baselines,
            default,
            default,
            !hasStylesPreventingBeingCollapsedThrough && size.Height == 0f && measuredSize.Height == 0f);
    }

    private void RoundLayout(NodeId node, float cumulativeX, float cumulativeY)
    {
        ref var n = ref _nodes[node.Index];
        var u = n.UnroundedLayout;
        cumulativeX += u.Location.X;
        cumulativeY += u.Location.Y;
        static float R(float v) => LayoutMath.Round(v);

        n.FinalLayout = u with
        {
            Location = new Point<float>(R(u.Location.X), R(u.Location.Y)),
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
            ContentSize = new Size<float>(
                R(cumulativeX + u.ContentSize.Width) - R(cumulativeX),
                R(cumulativeY + u.ContentSize.Height) - R(cumulativeY)),
        };

        var count = n.ChildCount;
        for (var i = 0; i < count; i++)
        {
            RoundLayout(ChildAt(node, i), cumulativeX, cumulativeY);
        }
    }
}
