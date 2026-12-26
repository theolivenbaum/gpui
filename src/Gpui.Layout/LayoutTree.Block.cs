using System.Buffers;

namespace Gpui.Layout;

// Port of taffy/src/compute/block.rs (Taffy 0.16.1, without float_layout and content_size, which GPUI does not
// enable): CSS block layout with vertical margin collapsing. Child layouts are deferred (held in BlockItem.FinalLayout)
// and only committed to the tree when the container performs its final layout. Without floats a block formatting
// context only records whether a box is its root, so the BlockContext Taffy threads through same-BFC children is the
// inheritedBlockContext flag here. GPUI's styles have no tables, replaced elements, contain, text-align, direction,
// sizing keywords or safe alignment, so the code paths for those are left out.
public sealed partial class LayoutTree
{
    private readonly ScratchStack<BlockItem> _blockItemScratch = new(32);

    private struct BlockItem
    {
        public NodeId NodeId;
        public int Order;
        public bool IsInSameBfc;
        public Size<Dimension> SizeStyle;
        public Size<float?> Size;
        public Size<float?> MinSize;
        public Size<float?> MaxSize;
        public Point<Overflow> Overflow;
        public float ScrollbarWidth;
        public Position Position;
        public AlignItemsKeyword? AlignSelf;
        public AlignItemsKeyword? JustifySelf;
        public Rect<LengthPercentageAuto> Inset;
        public Rect<LengthPercentageAuto> Margin;
        public Rect<float> Padding;
        public Rect<float> Border;
        public Size<float> PaddingBorderSum;
        public Size<float> ComputedSize;
        public Point<float> StaticPosition;
        public bool CanBeCollapsedThrough;
        public bool HasFinalLayout;
        public NodeLayout FinalLayout;
    }

    private LayoutOutput ComputeBlockLayout(NodeId node, in LayoutInput inputs, bool inheritedBlockContext)
    {
        ref readonly var style = ref StyleOf(node);
        var parentSize = inputs.ParentSize;
        var isScrollContainer = style.Overflow.X.IsScrollContainer() || style.Overflow.Y.IsScrollContainer();
        // css-align-3 §5.1.1: a non-normal align-content makes a block container establish an independent formatting
        // context (https://drafts.csswg.org/css-align-3/#distribution-block).
        var establishesNewBfc = isScrollContainer || style.AlignContent is not null;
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

        // Short-circuit layout if the container's size is fully determined by the container's size and the run mode
        // is ComputeSize (and thus the container's size is all that we're interested in).
        if (inputs.RunMode == RunMode.ComputeSize)
        {
            if (styledBasedKnownDimensions.Width is { } w && styledBasedKnownDimensions.Height is { } h)
            {
                return LayoutOutput.FromOuterSize(new Size<float>(w, h));
            }

            // We can also short-circuit if the width is known and only the width has been requested.
            if (inputs.Axis == RequestedAxis.Horizontal && styledBasedKnownDimensions.Width is { } width)
            {
                return LayoutOutput.FromOuterSize(new Size<float>(width, 0f));
            }
        }

        // Use the inherited block formatting context, or else create a new one.
        var isBfcRoot = !inheritedBlockContext || establishesNewBfc;
        return ComputeBlockInner(node, inputs with { KnownDimensions = styledBasedKnownDimensions }, isBfcRoot);
    }

    private LayoutOutput ComputeBlockInner(NodeId node, in LayoutInput inputs, bool isBfcRoot)
    {
        ref readonly var style = ref StyleOf(node);
        var parentSize = inputs.ParentSize;
        var rawPadding = style.Padding;
        var rawBorder = style.Border;
        var rawMargin = style.Margin;
        var aspectRatio = style.AspectRatio;
        var padding = rawPadding.ResolveOrZero(parentSize.Width);
        var border = rawBorder.ResolveOrZero(parentSize.Width);

        // Scrollbar gutters are reserved in the opposite axis to the one that scrolls.
        var gutter = LayoutMath.ScrollbarGutter(style);
        var scrollbarGutter = new Rect<float>(0f, gutter.X, 0f, gutter.Y);
        var paddingBorder = padding.Add(border);
        var paddingBorderSize = paddingBorder.SumAxes();
        var contentBoxInset = paddingBorder.Add(scrollbarGutter);

        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSize : default;
        var size = style.Size.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var minSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var maxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);

