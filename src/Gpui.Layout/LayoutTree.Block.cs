using System.Buffers;

namespace Gpui.Layout;

// Port of taffy/src/compute/block.rs (Taffy 0.9.2): CSS block layout with vertical margin collapsing.
// Not ported: tables (`is_table`), `text-align` legacy alignment of block children (GPUI never sets it), floats.
public sealed partial class LayoutTree
{
    private struct BlockItem
    {
        public NodeId NodeId;
        public int Order;
        public Size<float?> Size;
        public Size<float?> MinSize;
        public Size<float?> MaxSize;
        public Point<Overflow> Overflow;
        public float ScrollbarWidth;
        public Position Position;
        public Rect<LengthPercentageAuto> Inset;
        public Rect<LengthPercentageAuto> Margin;
        public Rect<float> Padding;
        public Rect<float> Border;
        public Size<float> PaddingBorderSum;
        public Size<float> ComputedSize;
        public Point<float> StaticPosition;
        public bool CanBeCollapsedThrough;
    }

    private LayoutOutput ComputeBlockLayout(NodeId node, in LayoutInput inputs)
    {
        ref readonly var style = ref StyleOf(node);
        var parentSize = inputs.ParentSize;
        var aspectRatio = style.AspectRatio;
        var padding = style.Padding.ResolveOrZero(parentSize.Width);
        var border = style.Border.ResolveOrZero(parentSize.Width);
        var paddingBorderSize = padding.Add(border).SumAxes();
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;

        var minSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var maxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var clampedStyleSize = inputs.SizingMode == SizingMode.InherentSize
            ? style.Size.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment).MaybeClamp(minSize, maxSize)
            : default;

        // If both min and max in a given axis are set and max <= min then this determines the size in that axis.
        var minMaxDefiniteSize = MinMaxDefiniteSize(minSize, maxSize);
        var styledBasedKnownDimensions = inputs.KnownDimensions
            .Or(minMaxDefiniteSize)
            .Or(clampedStyleSize)
            .MaybeMax(paddingBorderSize);

        // Short-circuit layout if the container's size is fully determined and only its size is requested.
        if (inputs.RunMode == RunMode.ComputeSize
            && styledBasedKnownDimensions.Width is { } w && styledBasedKnownDimensions.Height is { } h)
        {
            return LayoutOutput.FromOuterSize(new Size<float>(w, h));
        }