        // css-sizing-4: a definite size in one axis transfers through aspect-ratio to make the other definite. Only a
        // newly-filled axis is adopted (and clamped); an incoming known size is left as the parent resolved it.
        var knownDimensions = inputs.KnownDimensions;
        var derived = knownDimensions.MaybeApplyAspectRatio(aspectRatio).MaybeClamp(minSize, maxSize);
        knownDimensions = new Size<float?>(knownDimensions.Width ?? derived.Width, knownDimensions.Height ?? derived.Height);

        var percentageBasisDimensions = new Size<float?>(
            knownDimensions.Width,
            inputs.KnownDimensionsAreDefinite.Height ? knownDimensions.Height : null);
        var containerContentBoxSize = percentageBasisDimensions.MaybeSub(contentBoxInset.SumAxes());
        var isScrollContainer = style.Overflow.X.IsScrollContainer() || style.Overflow.Y.IsScrollContainer();
        var establishesNewBfc = isScrollContainer || style.AlignContent is not null;

        // Determine margin collapsing behaviour: whether a child's margins could collapse through each of this box's
        // block-axis edges (the box does not establish a new BFC and has neither border nor padding on that side).
        var isOutOfFlow = style.Position == Position.Absolute;
        var collapsible = inputs.VerticalMarginsAreCollapsible;
        var childrenMarginsAdjoinOwnEdges = new Line<bool>(
            collapsible.Start && !establishesNewBfc && !isOutOfFlow && padding.Top == 0f && border.Top == 0f,
            collapsible.End && !establishesNewBfc && !isOutOfFlow && padding.Bottom == 0f && border.Bottom == 0f);
        var ownMarginsCollapseWithChildren = new Line<bool>(
            childrenMarginsAdjoinOwnEdges.Start,
            childrenMarginsAdjoinOwnEdges.End && size.Height is null);
        var hasStylesPreventingBeingCollapsedThrough = style.Display != Display.Block
            || isBfcRoot
            || establishesNewBfc
            || isOutOfFlow
            || padding.Top > 0f
            || padding.Bottom > 0f
            || border.Top > 0f
            || border.Bottom > 0f;
        var alignContent = style.AlignContent.Keyword();
        var justifyItems = style.JustifyItems.Keyword();
        var sizingMode = inputs.SizingMode;

        var childCount = ChildCountOf(node);
        var itemMark = _blockItemScratch.Mark;
        var itemArray = _blockItemScratch.Rent(Math.Max(childCount, 1));
        try
        {
            // 1. Generate items
            var itemCount = GenerateBlockItemList(node, containerContentBoxSize, itemArray);
            var items = itemArray[..itemCount];

            // 2. Compute container width
            float containerOuterWidth;
            if (knownDimensions.Width is { } knownWidth)
            {
                containerOuterWidth = knownWidth;
            }
            else
            {
                var availableWidth = inputs.AvailableSpace.Width.MaybeSub(contentBoxInset.HorizontalSum());
                var intrinsicWidth = DetermineContentBasedContainerWidth(items, availableWidth) + contentBoxInset.HorizontalSum();
                containerOuterWidth = intrinsicWidth.MaybeClamp(minSize.Width, maxSize.Width).MaybeMax(paddingBorderSize.Width);
            }

            // Short-circuit if computing size and both dimensions known.
            if (inputs.RunMode == RunMode.ComputeSize && knownDimensions.Height is { } knownHeight)
            {
                return LayoutOutput.FromOuterSize(new Size<float>(containerOuterWidth, knownHeight));
            }

            // We can also short-circuit if the width is known and only the width has been requested.
            if (inputs.RunMode == RunMode.ComputeSize && inputs.Axis == RequestedAxis.Horizontal)
            {
                return LayoutOutput.FromOuterSize(new Size<float>(containerOuterWidth, 0f));
            }

            // Under ContentSize the container's own height/min-height are ignored, so they cannot serve as the
            // percentage basis for children either (https://drafts.csswg.org/css-flexbox/#min-size-auto).
            var containerPercentageResolutionHeight = percentageBasisDimensions.Height
                ?? (sizingMode == SizingMode.InherentSize ? size.Height.MaybeMax(minSize.Height) : null);

            // 3. Perform final item layout and return content height. Percentage padding and borders resolve against
            // the containing block's width, falling back to the box's own width at the root of the tree.
            var percentageResolutionWidth = parentSize.Width ?? containerOuterWidth;
            var resolvedPadding = rawPadding.ResolveOrZero(percentageResolutionWidth);
            var resolvedBorder = rawBorder.ResolveOrZero(percentageResolutionWidth);
            var resolvedContentBoxInset = resolvedPadding.Add(resolvedBorder).Add(scrollbarGutter);
            var (intrinsicOuterHeight, firstChildTopMarginSet, lastChildBottomMarginSet, firstBaseline) =
                PerformFinalLayoutOnInFlowChildren(
                    inputs.RunMode,
                    items,
                    containerOuterWidth,
                    containerPercentageResolutionHeight,
                    resolvedContentBoxInset,
                    justifyItems,
                    ownMarginsCollapseWithChildren);

            var containerOuterHeight = (knownDimensions.Height ?? intrinsicOuterHeight.MaybeClamp(minSize.Height, maxSize.Height))
                .MaybeMax(paddingBorderSize.Height);
            var finalOuterSize = new Size<float>(containerOuterWidth, containerOuterHeight);

            // CSS2 §8.3.1: the bottom margin of a block with height: auto collapses with its last in-flow child's
            // bottom margin only if the box's min-height is less than its used height.
            var heightConstrainedByMinHeight = minSize.Height is { } minHeight && minHeight > 0f && minHeight >= containerOuterHeight;
            var ownBottomMarginCollapsesWithChildren = ownMarginsCollapseWithChildren.End && !heightConstrainedByMinHeight;

            // Apply align-content to in-flow items if requested. The whole stack of in-flow children is a single
            // alignment subject, so distribution keywords invoke the single-subject fallback (num_items = 1).
            if (alignContent != AlignContentKeyword.Normal)
            {
                var containerInnerHeight = containerOuterHeight - resolvedContentBoxInset.VerticalSum();
                var inflowContentHeight = intrinsicOuterHeight - resolvedContentBoxInset.VerticalSum();
                var freeSpace = containerInnerHeight - inflowContentHeight;
                var keyword = AlignmentMath.ApplyAlignmentFallback(freeSpace, 1, alignContent);
                var groupOffset = AlignmentMath.ComputeAlignmentOffset(freeSpace, 1, 0f, keyword, false, true);
                firstBaseline += groupOffset;
                foreach (ref var item in items)
                {
                    if (item.HasFinalLayout)
                    {
                        item.FinalLayout = item.FinalLayout with
                        {
                            Location = item.FinalLayout.Location with { Y = item.FinalLayout.Location.Y + groupOffset },
                        };
                    }

                    // The static positions of out-of-flow children move with the in-flow content.
                    if (item.Position == Position.Absolute)
                    {
                        item.StaticPosition = item.StaticPosition with { Y = item.StaticPosition.Y + groupOffset };
                    }
                }
            }

            // Determine whether this node can be collapsed through. A box's margins collapse through it only if its
            // used height is zero (CSS2 §8.3.1).
            var allInFlowChildrenCanBeCollapsedThrough = true;
            foreach (ref readonly var item in items)
            {
                if (item.Position != Position.Absolute && !item.CanBeCollapsedThrough)
                {
                    allInFlowChildrenCanBeCollapsedThrough = false;
                    break;
                }
            }

            var canBeCollapsedThrough = !hasStylesPreventingBeingCollapsedThrough
                && containerOuterHeight == 0f
                && allInFlowChildrenCanBeCollapsedThrough;

            style = ref StyleOf(node);
            var topMargin = ownMarginsCollapseWithChildren.Start
                ? firstChildTopMarginSet
                : CollapsibleMarginSet.FromMargin(rawMargin.Top.ResolveOrZero(parentSize.Width));
            var bottomMargin = ownBottomMarginCollapsesWithChildren
                ? lastChildBottomMarginSet
                : CollapsibleMarginSet.FromMargin(rawMargin.Bottom.ResolveOrZero(parentSize.Width));
            var output = new LayoutOutput(
                finalOuterSize,
                Baselines.FromFirst(firstBaseline),
                topMargin,
                bottomMargin,
                canBeCollapsedThrough,
                null);

            // Short-circuit if computing size. The margin-collapsing outputs are returned too: parent block containers
            // rely on the top_margin/bottom_margin of their children to compute their own intrinsic height.
            if (inputs.RunMode == RunMode.ComputeSize)
            {
                return output;
            }

            // Commit deferred child layouts to the tree.
            foreach (ref readonly var item in items)
            {
                if (item.HasFinalLayout)
                {
                    SetUnroundedLayout(item.NodeId, item.FinalLayout);
                }
            }

            // 4. Collect out-of-flow candidates in document order. The static-position rectangle of an out-of-flow
            // child of a block container spans the container's content box in the inline axis, and is a zero-height
            // line at the child's hypothetical position in the block axis
            // (https://www.w3.org/TR/css-position-3/#staticpos-rect).
            foreach (ref readonly var item in items)
            {
                if (item.Position != Position.Absolute)
                {
                    continue;
                }

                var inlineArea = new Line<float>(resolvedContentBoxInset.Left, containerOuterWidth - resolvedContentBoxInset.Right);
                var blockArea = new Line<float>(item.StaticPosition.Y, item.StaticPosition.Y);
                // A justify-self of auto takes the container's justify-items. Block containers have no align-items, so
                // an align-self of auto behaves as normal.
                var justifySelf = item.JustifySelf ?? justifyItems;
                var alignSelf = item.AlignSelf ?? AlignItemsKeyword.Normal;
                PushOofCandidate(new OofCandidate(
                    item.NodeId,
                    item.Order,
                    new Point<AxisStaticPosition>(
                        new AxisStaticPosition(inlineArea, StaticEdgeForAlignment(justifySelf)),
                        new AxisStaticPosition(blockArea, StaticEdgeForAlignment(alignSelf))),
                    null));
            }

            var absolutePositionInset = resolvedBorder.Add(scrollbarGutter);
            output = output with
            {
                OofPositioningArea = new OofPositioningArea(
                    finalOuterSize.Sub(absolutePositionInset.SumAxes()),
                    new Point<float>(absolutePositionInset.Left, absolutePositionInset.Top)),
            };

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

            return output;
        }
        finally
        {
            _blockItemScratch.Release(itemMark);
        }
    }

    /// <summary>AxisStaticPosition::from_alignment for a left-to-right axis.</summary>
    private static AxisStaticEdge StaticEdgeForAlignment(AlignItemsKeyword keyword) => keyword switch
    {
        AlignItemsKeyword.Center => AxisStaticEdge.Center,
        AlignItemsKeyword.End or AlignItemsKeyword.FlexEnd => AxisStaticEdge.End,
        AlignItemsKeyword.Normal or AlignItemsKeyword.Start or AlignItemsKeyword.FlexStart
            or AlignItemsKeyword.Baseline or AlignItemsKeyword.Stretch => AxisStaticEdge.Start,
        _ => throw new ArgumentOutOfRangeException(nameof(keyword)),
    };

    private int GenerateBlockItemList(NodeId node, Size<float?> nodeInnerSize, Span<BlockItem> items)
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
            var position = childStyle.Position;
            var overflow = childStyle.Overflow;
            var isScrollContainer = overflow.X.IsScrollContainer() || overflow.Y.IsScrollContainer();
            var isInSameBfc = childStyle.Display == Display.Block
                && position != Position.Absolute
                && !isScrollContainer
                && childStyle.AlignContent is null;
            // The order counts only the children that generate boxes, as Taffy enumerates after filtering.
            items[count] = new BlockItem
            {
                NodeId = child,
                Order = count,
                IsInSameBfc = isInSameBfc,
                SizeStyle = childStyle.Size,
                Size = childStyle.Size.MaybeResolve(nodeInnerSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
                MinSize = childStyle.MinSize.MaybeResolve(nodeInnerSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
                MaxSize = childStyle.MaxSize.MaybeResolve(nodeInnerSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
                Overflow = overflow,
                ScrollbarWidth = childStyle.ScrollbarWidth,
                Position = position,
                AlignSelf = childStyle.AlignSelf.Keyword(),
                JustifySelf = childStyle.JustifySelf.Keyword(),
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

    private static Point<float> ResolveBlockRelativeOffset(in BlockItem item, Size<float?> parentSize)
    {
        if (item.Position != Position.Relative)
        {
            return default;
        }

        var inset = item.Inset.MaybeResolve(parentSize);
        return new Point<float>(inset.Left ?? -inset.Right ?? 0f, inset.Top ?? -inset.Bottom ?? 0f);
    }

    private float DetermineContentBasedContainerWidth(Span<BlockItem> items, AvailableSpace availableWidth)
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
            var itemXMarginSum = item.Margin.ResolveOrZero(availableSpace.Width.AsOption()).HorizontalSum();
            float width;
            if (knownDimensions.Width is { } knownWidth)
            {
                width = knownWidth;
            }
            else
            {
                var itemAvailableWidth = availableSpace.Width.MaybeSub(itemXMarginSum);
                width = MeasureChildSize(
                    item.NodeId,
                    knownDimensions,
                    default,
                    new Size<AvailableSpace>(itemAvailableWidth, availableSpace.Height),
                    SizingMode.InherentSize,
                    AbsoluteAxis.Horizontal,
                    // Must match the value passed when laying the item out (see LayoutCache).
                    item.IsInSameBfc ? new Line<bool>(true, true) : default);
            }

            width = LayoutMath.Max(width, item.PaddingBorderSum.Width) + itemXMarginSum;
            maxChildWidth = LayoutMath.Max(maxChildWidth, width);
        }

        return maxChildWidth;
    }

    private Size<float?> BlockItemKnownDimensions(
        in BlockItem item,
        float stretchWidth,
        Size<float?> parentSize,
        bool isFitContent)
    {
        // The automatic width of a block-level box whose justify-self is neither normal nor stretch is equivalent to
        // fit-content rather than stretch: the item is measured within the stretch width.
        float? keywordWidth = null;
        if (isFitContent && item.SizeStyle.Width.IsAuto)
        {
            keywordWidth = MeasureChildSize(
                item.NodeId,
                default,
                parentSize,
                new Size<AvailableSpace>(AvailableSpace.Definite(stretchWidth), AvailableSpace.MaxContent),
                SizingMode.InherentSize,
                AbsoluteAxis.Horizontal,
                // Must match the value passed when laying the item out (see LayoutCache).
                item.IsInSameBfc ? new Line<bool>(true, true) : default);
        }

        var width = (item.Size.Width ?? keywordWidth ?? stretchWidth).MaybeClamp(item.MinSize.Width, item.MaxSize.Width);
        return new Size<float?>(width, item.Size.Height).MaybeClamp(item.MinSize, item.MaxSize);
    }

    private (float ContentHeight, CollapsibleMarginSet FirstChildTopMarginSet, CollapsibleMarginSet LastChildBottomMarginSet, float? FirstBaseline)
        PerformFinalLayoutOnInFlowChildren(
            RunMode runMode,
            Span<BlockItem> items,
            float containerOuterWidth,
            float? containerPercentageResolutionHeight,
            Rect<float> resolvedContentBoxInset,
            AlignItemsKeyword justifyItems,
            Line<bool> ownMarginsCollapseWithChildren)
    {
        // Resolve container_inner_width for sizing child nodes using the initial content_box_inset.
        var containerInnerWidth = LayoutMath.Max(containerOuterWidth - resolvedContentBoxInset.HorizontalSum(), 0f);
        containerPercentageResolutionHeight = containerPercentageResolutionHeight.MaybeSub(resolvedContentBoxInset.VerticalSum());
        var parentSize = new Size<float?>(containerInnerWidth, containerPercentageResolutionHeight);
        // Vertical available space in block flow is indefinite, not a min-content constraint: MaxContent is Taffy's
        // representation of "indefinite".
        var availableHeight = AvailableSpace.MaxContent;

        var committedYOffset = resolvedContentBoxInset.Top;
        var yOffsetForAbsolute = resolvedContentBoxInset.Top;
        var firstChildTopMarginSet = CollapsibleMarginSet.Zero;
        var activeCollapsibleMarginSet = CollapsibleMarginSet.Zero;
        var isCollapsingWithFirstMarginSet = true;
        float? firstBaseline = null;

        foreach (ref var item in items)
        {
            if (item.Position == Position.Absolute)
            {
                item.StaticPosition = new Point<float>(resolvedContentBoxInset.Left, yOffsetForAbsolute);
                continue;
            }

            var marginStyle = item.Margin;
            var itemMargin = new Rect<float?>(
                marginStyle.Left.ResolveToOption(containerInnerWidth),
                marginStyle.Right.ResolveToOption(containerInnerWidth),
                marginStyle.Top.ResolveToOption(containerInnerWidth),
                marginStyle.Bottom.ResolveToOption(containerInnerWidth));
            var itemNonAutoMargin = new Rect<float>(itemMargin.Left ?? 0f, itemMargin.Right ?? 0f, itemMargin.Top ?? 0f, itemMargin.Bottom ?? 0f);
            var itemNonAutoXMarginSum = itemNonAutoMargin.HorizontalSum();
            var scrollbarSize = LayoutMath.ScrollbarSize(item.Overflow, item.ScrollbarWidth);

            // justify-self on an in-flow block-level box (css-align-3 §6.1.1). Auto takes the container's
            // justify-items, and normal (or stretch, which only differs for tables and replaced boxes) lays the box out
            // according to the default block layout rules.
            var justifySelf = item.JustifySelf ?? justifyItems;
            var nonStretchJustifySelf = justifySelf is AlignItemsKeyword.Normal or AlignItemsKeyword.Stretch ? (AlignItemsKeyword?)null : justifySelf;

            var yMarginOffset = 0f;
            float stretchWidth;
            Point<float> floatAvoidingPosition;
            if (item.IsInSameBfc)
            {
                stretchWidth = LayoutMath.Max(containerInnerWidth - itemNonAutoXMarginSum, 0f);
                floatAvoidingPosition = default;
            }
            else
            {
                // Set y_margin_offset (different bfc child).
                if (!isCollapsingWithFirstMarginSet || !ownMarginsCollapseWithChildren.Start)
                {
                    yMarginOffset = activeCollapsibleMarginSet.CollapseWithMargin(itemNonAutoMargin.Top).Resolve();
                }

                var minY = committedYOffset + yMarginOffset;
                stretchWidth = LayoutMath.Max(containerInnerWidth - itemNonAutoXMarginSum, 0f);
                floatAvoidingPosition = new Point<float>(resolvedContentBoxInset.Left, minY);
            }

            var inputs = new LayoutInput(
                runMode,
                SizingMode.InherentSize,
                RequestedAxis.Both,
                BlockItemKnownDimensions(item, stretchWidth, parentSize, nonStretchJustifySelf is not null),
                LayoutInput.BothDefinite,
                parentSize,
                new Size<AvailableSpace>(AvailableSpace.Definite(stretchWidth), availableHeight),
                item.IsInSameBfc ? new Line<bool>(true, true) : default);

            // Compute the child layout, in this block formatting context for same-BFC children.
            var itemLayout = ComputeChildLayout(item.NodeId, inputs, inheritedBlockContext: item.IsInSameBfc);
            var finalSize = itemLayout.Size;
            var topMarginSet = itemLayout.TopMargin.CollapseWithMargin(itemMargin.Top ?? 0f);
            var bottomMarginSet = itemLayout.BottomMargin.CollapseWithMargin(itemMargin.Bottom ?? 0f);

            // Expand auto margins to fill available space. Vertical auto margins for relatively positioned block items
            // simply resolve to 0 (https://www.w3.org/TR/CSS21/visudet.html#abs-non-replaced-width).
            var freeXSpace = LayoutMath.Max(0f, stretchWidth - finalSize.Width);
            var autoMarginCount = (itemMargin.Left is null ? 1 : 0) + (itemMargin.Right is null ? 1 : 0);
            var xAxisAutoMarginSize = autoMarginCount > 0 ? freeXSpace / autoMarginCount : 0f;
            var resolvedMargin = new Rect<float>(
                itemMargin.Left ?? xAxisAutoMarginSize,
                itemMargin.Right ?? xAxisAutoMarginSize,
                itemMargin.Top ?? 0f,
                itemMargin.Bottom ?? 0f);

            // Resolve item inset.
            var insetOffset = ResolveBlockRelativeOffset(item, parentSize);

            // Set y_margin_offset (same bfc child).
            if (item.IsInSameBfc && (!isCollapsingWithFirstMarginSet || !ownMarginsCollapseWithChildren.Start))
            {
                yMarginOffset = activeCollapsibleMarginSet.CollapseWithSet(topMarginSet).Resolve();
            }

            item.ComputedSize = itemLayout.Size;
            item.CanBeCollapsedThrough = itemLayout.MarginsCanCollapseThrough;
            item.StaticPosition = item.IsInSameBfc
                ? new Point<float>(resolvedContentBoxInset.Left, committedYOffset + activeCollapsibleMarginSet.Resolve())
                : floatAvoidingPosition;

            var location = item.IsInSameBfc
                ? new Point<float>(
                    resolvedContentBoxInset.Left + insetOffset.X + resolvedMargin.Left,
                    committedYOffset + yMarginOffset + insetOffset.Y)
                : new Point<float>(
                    floatAvoidingPosition.X + resolvedMargin.Left + insetOffset.X,
                    floatAvoidingPosition.Y + insetOffset.Y);

            // Apply alignment. justify-self aligns the item's margin box within its alignment container, but auto
            // margins (which have already absorbed the free space) take precedence over it.
            var hasAutoXMargin = itemMargin.Left is null || itemMargin.Right is null;
            var itemOuterWidth = itemLayout.Size.Width + resolvedMargin.HorizontalSum();
            if (nonStretchJustifySelf is { } selfAlignment && !hasAutoXMargin)
            {
                var containerStart = resolvedContentBoxInset.Left;
                var free = containerInnerWidth - itemOuterWidth;
                var offset = selfAlignment switch
                {
                    AlignItemsKeyword.Center => free / 2f,
                    AlignItemsKeyword.End or AlignItemsKeyword.FlexEnd => free,
                    _ => 0f,
                };
                location = location with { X = containerStart + resolvedMargin.Left + insetOffset.X + offset };
            }

            // A block container's first baseline is the first baseline of its first in-flow child that has one. The
            // child's relative offset does not affect it.
            if (firstBaseline is null)
            {
                var childBaseline = AlignmentMath.ChildFirstBaseline(itemLayout.Baselines.First, itemLayout.Size.Height, item.Overflow.Y);
                firstBaseline = childBaseline is { } b ? location.Y - insetOffset.Y + b : null;
            }

            // Defer committing the layout so that align-content can shift location.y first.
            item.HasFinalLayout = true;
            item.FinalLayout = new NodeLayout
            {
                Order = item.Order,
                Size = itemLayout.Size,
                ScrollbarSize = scrollbarSize,
                Location = location,
                Padding = item.Padding,
                Border = item.Border,
                Margin = resolvedMargin,
            };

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
                committedYOffset = location.Y - insetOffset.Y + itemLayout.Size.Height;
                activeCollapsibleMarginSet = bottomMarginSet;
                yOffsetForAbsolute = committedYOffset + activeCollapsibleMarginSet.Resolve();
            }
        }

        var lastChildBottomMarginSet = activeCollapsibleMarginSet;
        var bottomYMarginOffset = ownMarginsCollapseWithChildren.End || (isCollapsingWithFirstMarginSet && ownMarginsCollapseWithChildren.Start)
            ? 0f
            : lastChildBottomMarginSet.Resolve();

        committedYOffset += resolvedContentBoxInset.Bottom + bottomYMarginOffset;
        var contentHeight = LayoutMath.Max(0f, committedYOffset);
        return (contentHeight, firstChildTopMarginSet, lastChildBottomMarginSet, firstBaseline);
    }
}