        return ComputeBlockInner(node, inputs with { KnownDimensions = styledBasedKnownDimensions });
    }

    private LayoutOutput ComputeBlockInner(NodeId node, in LayoutInput inputs)
    {
        var knownDimensions = inputs.KnownDimensions;
        var parentSize = inputs.ParentSize;
        var availableSpace = inputs.AvailableSpace;
        var runMode = inputs.RunMode;
        var verticalMarginsAreCollapsible = inputs.VerticalMarginsAreCollapsible;

        ref readonly var style = ref StyleOf(node);
        var rawPadding = style.Padding;
        var rawBorder = style.Border;
        var rawMargin = style.Margin;
        var aspectRatio = style.AspectRatio;
        var padding = rawPadding.ResolveOrZero(parentSize.Width);
        var border = rawBorder.ResolveOrZero(parentSize.Width);

        // Scrollbars are reserved at the right and bottom.
        var gutter = LayoutMath.ScrollbarGutter(style);
        var scrollbarGutter = new Rect<float>(0f, gutter.X, 0f, gutter.Y);

        var paddingBorder = padding.Add(border);
        var paddingBorderSize = paddingBorder.SumAxes();
        var contentBoxInset = paddingBorder.Add(scrollbarGutter);
        var containerContentBoxSize = knownDimensions.MaybeSub(contentBoxInset.SumAxes());

        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;
        var size = style.Size.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var minSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var maxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);

        // Determine margin collapsing behaviour.
        var isScroll = style.Overflow.X.IsScrollContainer() || style.Overflow.Y.IsScrollContainer();
        var ownMarginsCollapseWithChildren = new Line<bool>(
            verticalMarginsAreCollapsible.Start
                && !isScroll
                && style.Position == Position.Relative
                && padding.Top == 0f
                && border.Top == 0f,
            verticalMarginsAreCollapsible.End
                && !isScroll
                && style.Position == Position.Relative
                && padding.Bottom == 0f
                && border.Bottom == 0f
                && size.Height is null);
        var hasStylesPreventingBeingCollapsedThrough = style.Display != Display.Block
            || isScroll
            || style.Position == Position.Absolute
            || padding.Top > 0f
            || padding.Bottom > 0f
            || border.Top > 0f
            || border.Bottom > 0f
            || size.Height is > 0f
            || minSize.Height is > 0f;

        var childCount = ChildCountOf(node);
        var itemArray = ArrayPool<BlockItem>.Shared.Rent(Math.Max(childCount, 1));
        try
        {
            // 1. Generate items.
            var items = itemArray.AsSpan(0, GenerateBlockItems(node, containerContentBoxSize, itemArray));

            // 2. Compute container width.
            var containerOuterWidth = knownDimensions.Width ?? ContentBasedOuterWidth(items, availableSpace, contentBoxInset, minSize, maxSize, paddingBorderSize);

            // Short-circuit if computing size and both dimensions are known.
            if (runMode == RunMode.ComputeSize && knownDimensions.Height is { } knownOuterHeight)
            {
                return LayoutOutput.FromOuterSize(new Size<float>(containerOuterWidth, knownOuterHeight));
            }

            // 3. Perform final item layout and return content height.
            // Percentage padding and borders resolve against the containing block's width, not the
            // box's own (Taffy 0.16's fix, which GPUI uses); the box's width is the fallback at the root.
            var percentageResolutionWidth = parentSize.Width ?? containerOuterWidth;
            var resolvedPadding = rawPadding.ResolveOrZero((float?)percentageResolutionWidth);
            var resolvedBorder = rawBorder.ResolveOrZero((float?)percentageResolutionWidth);
            var resolvedContentBoxInset = resolvedPadding.Add(resolvedBorder).Add(scrollbarGutter);
            var (inflowContentSize, intrinsicOuterHeight, firstChildTopMarginSet, lastChildBottomMarginSet) =
                PerformFinalLayoutOnInFlowChildren(items, containerOuterWidth, contentBoxInset, resolvedContentBoxInset, ownMarginsCollapseWithChildren);

            var containerOuterHeight = (knownDimensions.Height ?? intrinsicOuterHeight.MaybeClamp(minSize.Height, maxSize.Height))
                .MaybeMax(paddingBorderSize.Height);
            var finalOuterSize = new Size<float>(containerOuterWidth, containerOuterHeight);

            // Short-circuit if computing size.
            if (runMode == RunMode.ComputeSize)
            {
                return LayoutOutput.FromOuterSize(finalOuterSize);
            }

            // 4. Layout absolutely positioned children.
            var absolutePositionInset = resolvedBorder.Add(scrollbarGutter);
            var absolutePositionArea = finalOuterSize.Sub(absolutePositionInset.SumAxes());
            var absolutePositionOffset = new Point<float>(absolutePositionInset.Left, absolutePositionInset.Top);
            var absoluteContentSize = PerformBlockAbsoluteLayout(items, absolutePositionArea, absolutePositionOffset);

            // 5. Perform hidden layout on hidden children.
            for (var order = 0; order < childCount; order++)
            {
                var child = ChildAt(node, order);
                if (StyleOf(child).Display == Display.None)
                {
                    SetUnroundedLayout(child, NodeLayout.WithOrder(order));
                    PerformChildLayout(child, default, default, LayoutSize.MaxContent, SizingMode.InherentSize, default);
                }
            }

            // 7. Determine whether this node can be collapsed through.
            var allInFlowChildrenCanBeCollapsedThrough = true;
            foreach (ref readonly var item in items)
            {
                if (item.Position != Position.Absolute && !item.CanBeCollapsedThrough)
                {
                    allInFlowChildrenCanBeCollapsedThrough = false;
                    break;
                }
            }

            var canBeCollapsedThrough = !hasStylesPreventingBeingCollapsedThrough && allInFlowChildrenCanBeCollapsedThrough;

            var topMargin = ownMarginsCollapseWithChildren.Start
                ? firstChildTopMarginSet
                : CollapsibleMarginSet.FromMargin(rawMargin.Top.ResolveOrZero(parentSize.Width));
            var bottomMargin = ownMarginsCollapseWithChildren.End
                ? lastChildBottomMarginSet
                : CollapsibleMarginSet.FromMargin(rawMargin.Bottom.ResolveOrZero(parentSize.Width));

            return new LayoutOutput(
                finalOuterSize,
                inflowContentSize.F32Max(absoluteContentSize),
                default,
                topMargin,
                bottomMargin,
                canBeCollapsedThrough);
        }
        finally
        {
            ArrayPool<BlockItem>.Shared.Return(itemArray);
        }
    }

    private float ContentBasedOuterWidth(
        Span<BlockItem> items,
        Size<AvailableSpace> availableSpace,
        Rect<float> contentBoxInset,
        Size<float?> minSize,
        Size<float?> maxSize,
        Size<float> paddingBorderSize)
    {
        var availableWidth = availableSpace.Width.MaybeSub(contentBoxInset.HorizontalSum());
        var intrinsicWidth = DetermineContentBasedContainerWidth(items, availableWidth) + contentBoxInset.HorizontalSum();
        return intrinsicWidth.MaybeClamp(minSize.Width, maxSize.Width).MaybeMax(paddingBorderSize.Width);
    }

    private int GenerateBlockItems(NodeId node, Size<float?> nodeInnerSize, BlockItem[] items)
    {
        var count = 0;
        var childCount = ChildCountOf(node);
        for (var i = 0; i < childCount; i++)
        {
            var child = ChildAt(node, i);
            ref readonly var childStyle = ref StyleOf(child);
            if (childStyle.Display == Display.None)
            {
                continue;
            }

            var aspectRatio = childStyle.AspectRatio;
            var padding = childStyle.Padding.ResolveOrZero(nodeInnerSize.Width);
            var border = childStyle.Border.ResolveOrZero(nodeInnerSize.Width);
            var pbSum = padding.Add(border).SumAxes();
            var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox ? pbSum : default;

            items[count] = new BlockItem
            {
                NodeId = child,
                Order = count,
                Size = childStyle.Size.MaybeResolve(nodeInnerSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
                MinSize = childStyle.MinSize.MaybeResolve(nodeInnerSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
                MaxSize = childStyle.MaxSize.MaybeResolve(nodeInnerSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
                Overflow = childStyle.Overflow,
                ScrollbarWidth = childStyle.ScrollbarWidth,
                Position = childStyle.Position,
                Inset = childStyle.Inset,
                Margin = childStyle.Margin,
                Padding = padding,
                Border = border,
                PaddingBorderSum = pbSum,
            };
            count++;
        }

        return count;
    }

    private float DetermineContentBasedContainerWidth(ReadOnlySpan<BlockItem> items, AvailableSpace availableWidth)
    {
        var availableSpace = new Size<AvailableSpace>(availableWidth, AvailableSpace.MinContent);
        var maxChildWidth = 0f;
        foreach (ref readonly var item in items)
        {
            if (item.Position == Position.Absolute)
            {
                continue;
            }

            var knownDimensions = item.Size.MaybeClamp(item.MinSize, item.MaxSize);
            float width;
            if (knownDimensions.Width is { } knownWidth)
            {
                width = knownWidth;
            }
            else
            {
                var itemXMarginSum = item.Margin.ResolveOrZero(availableSpace.Width.AsOption()).HorizontalSum();
                var output = PerformChildLayout(
                    item.NodeId,
                    knownDimensions,
                    default,
                    availableSpace with { Width = availableSpace.Width.MaybeSub(itemXMarginSum) },
                    SizingMode.InherentSize,
                    new Line<bool>(true, true));
                width = output.Size.Width + itemXMarginSum;
            }

            width = LayoutMath.Max(width, item.PaddingBorderSum.Width);
            maxChildWidth = LayoutMath.Max(maxChildWidth, width);
        }

        return maxChildWidth;
    }

    private (Size<float> InflowContentSize, float ContentHeight, CollapsibleMarginSet FirstChildTopMarginSet, CollapsibleMarginSet LastChildBottomMarginSet)
        PerformFinalLayoutOnInFlowChildren(
            Span<BlockItem> items,
            float containerOuterWidth,
            Rect<float> contentBoxInset,
            Rect<float> resolvedContentBoxInset,
            Line<bool> ownMarginsCollapseWithChildren)
    {
        // Resolve container inner width.
        var containerInnerWidth = containerOuterWidth - contentBoxInset.HorizontalSum();
        var parentSize = new Size<float?>(containerOuterWidth, null);
        var availableSpace = new Size<AvailableSpace>(AvailableSpace.Definite(containerInnerWidth), AvailableSpace.MinContent);

        var inflowContentSize = default(Size<float>);
        var committedYOffset = resolvedContentBoxInset.Top;
        var yOffsetForAbsolute = resolvedContentBoxInset.Top;
        var firstChildTopMarginSet = CollapsibleMarginSet.Zero;
        var activeCollapsibleMarginSet = CollapsibleMarginSet.Zero;
        var isCollapsingWithFirstMarginSet = true;

        foreach (ref var item in items)
        {
            if (item.Position == Position.Absolute)
            {
                item.StaticPosition = new Point<float>(resolvedContentBoxInset.Left, yOffsetForAbsolute);
                continue;
            }

            var itemMargin = item.Margin.ResolveToOption(containerOuterWidth);
            var itemNonAutoMargin = new Rect<float>(itemMargin.Left ?? 0f, itemMargin.Right ?? 0f, itemMargin.Top ?? 0f, itemMargin.Bottom ?? 0f);
            var itemNonAutoXMarginSum = itemNonAutoMargin.HorizontalSum();
            var knownDimensions = new Size<float?>(
                    (item.Size.Width ?? (containerInnerWidth - itemNonAutoXMarginSum)).MaybeClamp(item.MinSize.Width, item.MaxSize.Width),
                    item.Size.Height)
                .MaybeClamp(item.MinSize, item.MaxSize);

            var itemLayout = PerformChildLayout(
                item.NodeId,
                knownDimensions,
                parentSize,
                availableSpace with { Width = availableSpace.Width.MaybeSub(itemNonAutoXMarginSum) },
                SizingMode.InherentSize,
                new Line<bool>(true, true));
            var finalSize = itemLayout.Size;

            var topMarginSet = itemLayout.TopMargin.CollapseWithMargin(itemMargin.Top ?? 0f);
            var bottomMarginSet = itemLayout.BottomMargin.CollapseWithMargin(itemMargin.Bottom ?? 0f);

            // Expand auto margins to fill available space.
            // Note: Vertical auto-margins for relatively positioned block items simply resolve to 0.
            var freeXSpace = LayoutMath.Max(0f, containerInnerWidth - finalSize.Width - itemNonAutoXMarginSum);
            var autoMarginCount = (itemMargin.Left is null ? 1 : 0) + (itemMargin.Right is null ? 1 : 0);
            var xAxisAutoMarginSize = autoMarginCount > 0 ? freeXSpace / autoMarginCount : 0f;
            var resolvedMargin = new Rect<float>(
                itemMargin.Left ?? xAxisAutoMarginSize,
                itemMargin.Right ?? xAxisAutoMarginSize,
                topMarginSet.Resolve(),
                bottomMarginSet.Resolve());

            // Resolve item inset.
            var inset = new Rect<float?>(
                item.Inset.Left.MaybeResolve(containerInnerWidth),
                item.Inset.Right.MaybeResolve(containerInnerWidth),
                item.Inset.Top.MaybeResolve(0f),
                item.Inset.Bottom.MaybeResolve(0f));
            var insetOffset = new Point<float>(
                (inset.Left ?? -inset.Right) ?? 0f,
                (inset.Top ?? -inset.Bottom) ?? 0f);

            var yMarginOffset = isCollapsingWithFirstMarginSet && ownMarginsCollapseWithChildren.Start
                ? 0f
                : activeCollapsibleMarginSet.CollapseWithMargin(resolvedMargin.Top).Resolve();

            item.ComputedSize = itemLayout.Size;
            item.CanBeCollapsedThrough = itemLayout.MarginsCanCollapseThrough;
            item.StaticPosition = new Point<float>(resolvedContentBoxInset.Left, committedYOffset + activeCollapsibleMarginSet.Resolve());
            var location = new Point<float>(
                resolvedContentBoxInset.Left + insetOffset.X + resolvedMargin.Left,
                committedYOffset + insetOffset.Y + yMarginOffset);

            SetUnroundedLayout(item.NodeId, new NodeLayout
            {
                Order = item.Order,
                Size = itemLayout.Size,
                ContentSize = itemLayout.ContentSize,
                ScrollbarSize = LayoutMath.ScrollbarSize(item.Overflow, item.ScrollbarWidth),
                Location = location,
                Padding = item.Padding,
                Border = item.Border,
                Margin = resolvedMargin,
            });

            inflowContentSize = inflowContentSize.F32Max(ContentSizeContribution(location, finalSize, itemLayout.ContentSize, item.Overflow));

            // Update first_child_top_margin_set.
            if (isCollapsingWithFirstMarginSet)
            {
                if (item.CanBeCollapsedThrough)
                {
                    firstChildTopMarginSet = firstChildTopMarginSet.CollapseWithSet(topMarginSet).CollapseWithSet(bottomMarginSet);
                }
                else
                {
                    firstChildTopMarginSet = firstChildTopMarginSet.CollapseWithSet(topMarginSet);
                    isCollapsingWithFirstMarginSet = false;
                }
            }

            // Update active_collapsible_margin_set.
            if (item.CanBeCollapsedThrough)
            {
                activeCollapsibleMarginSet = activeCollapsibleMarginSet.CollapseWithSet(topMarginSet).CollapseWithSet(bottomMarginSet);
                yOffsetForAbsolute = committedYOffset + itemLayout.Size.Height + yMarginOffset;
            }
            else
            {
                committedYOffset += itemLayout.Size.Height + yMarginOffset;
                activeCollapsibleMarginSet = bottomMarginSet;
                yOffsetForAbsolute = committedYOffset + activeCollapsibleMarginSet.Resolve();
            }
        }

        var lastChildBottomMarginSet = activeCollapsibleMarginSet;
        var bottomYMarginOffset = ownMarginsCollapseWithChildren.End ? 0f : lastChildBottomMarginSet.Resolve();

        committedYOffset += resolvedContentBoxInset.Bottom + bottomYMarginOffset;
        var contentHeight = LayoutMath.Max(0f, committedYOffset);
        return (inflowContentSize, contentHeight, firstChildTopMarginSet, lastChildBottomMarginSet);
    }

    private Size<float> PerformBlockAbsoluteLayout(ReadOnlySpan<BlockItem> items, Size<float> areaSize, Point<float> areaOffset)
    {
        var areaWidth = areaSize.Width;
        var areaHeight = areaSize.Height;
        var absoluteContentSize = default(Size<float>);

        foreach (ref readonly var item in items)
        {
            if (item.Position != Position.Absolute)
            {
                continue;
            }

            ref readonly var childStyle = ref StyleOf(item.NodeId);

            // Skip items that are display:none or are not position:absolute.
            if (childStyle.Display == Display.None || childStyle.Position != Position.Absolute)
            {
                continue;
            }

            var aspectRatio = childStyle.AspectRatio;
            var margin = childStyle.Margin.ResolveToOption(areaWidth);
            var padding = childStyle.Padding.ResolveOrZero((float?)areaWidth);
            var border = childStyle.Border.ResolveOrZero((float?)areaWidth);
            var paddingBorderSum = padding.Add(border).SumAxes();
            var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox ? paddingBorderSum : default;

            // Resolve inset.
            var left = childStyle.Inset.Left.MaybeResolve(areaWidth);
            var right = childStyle.Inset.Right.MaybeResolve(areaWidth);
            var top = childStyle.Inset.Top.MaybeResolve(areaHeight);
            var bottom = childStyle.Inset.Bottom.MaybeResolve(areaHeight);

            // Compute known dimensions from min/max/inherent size styles.
            var area = areaSize.ToOptions();
            var styleSize = childStyle.Size.MaybeResolve(area).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
            var minSize = childStyle.MinSize.MaybeResolve(area)
                .MaybeApplyAspectRatio(aspectRatio)
                .MaybeAdd(boxSizingAdjustment)
                .Or(paddingBorderSum.ToOptions())
                .MaybeMax(paddingBorderSum);
            var maxSize = childStyle.MaxSize.MaybeResolve(area).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
            var knownDimensions = styleSize.MaybeClamp(minSize, maxSize);

            // Fill in width from left/right and reapply aspect ratio.
            if (knownDimensions.Width is null && left is { } l && right is { } r)
            {
                var newWidthRaw = areaWidth.MaybeSub(margin.Left).MaybeSub(margin.Right) - l - r;
                knownDimensions = knownDimensions with { Width = LayoutMath.Max(newWidthRaw, 0f) };
                knownDimensions = knownDimensions.MaybeApplyAspectRatio(aspectRatio).MaybeClamp(minSize, maxSize);
            }

            // Fill in height from top/bottom and reapply aspect ratio.
            if (knownDimensions.Height is null && top is { } t && bottom is { } b)
            {
                var newHeightRaw = areaHeight.MaybeSub(margin.Top).MaybeSub(margin.Bottom) - t - b;
                knownDimensions = knownDimensions with { Height = LayoutMath.Max(newHeightRaw, 0f) };
                knownDimensions = knownDimensions.MaybeApplyAspectRatio(aspectRatio).MaybeClamp(minSize, maxSize);
            }

            var childAvailable = new Size<AvailableSpace>(
                AvailableSpace.Definite(areaWidth.MaybeClamp(minSize.Width, maxSize.Width)),
                AvailableSpace.Definite(areaHeight.MaybeClamp(minSize.Height, maxSize.Height)));
            var measuredSize = MeasureChildSizeBoth(item.NodeId, knownDimensions, area, childAvailable, SizingMode.ContentSize, default);
            var finalSize = knownDimensions.UnwrapOr(measuredSize).MaybeClamp(minSize, maxSize);

            var layoutOutput = PerformChildLayout(item.NodeId, finalSize.ToOptions(), area, childAvailable, SizingMode.ContentSize, default);

            // As Taffy 0.9.2, which reads the left margin for the bottom edge here.
            var nonAutoMargin = new Rect<float>(
                left is not null ? margin.Left ?? 0f : 0f,
                right is not null ? margin.Right ?? 0f : 0f,
                top is not null ? margin.Top ?? 0f : 0f,
                bottom is not null ? margin.Left ?? 0f : 0f);

            // Expand auto margins to fill available space.
            // https://www.w3.org/TR/CSS21/visudet.html#abs-non-replaced-width
            var absoluteAutoMarginSpace = new Point<float>(
                right is { } rr ? areaSize.Width - rr - (left ?? 0f) : finalSize.Width,
                bottom is { } bb ? areaSize.Height - bb - (top ?? 0f) : finalSize.Height);
            var freeSpace = new Size<float>(
                absoluteAutoMarginSpace.X - finalSize.Width - nonAutoMargin.HorizontalSum(),
                absoluteAutoMarginSpace.Y - finalSize.Height - nonAutoMargin.VerticalSum());

            var autoMarginWidthCount = (margin.Left is null ? 1 : 0) + (margin.Right is null ? 1 : 0);
            var autoMarginWidth = autoMarginWidthCount == 2 && (styleSize.Width is null || styleSize.Width.Value >= freeSpace.Width)
                ? 0f
                : autoMarginWidthCount > 0 ? freeSpace.Width / autoMarginWidthCount : 0f;
            var autoMarginHeightCount = (margin.Top is null ? 1 : 0) + (margin.Bottom is null ? 1 : 0);
            var autoMarginHeight = autoMarginHeightCount == 2 && (styleSize.Height is null || styleSize.Height.Value >= freeSpace.Height)
                ? 0f
                : autoMarginHeightCount > 0 ? freeSpace.Height / autoMarginHeightCount : 0f;

            var resolvedMargin = new Rect<float>(
                margin.Left ?? autoMarginWidth,
                margin.Right ?? autoMarginWidth,
                margin.Top ?? autoMarginHeight,
                margin.Bottom ?? autoMarginHeight);

            var x = left is { } lx
                ? lx + resolvedMargin.Left
                : right is { } rx ? areaSize.Width - finalSize.Width - rx - resolvedMargin.Right : (float?)null;
            var y = top is { } ty
                ? ty + resolvedMargin.Top
                : bottom is { } by ? areaSize.Height - finalSize.Height - by - resolvedMargin.Bottom : (float?)null;
            var location = new Point<float>(
                x is { } xv ? xv + areaOffset.X : item.StaticPosition.X + resolvedMargin.Left,
                y is { } yv ? yv + areaOffset.Y : item.StaticPosition.Y + resolvedMargin.Top);

            SetUnroundedLayout(item.NodeId, new NodeLayout
            {
                Order = item.Order,
                Size = finalSize,
                ContentSize = layoutOutput.ContentSize,
                ScrollbarSize = LayoutMath.ScrollbarSize(item.Overflow, item.ScrollbarWidth),
                Location = location,
                Padding = padding,
                Border = border,
                Margin = resolvedMargin,
            });

            absoluteContentSize = absoluteContentSize.F32Max(ContentSizeContribution(location, finalSize, layoutOutput.ContentSize, item.Overflow));
        }

        return absoluteContentSize;
    }
}
