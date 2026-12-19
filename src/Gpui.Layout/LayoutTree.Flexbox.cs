using System.Buffers;
using System.Runtime.CompilerServices;

namespace Gpui.Layout;

// Port of taffy/src/compute/flexbox.rs (Taffy 0.16.1, without flex-wrap: balance and content sizes, which GPUI does
// not enable), the CSS Flexible Box Layout algorithm (https://www.w3.org/TR/css-flexbox-1/#layout-algorithm). Step
// numbers refer to that section. GPUI's styles have no sizing keywords, flex-basis: content, direction or safe
// alignment, so the code paths for those are left out.
public sealed partial class LayoutTree
{
    private struct FlexItem
    {
        public NodeId Node;
        public int Order;
        public Size<float?> Size;
        public Size<Dimension> SizeStyle;
        public Size<float?> MinSize;
        public Size<float?> MaxSize;
        public float? AspectRatio;
        public AlignItemsKeyword AlignSelf;
        public Point<Overflow> Overflow;
        public float ScrollbarWidth;
        public float FlexShrink;
        public float FlexGrow;
        public bool FlexBasisIsDefinite;
        public float ResolvedMinimumMainSize;
        public Size<float> RelativeInset;
        public Rect<float> Margin;
        public Rect<bool> MarginIsAuto;
        public Rect<float> Padding;
        public Rect<float> Border;
        public float FlexBasis;
        public float InnerFlexBasis;
        public float Violation;
        public bool Frozen;
        public float ContentFlexFraction;
        public Size<float> HypotheticalInnerSize;
        public Size<float> HypotheticalOuterSize;
        public Size<float> TargetSize;
        public Size<float> OuterTargetSize;
        public float Baseline;
        public float OffsetMain;
        public float OffsetCross;

        public readonly bool IsScrollContainer => Overflow.X.IsScrollContainer() | Overflow.Y.IsScrollContainer();

        public readonly bool IsStretched(FlexDirection dir) =>
            !MarginIsAuto.CrossStart(dir) && !MarginIsAuto.CrossEnd(dir)
            && AlignSelf == AlignItemsKeyword.Stretch && SizeStyle.Cross(dir).IsAuto;

        public readonly bool ParticipatesInBaselineAlignment(FlexDirection dir) =>
            AlignSelf == AlignItemsKeyword.Baseline && !MarginIsAuto.CrossStart(dir) && !MarginIsAuto.CrossEnd(dir);
    }

    private readonly ScratchStack<FlexItem> _flexItemScratch = new(64);
    private readonly ScratchStack<FlexLine> _flexLineScratch = new(64);

    private struct FlexLine
    {
        public int Start;
        public int Count;
        public float CrossSize;
        public float OffsetCross;
    }

    private struct AlgoConstants
    {
        public FlexDirection Dir;
        public bool IsRow;
        public bool IsColumn;
        public bool IsWrap;
        public bool IsWrapReverse;
        public Size<float?> MinSize;
        public Size<float?> MaxSize;
        public Rect<float> Border;
        public Rect<float> ContentBoxInset;
        public Rect<float> PaddingBoxInset;
        public Point<float> ScrollbarGutter;
        public Size<float> Gap;
        public AlignItemsKeyword AlignItems;
        public AlignContentKeyword AlignContent;
        public AlignContentKeyword JustifyContent;
        public Size<float?> NodeOuterSize;
        public Size<float?> NodeInnerSize;
        public bool KnownMainSizeIsDefinite;
        public bool KnownCrossSizeIsDefinite;
        public bool HasDefiniteMainSize;
        public bool HasDefiniteCrossSize;
        public Size<float> ContainerSize;
        public Size<float> InnerContainerSize;
    }

    private LayoutOutput ComputeFlexboxLayout(NodeId node, in LayoutInput inputs)
    {
        ref readonly var style = ref StyleOf(node);
        var knownDimensions = inputs.KnownDimensions;
        var parentSize = inputs.ParentSize;
        var aspectRatio = style.AspectRatio;
        var padding = style.Padding.ResolveOrZero(parentSize.Width);
        var border = style.Border.ResolveOrZero(parentSize.Width);
        var paddingBorderSum = padding.SumAxes().Add(border.SumAxes());
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSum : default;

        var minSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var maxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
        var clampedStyleSize = inputs.SizingMode == SizingMode.InherentSize
            ? style.Size.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment).MaybeClamp(minSize, maxSize)
            : default;

        // If both min and max in a given axis are set and max <= min then this determines the size in that axis.
        var minMaxDefiniteSize = MinMaxDefiniteSize(minSize, maxSize);
        // The size of the container should be floored by the padding and border.
        var styledBasedKnownDimensions = knownDimensions.Or(minMaxDefiniteSize.Or(clampedStyleSize).MaybeMax(paddingBorderSum));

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

        // The definiteness flags only apply to dimensions passed in as known by the parent: dimensions resolved from
        // the node's own style are always definite.
        var knownDimensionsAreDefinite = new Size<bool>(
            inputs.KnownDimensionsAreDefinite.Width || knownDimensions.Width is null,
            inputs.KnownDimensionsAreDefinite.Height || knownDimensions.Height is null);
        return ComputeFlexPreliminary(node, inputs with
        {
            KnownDimensions = styledBasedKnownDimensions,
            KnownDimensionsAreDefinite = knownDimensionsAreDefinite,
        });
    }

    private LayoutOutput ComputeFlexPreliminary(NodeId node, in LayoutInput inputs)
    {
        var knownDimensions = inputs.KnownDimensions;
        var constants = ComputeFlexConstants(StyleOf(node), knownDimensions, inputs.KnownDimensionsAreDefinite, inputs.ParentSize);

        var childCount = ChildCountOf(node);
        var itemMark = _flexItemScratch.Mark;
        var lineMark = _flexLineScratch.Mark;
        var itemArray = _flexItemScratch.Rent(Math.Max(childCount, 1));
        var lineArray = _flexLineScratch.Rent(Math.Max(childCount, 1));
        try
        {
            // 9. Flex Layout Algorithm

            // 9.1. Initial Setup
            // 1. Generate anonymous flex items as described in §4 Flex Items.
            var itemCount = GenerateAnonymousFlexItems(node, constants, itemArray);
            var items = itemArray[..itemCount];

            // 9.2. Line Length Determination
            // 2. Determine the available main and cross space for the flex items.
            var availableSpace = DetermineFlexAvailableSpace(knownDimensions, inputs.AvailableSpace, constants);

            // 3. Determine the flex base size and hypothetical main size of each item.
            DetermineFlexBaseSize(constants, availableSpace, items);

            // 9.3. Main Size Determination
            // 5. Collect flex items into flex lines.
            var lineCount = CollectFlexLines(constants, availableSpace, items, lineArray);
            var lines = lineArray[..lineCount];

            // If container size is undefined, determine the container's main size and then re-resolve gaps based on
            // the newly determined size.
            if (constants.NodeInnerSize.Main(constants.Dir) is { } innerMainSize)
            {
                var outerMainSize = innerMainSize + constants.ContentBoxInset.MainAxisSum(constants.Dir);
                constants.InnerContainerSize = constants.InnerContainerSize.WithMain(constants.Dir, innerMainSize);
                constants.ContainerSize = constants.ContainerSize.WithMain(constants.Dir, outerMainSize);
            }
            else
            {
                DetermineContainerMainSize(availableSpace, items, lines, ref constants);
                constants.NodeInnerSize = constants.NodeInnerSize.WithMain(constants.Dir, constants.InnerContainerSize.Main(constants.Dir));
                constants.NodeOuterSize = constants.NodeOuterSize.WithMain(constants.Dir, constants.ContainerSize.Main(constants.Dir));

                // Re-resolve percentage gaps.
                ref readonly var style = ref StyleOf(node);
                var innerContainerSize = constants.InnerContainerSize.Main(constants.Dir);
                var newGap = style.Gap.Main(constants.Dir).MaybeResolve(innerContainerSize) ?? 0f;
                constants.Gap = constants.Gap.WithMain(constants.Dir, newGap);
            }

            // If only the container's main size has been requested then we are done, as nothing below changes it.
            // This avoids measuring the cross size of every item.
            if (inputs.RunMode == RunMode.ComputeSize && MainAxisIsRequestedAxis(constants.Dir, inputs.Axis))
            {
                return LayoutOutput.FromOuterSize(default(Size<float>).WithMain(constants.Dir, constants.ContainerSize.Main(constants.Dir)));
            }

            // 6. Resolve the flexible lengths of all the flex items to find their used main size.
            foreach (ref var line in lines)
            {
                ResolveFlexibleLengths(items.Slice(line.Start, line.Count), constants);
            }

            // 9.4. Cross Size Determination
            // 7. Determine the hypothetical cross size of each item.
            foreach (ref var line in lines)
            {
                DetermineHypotheticalCrossSize(items.Slice(line.Start, line.Count), constants, knownDimensions, availableSpace);
            }

            // Calculate child baselines. This function is internally smart and only computes child baselines if they
            // are necessary.
            CalculateChildrenBaseLines(knownDimensions, availableSpace, items, lines, constants);

            // 8. Calculate the cross size of each flex line.
            CalculateCrossSize(items, lines, knownDimensions, constants);

            // 9. Handle 'align-content: stretch'.
            HandleAlignContentStretch(lines, knownDimensions, constants);

            // 10. Collapse visibility:collapse items (not supported, as in Taffy).

            // 11. Determine the used cross size of each flex item.
            DetermineUsedCrossSize(items, lines, constants);

            // 9.5. Main-Axis Alignment
            // 12. Distribute any remaining free space.
            DistributeRemainingFreeSpace(items, lines, constants);

            // 9.6. Cross-Axis Alignment
            // 13. Resolve cross-axis auto margins (also includes 14).
            ResolveCrossAxisAutoMargins(items, lines, constants);

            // 15. Determine the flex container's used cross size.
            var totalLineCrossSize = DetermineContainerCrossSize(lines, knownDimensions, ref constants);

            // We have the container size. If our caller does not care about performing layout we are done now.
            if (inputs.RunMode == RunMode.ComputeSize)
            {
                return LayoutOutput.FromOuterSize(constants.ContainerSize);
            }

            // 16. Align all flex lines per align-content.
            AlignFlexLinesPerAlignContent(lines, constants, totalLineCrossSize);

            // Do a final layout pass and gather the resulting layouts.
            FinalFlexLayoutPass(items, lines, constants);

            // Collect out-of-flow candidates in document order; the positioning pass lays them out after this
            // algorithm.
            CollectFlexOofCandidates(node, constants);
            var absolutePositionArea = constants.ContainerSize.Sub(constants.PaddingBoxInset.SumAxes());
            var absolutePositionOffset = new Point<float>(constants.PaddingBoxInset.Left, constants.PaddingBoxInset.Top);

            var children = ChildrenOf(node);
            for (var order = 0; order < children.Length; order++)
            {
                var child = children[order];
                if (StyleOf(child).Display == Display.None)
                {
                    SetUnroundedLayout(child, NodeLayout.WithOrder(order));
                    PerformChildLayout(child, default, default, LayoutSize.MaxContent, SizingMode.ContentSize, default);
                }
            }

            // 8.5. Flex Container Baselines: calculate the flex container's first baseline from the startmost flex
            // line (https://www.w3.org/TR/css-flexbox-1/#flex-baselines). For wrap-reverse containers the cross axis
            // is flipped, so the startmost line is the last line in flex-line order.
            float? firstVerticalBaseline = null;
            if (lines.Length > 0)
            {
                ref readonly var firstLine = ref constants.IsWrapReverse ? ref lines[^1] : ref lines[0];
                var lineItems = items.Slice(firstLine.Start, firstLine.Count);
                if (lineItems.Length > 0)
                {
                    if (constants.IsColumn)
                    {
                        // For column containers the baseline is generated from the startmost item in the line, which for
                        // reverse-direction containers is the last item in flex order.
                        firstVerticalBaseline = (constants.Dir.IsReverse() ? lineItems[^1] : lineItems[0]).Baseline;
                    }
                    else
                    {
                        firstVerticalBaseline = lineItems[0].Baseline;
                        foreach (ref readonly var item in lineItems)
                        {
                            if (item.ParticipatesInBaselineAlignment(constants.Dir))
                            {
                                firstVerticalBaseline = item.Baseline;
                                break;
                            }
                        }
                    }
                }
            }

            return new LayoutOutput(
                constants.ContainerSize,
                Baselines.FromFirst(firstVerticalBaseline),
                default,
                default,
                false,
                new OofPositioningArea(absolutePositionArea, absolutePositionOffset));
        }
        finally
        {
            _flexItemScratch.Release(itemMark);
            _flexLineScratch.Release(lineMark);
        }
    }

    private static bool MainAxisIsRequestedAxis(FlexDirection dir, RequestedAxis axis) => axis switch
    {
        RequestedAxis.Horizontal => dir.IsRow(),
        RequestedAxis.Vertical => dir.IsColumn(),
        RequestedAxis.Both => false,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    private static AlignItemsKeyword ResolveNormalAlignment(AlignItemsKeyword alignment) =>
        alignment == AlignItemsKeyword.Normal ? AlignItemsKeyword.Stretch : alignment;

    private static AlgoConstants ComputeFlexConstants(in LayoutStyle style, Size<float?> knownDimensions, Size<bool> knownDimensionsAreDefinite, Size<float?> parentSize)
    {
        var dir = style.FlexDirection;
        var aspectRatio = style.AspectRatio;
        var padding = style.Padding.ResolveOrZero(parentSize.Width);
        var border = style.Border.ResolveOrZero(parentSize.Width);
        var paddingBorderSum = padding.SumAxes().Add(border.SumAxes());
        var boxSizingAdjustment = style.BoxSizing == BoxSizing.ContentBox ? paddingBorderSum : default;

        // `normal` behaves as `stretch` for flex items, and for flex containers' align-content. In the main axis
        // `stretch` behaves as `flex-start`, so a `normal` justify-content is resolved straight to `flex-start`
        // (https://www.w3.org/TR/css-align-3/#distribution-flex).
        var alignItems = ResolveNormalAlignment(style.AlignItems.Keyword());
        var alignContent = style.AlignContent.Keyword() is var ac && ac == AlignContentKeyword.Normal ? AlignContentKeyword.Stretch : ac;
        var justifyContent = style.JustifyContent.Keyword() is var jc && jc == AlignContentKeyword.Normal ? AlignContentKeyword.FlexStart : jc;

        // Scrollbar gutters are reserved in the opposite axis to the one that scrolls.
        var scrollbarGutter = LayoutMath.ScrollbarGutter(style);
        var contentBoxInset = padding.Add(border);
        contentBoxInset = contentBoxInset with
        {
            Right = contentBoxInset.Right + scrollbarGutter.X,
            Bottom = contentBoxInset.Bottom + scrollbarGutter.Y,
        };
        var paddingBoxInset = border with
        {
            Right = border.Right + scrollbarGutter.X,
            Bottom = border.Bottom + scrollbarGutter.Y,
        };

        var nodeOuterSize = knownDimensions;
        var nodeInnerSize = nodeOuterSize.MaybeSub(contentBoxInset.SumAxes());
        var knownMainSizeIsDefinite = knownDimensionsAreDefinite.Main(dir);
        var knownCrossSizeIsDefinite = knownDimensionsAreDefinite.Cross(dir);

        return new AlgoConstants
        {
            Dir = dir,
            IsRow = dir.IsRow(),
            IsColumn = dir.IsColumn(),
            IsWrap = style.FlexWrap != FlexWrap.NoWrap,
            IsWrapReverse = style.FlexWrap == FlexWrap.WrapReverse,
            MinSize = style.MinSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
            MaxSize = style.MaxSize.MaybeResolve(parentSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment),
            Border = border,
            Gap = style.Gap.ResolveOrZero(nodeInnerSize.Or(new Size<float?>(0f, 0f))),
            ContentBoxInset = contentBoxInset,
            PaddingBoxInset = paddingBoxInset,
            ScrollbarGutter = scrollbarGutter,
            AlignItems = alignItems,
            AlignContent = alignContent,
            JustifyContent = justifyContent,
            NodeOuterSize = nodeOuterSize,
            NodeInnerSize = nodeInnerSize,
            KnownMainSizeIsDefinite = knownMainSizeIsDefinite,
            KnownCrossSizeIsDefinite = knownCrossSizeIsDefinite,
            HasDefiniteMainSize = knownMainSizeIsDefinite && knownDimensions.Main(dir) is not null,
            HasDefiniteCrossSize = knownCrossSizeIsDefinite && knownDimensions.Cross(dir) is not null,
            ContainerSize = default,
            InnerContainerSize = default,
        };
    }

    // Resolves the insets against the container's inner size (MaybeResolve) and picks start over end per axis. Reads
    // the style in place: a resolved Rect<float?> passed by value is built piecewise and reloaded whole, which stalls.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Size<float> ResolveRelativeInset(in Rect<LengthPercentageAuto> inset, in AlgoConstants constants)
    {
        var basis = constants.NodeInnerSize;
        var left = inset.Left.MaybeResolve(basis.Width);
        var right = inset.Right.MaybeResolve(basis.Width);
        var top = inset.Top.MaybeResolve(basis.Height);
        var bottom = inset.Bottom.MaybeResolve(basis.Height);
        var horizontal = left ?? -right ?? 0f;
        var vertical = top ?? -bottom ?? 0f;
        return new Size<float>(horizontal, vertical);
    }

    private int GenerateAnonymousFlexItems(NodeId node, in AlgoConstants constants, Span<FlexItem> items)
    {
        // Percentage sizes of items resolve against the container's inner size, but only if that size is definite.
        // A known size which is derived from the container's own content is treated as indefinite here.
        var percentResolutionSize = constants.NodeInnerSize;
        if (!constants.KnownMainSizeIsDefinite)
        {
            percentResolutionSize = percentResolutionSize.WithMain(constants.Dir, null);
        }

        if (!constants.KnownCrossSizeIsDefinite)
        {
            percentResolutionSize = percentResolutionSize.WithCross(constants.Dir, null);
        }

        var count = 0;
        var children = ChildrenOf(node);
        for (var index = 0; index < children.Length; index++)
        {
            var child = children[index];
            ref readonly var childStyle = ref StyleOf(child);
            if (childStyle.Position == Position.Absolute || childStyle.Display == Display.None)
            {
                continue;
            }

            var aspectRatio = childStyle.AspectRatio;
            var padding = childStyle.Padding.ResolveOrZero(constants.NodeInnerSize.Width);
            var border = childStyle.Border.ResolveOrZero(constants.NodeInnerSize.Width);
            var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox ? padding.Add(border).SumAxes() : default;
            var margin = childStyle.Margin;
            // Written in place: an object initializer builds the ~230-byte item on the stack and copies it, and the
            // copy stalls on the piecewise stores of its nullable fields.
            ref var item = ref items[count++];
            item = default;
            item.Node = child;
            item.Order = index;
            item.Size = childStyle.Size.MaybeResolve(percentResolutionSize).MaybeApplyAspectRatio(aspectRatio).MaybeAdd(boxSizingAdjustment);
            item.SizeStyle = childStyle.Size;
            item.MinSize = childStyle.MinSize.MaybeResolve(percentResolutionSize).MaybeAdd(boxSizingAdjustment);
            item.MaxSize = childStyle.MaxSize.MaybeResolve(percentResolutionSize).MaybeAdd(boxSizingAdjustment);
            item.AspectRatio = aspectRatio;
            if (childStyle.Position == Position.Relative)
            {
                item.RelativeInset = ResolveRelativeInset(childStyle.Inset, constants);
            }

            item.Margin = margin.ResolveOrZero(constants.NodeInnerSize.Width);
            item.MarginIsAuto = new Rect<bool>(margin.Left.IsAuto, margin.Right.IsAuto, margin.Top.IsAuto, margin.Bottom.IsAuto);
            item.Padding = padding;
            item.Border = border;
            item.AlignSelf = ResolveNormalAlignment(childStyle.AlignSelf.Keyword() ?? constants.AlignItems);
            item.Overflow = childStyle.Overflow;
            item.ScrollbarWidth = childStyle.ScrollbarWidth;
            item.FlexGrow = childStyle.FlexGrow;
            item.FlexShrink = childStyle.FlexShrink;
        }

        return count;
    }

    private static Size<AvailableSpace> DetermineFlexAvailableSpace(Size<float?> knownDimensions, Size<AvailableSpace> outerAvailableSpace, in AlgoConstants constants)
    {
        // Note: min/max/preferred size styles have already been applied to known_dimensions in ComputeFlexboxLayout.
        var width = knownDimensions.Width is { } nodeWidth
            ? AvailableSpace.Definite(LayoutMath.Max(nodeWidth - constants.ContentBoxInset.HorizontalSum(), 0f))
            : outerAvailableSpace.Width.MaybeSub(constants.ContentBoxInset.HorizontalSum()).MaybeMax(0f);
        var height = knownDimensions.Height is { } nodeHeight
            ? AvailableSpace.Definite(LayoutMath.Max(nodeHeight - constants.ContentBoxInset.VerticalSum(), 0f))
            : outerAvailableSpace.Height.MaybeSub(constants.ContentBoxInset.VerticalSum()).MaybeMax(0f);
        return new Size<AvailableSpace>(width, height);
    }

    private void DetermineFlexBaseSize(in AlgoConstants constants, Size<AvailableSpace> availableSpace, Span<FlexItem> items)
    {
        var dir = constants.Dir;
        foreach (ref var child in items)
        {
            ref readonly var childStyle = ref StyleOf(child.Node);

            // Parent size for child sizing.
            var crossAxisParentSize = constants.NodeInnerSize.Cross(dir);
            var childParentSize = AxisHelpers.FromCross(dir, crossAxisParentSize);

            // Available space for child sizing (excluding the child's margins). Min/max sizes transferred through the
            // aspect ratio are taken into account here (https://github.com/w3c/csswg-drafts/issues/10997).
            var transferredMinSize = child.MinSize.MaybeApplyAspectRatio(child.AspectRatio);
            var transferredMaxSize = child.MaxSize.MaybeApplyAspectRatio(child.AspectRatio);
            var childMinCross = transferredMinSize.Cross(dir);
            var childMaxCross = transferredMaxSize.Cross(dir);

            // Clamp available space by min- and max- size.
            var crossAvailable = availableSpace.Cross(dir);
            var crossAxisAvailableSpace = crossAvailable.Kind switch
            {
                AvailableSpaceKind.Definite => AvailableSpace.Definite(
                    LayoutMath.Max((crossAxisParentSize ?? crossAvailable.Value) - child.Margin.CrossAxisSum(dir), 0f)
                        .MaybeClamp(childMinCross, childMaxCross)),
                AvailableSpaceKind.MinContent => childMinCross is { } min ? AvailableSpace.Definite(min) : AvailableSpace.MinContent,
                AvailableSpaceKind.MaxContent => childMaxCross is { } max ? AvailableSpace.Definite(max) : AvailableSpace.MaxContent,
                _ => throw new InvalidOperationException("invalid available space"),
            };

            // Known dimensions for child sizing.
            var childCrossSizeIsDefinite = child.Size.Cross(dir) is not null;
            var childKnownDimensions = child.Size.WithMain(dir, null);
            // Clamp the definite cross size by the cross min/max sizes so that sizes transferred through an aspect
            // ratio are based on the used cross size.
            childKnownDimensions = childKnownDimensions.WithCross(
                dir,
                childKnownDimensions.Cross(dir).MaybeClamp(transferredMinSize.Cross(dir), transferredMaxSize.Cross(dir)));
            if (child.AlignSelf == AlignItemsKeyword.Stretch
                && !child.MarginIsAuto.CrossStart(dir)
                && !child.MarginIsAuto.CrossEnd(dir)
                && childKnownDimensions.Cross(dir) is null)
            {
                childKnownDimensions = childKnownDimensions.WithCross(dir, crossAxisAvailableSpace.AsOption());
                // The cross size of a stretched item is definite if the container has a definite cross size
                // (https://www.w3.org/TR/css-flexbox-1/#definite-sizes).
                childCrossSizeIsDefinite = !constants.IsWrap && constants.HasDefiniteCrossSize && crossAxisParentSize is not null;
            }

            var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox ? child.Padding.Add(child.Border).SumAxes().Main(dir) : 0f;

            // Percentage flex basis values resolve against the container's inner main size, but only if that size is
            // definite.
            var percentResolutionMainSize = constants.KnownMainSizeIsDefinite ? constants.NodeInnerSize.Main(dir) : null;
            var flexBasisStyle = childStyle.FlexBasis;
            var flexBasis = flexBasisStyle.MaybeResolve(percentResolutionMainSize).MaybeAdd(boxSizingAdjustment);

            child.FlexBasis = ComputeFlexBasis(ref child, constants, availableSpace, flexBasis, flexBasisStyle.IsAuto, childCrossSizeIsDefinite, childKnownDimensions, childParentSize, crossAxisAvailableSpace);

            // Floor flex-basis by the padding_border_sum (floors inner_flex_basis at zero). This matches Chrome and
            // Firefox, although the spec says the content box should not be floored when calculating the flex basis.
            var paddingBorderSum = child.Padding.MainAxisSum(dir) + child.Border.MainAxisSum(dir);
            child.FlexBasis = LayoutMath.Max(child.FlexBasis, paddingBorderSum);

            // The hypothetical main size is the item's flex base size clamped according to its used min and max main
            // sizes (and flooring the content box size at zero).
            child.InnerFlexBasis = child.FlexBasis - paddingBorderSum;

            var paddingBorderAxesSums = child.Padding.Add(child.Border).SumAxes();

            // The parent size is not set in the main axis for the min-content contribution, as percentage sizes in an
            // axis should not contribute to a min-content contribution in that same axis
            // (https://drafts.csswg.org/css-sizing-3/#min-percentage-contribution).
            var styleMinMainSize = child.MinSize.Main(dir) ?? child.Overflow.Main(dir).MaybeIntoAutomaticMinSize();
            if (styleMinMainSize is { } styleMin)
            {
                child.ResolvedMinimumMainSize = styleMin;
            }
            else
            {
                var minContentAvailable = LayoutSize.MinContent.WithCross(dir, crossAxisAvailableSpace);
                var minContentMainSize = MeasureChildSize(
                    child.Node,
                    childKnownDimensions,
                    childParentSize,
                    minContentAvailable,
                    SizingMode.ContentSize,
                    dir.MainAxis(),
                    default);

                // 4.5. Automatic Minimum Size of Flex Items (https://www.w3.org/TR/css-flexbox-1/#min-size-auto).
                var clampedMinContentSize = minContentMainSize.MaybeMin(child.Size.Main(dir)).MaybeMin(transferredMaxSize.Main(dir));
                child.ResolvedMinimumMainSize = clampedMinContentSize.MaybeMax(paddingBorderAxesSums.Main(dir));
            }

            // Sizes transferred through the aspect ratio clamp the hypothetical main size, but do not participate in
            // resolving flexible lengths or clamping the final size (https://github.com/w3c/csswg-drafts/issues/10997).
            var hypotheticalInnerMinMain = child.ResolvedMinimumMainSize
                .MaybeMax(transferredMinSize.Main(dir))
                .MaybeMax(paddingBorderAxesSums.Main(dir));
            var hypotheticalInnerSize = child.FlexBasis.MaybeClamp(hypotheticalInnerMinMain, transferredMaxSize.Main(dir));
            var hypotheticalOuterSize = hypotheticalInnerSize + child.Margin.MainAxisSum(dir);
            child.HypotheticalInnerSize = child.HypotheticalInnerSize.WithMain(dir, hypotheticalInnerSize);
            child.HypotheticalOuterSize = child.HypotheticalOuterSize.WithMain(dir, hypotheticalOuterSize);
        }
    }

    private float ComputeFlexBasis(
        ref FlexItem child,
        in AlgoConstants constants,
        Size<AvailableSpace> availableSpace,
        float? flexBasis,
        bool flexBasisIsAuto,
        bool childCrossSizeIsDefinite,
        Size<float?> childKnownDimensions,
        Size<float?> childParentSize,
        AvailableSpace crossAxisAvailableSpace)
    {
        var dir = constants.Dir;

        // A. If the item has a definite used flex basis, that's the flex base size.
        var mainSize = child.Size.Main(dir);
        if ((flexBasis ?? (flexBasisIsAuto ? mainSize : null)) is { } definiteBasis)
        {
            child.FlexBasisIsDefinite = true;
            return definiteBasis;
        }

        // B. If the flex item has an intrinsic aspect ratio, a used flex basis of content, and a definite cross size,
        //    then the flex base size is calculated from its inner cross size and the flex item's intrinsic aspect
        //    ratio (and is therefore definite).
        if (childCrossSizeIsDefinite && child.AspectRatio is { } ratio && childKnownDimensions.Cross(dir) is { } cross)
        {
            child.FlexBasisIsDefinite = true;
            return dir.IsRow() ? cross * ratio : cross / ratio;
        }

        // C/D: covered by E, which passes the available space constraint through to the child size computation.

        // E. Otherwise, size the item into the available space using its used flex basis in place of its main size,
        //    treating a value of content as max-content. If a cross size is needed to determine the main size (e.g.
        //    when the flex item's main size is in its block axis) and the flex item's cross size is auto and not
        //    definite, in this calculation use fit-content as the flex item's cross size. The flex base size is the
        //    item's resulting main size.
        var childAvailableSpace = LayoutSize.MaxContent
            .WithMain(dir, availableSpace.Main(dir).Kind == AvailableSpaceKind.MinContent ? AvailableSpace.MinContent : AvailableSpace.MaxContent)
            .WithCross(dir, crossAxisAvailableSpace);
        return MeasureChildSize(
            child.Node,
            childKnownDimensions,
            childParentSize,
            childAvailableSpace,
            SizingMode.ContentSize,
            dir.MainAxis(),
            default);
    }

    private static int CollectFlexLines(in AlgoConstants constants, Size<AvailableSpace> availableSpace, Span<FlexItem> items, Span<FlexLine> lines)
    {
        // Wrapping into multiple lines requires a definite main size. If the container's known main size is derived
        // from its own content (and is thus indefinite) then all items are collected into a single flex line, matching
        // how the container was sized under a min/max-content constraint.
        if (!constants.IsWrap || !constants.KnownMainSizeIsDefinite)
        {
            lines[0] = new FlexLine { Start = 0, Count = items.Length };
            return 1;
        }

        var dir = constants.Dir;
        AvailableSpace mainAxisAvailableSpace;
        if (constants.MaxSize.Main(dir) is { } maxSize)
        {
            var available = availableSpace.Main(dir).AsOption() ?? maxSize;
            // If the container's main size is not definite then it is at most the max main size, so the max size (and
            // not the available space) is the limit that items wrap against.
            available = constants.HasDefiniteMainSize ? available : MathF.Min(available, maxSize);
            mainAxisAvailableSpace = AvailableSpace.Definite(available.MaybeMax(constants.MinSize.Main(dir)));
        }
        else if (!dir.IsRow() && !constants.HasDefiniteMainSize && availableSpace.Main(dir).IsDefinite)
        {
            // A column container's automatic main size is content-based, so definite available space handed down by
            // an ancestor does not constrain where its lines wrap. Automatic widths resolve against available space,
            // so rows do wrap against it.
            mainAxisAvailableSpace = AvailableSpace.MaxContent;
        }
        else
        {
            mainAxisAvailableSpace = availableSpace.Main(dir);
        }

        switch (mainAxisAvailableSpace.Kind)
        {
            // If we're sizing under a max-content constraint then the flex items will never wrap.
            case AvailableSpaceKind.MaxContent:
                lines[0] = new FlexLine { Start = 0, Count = items.Length };
                return 1;

            // If flex-wrap is Wrap and we're sizing under a min-content constraint, then we take every possible
            // wrapping opportunity and place each item in its own line.
            case AvailableSpaceKind.MinContent:
                for (var i = 0; i < items.Length; i++)
                {
                    lines[i] = new FlexLine { Start = i, Count = 1 };
                }

                return items.Length;

            case AvailableSpaceKind.Definite:
                var limit = mainAxisAvailableSpace.Value;
                var mainAxisGap = constants.Gap.Main(dir);
                var lineCount = 0;
                var start = 0;
                while (start < items.Length)
                {
                    // Find the index of the first item in the next line (or the end if all remaining items fit).
                    var lineLength = 0f;
                    var end = items.Length;
                    for (var idx = start; idx < items.Length; idx++)
                    {
                        // Gaps only occur between items, so the first item in the line does not contribute a gap.
                        var gapContribution = idx == start ? 0f : mainAxisGap;
                        lineLength += items[idx].HypotheticalOuterSize.Main(dir) + gapContribution;
                        if (lineLength > limit && idx != start)
                        {
                            end = idx;
                            break;
                        }
                    }

                    lines[lineCount++] = new FlexLine { Start = start, Count = end - start };
                    start = end;
                }

                // Rust's loop never runs for zero items and returns no lines.
                return lineCount;

            default:
                throw new InvalidOperationException("invalid available space");
        }
    }

    private static Size<bool> ItemKnownDimensionDefiniteness(in AlgoConstants constants, in FlexItem item)
    {
        var dir = constants.Dir;
        bool heightIsDefinite;
        if (dir.IsRow())
        {
            var hasCrossAutoMargins = item.MarginIsAuto.CrossStart(dir) || item.MarginIsAuto.CrossEnd(dir);
            var isStretched = !hasCrossAutoMargins && item.AlignSelf == AlignItemsKeyword.Stretch && item.SizeStyle.Cross(dir).IsAuto;
            heightIsDefinite = isStretched || item.Size.Cross(dir) is not null;
        }
        else
        {
            heightIsDefinite = constants.HasDefiniteMainSize || item.FlexBasisIsDefinite;
        }

        return new Size<bool>(true, heightIsDefinite);
    }

    private void DetermineContainerMainSize(Size<AvailableSpace> availableSpace, Span<FlexItem> items, Span<FlexLine> lines, ref AlgoConstants constants)
    {
        var dir = constants.Dir;
        var mainContentBoxInset = constants.ContentBoxInset.MainAxisSum(dir);

        float outerMainSize;
        if (constants.NodeOuterSize.Main(dir) is { } knownOuter)
        {
            outerMainSize = knownOuter;
        }
        else
        {
            var mainAvailable = availableSpace.Main(dir);
            if (mainAvailable.IsDefinite)
            {
                var longestLineLength = LongestFlexLineLength(items, lines, constants);
                var size = longestLineLength + mainContentBoxInset;
                outerMainSize = lines.Length > 1 ? LayoutMath.Max(size, mainAvailable.Value) : size;
            }
            else if (mainAvailable.Kind == AvailableSpaceKind.MinContent && constants.IsWrap)
            {
                outerMainSize = LongestFlexLineLength(items, lines, constants) + mainContentBoxInset;
            }
            else
            {
                outerMainSize = IntrinsicFlexMainSize(availableSpace, items, lines, constants) + mainContentBoxInset;
            }
        }

        outerMainSize = LayoutMath.Max(
            outerMainSize.MaybeClamp(constants.MinSize.Main(dir), constants.MaxSize.Main(dir)),
            mainContentBoxInset - constants.ScrollbarGutter.Main(dir));
        var innerMainSize = LayoutMath.Max(outerMainSize - mainContentBoxInset, 0f);
        constants.ContainerSize = constants.ContainerSize.WithMain(dir, outerMainSize);
        constants.InnerContainerSize = constants.InnerContainerSize.WithMain(dir, innerMainSize);
        constants.NodeInnerSize = constants.NodeInnerSize.WithMain(dir, innerMainSize);
    }

    private static float LongestFlexLineLength(Span<FlexItem> items, Span<FlexLine> lines, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        var mainAxisGap = constants.Gap.Main(dir);
        float? longest = null;
        foreach (ref readonly var line in lines)
        {
            var total = 0f;
            foreach (ref readonly var child in items.Slice(line.Start, line.Count))
            {
                var paddingBorderSum = child.Padding.Add(child.Border).MainAxisSum(dir);
                total += LayoutMath.Max(child.FlexBasis.MaybeMax(child.MinSize.Main(dir)) + child.Margin.MainAxisSum(dir), paddingBorderSum);
            }

            var length = total + AlignmentMath.SumAxisGaps(mainAxisGap, line.Count);
            // max_by(total_cmp): the last of equal maxima.
            if (longest is not { } l || TotalCmp(length, l) >= 0)
            {
                longest = length;
            }
        }

        return longest ?? 0f;
    }

    /// <summary>Rust's <c>f32::total_cmp</c>.</summary>
    private static int TotalCmp(float a, float b)
    {
        var left = BitConverter.SingleToInt32Bits(a);
        var right = BitConverter.SingleToInt32Bits(b);
        left ^= (int)((uint)(left >> 31) >> 1);
        right ^= (int)((uint)(right >> 31) >> 1);
        return left.CompareTo(right);
    }

    private float IntrinsicFlexMainSize(Size<AvailableSpace> availableSpace, Span<FlexItem> items, Span<FlexLine> lines, in AlgoConstants constants)
    {
        var dir = constants.Dir;

        // The flex container's max-content size is the largest sum of the afore-calculated sizes of all items within a
        // single line.
        var mainSize = 0f;
        foreach (ref readonly var line in lines)
        {
            var lineItems = items.Slice(line.Start, line.Count);
            foreach (ref var item in lineItems)
            {
                var styleMin = item.MinSize.Main(dir);
                var marginSum = item.Margin.MainAxisSum(dir);
                var stylePreferred = item.Size.Main(dir);
                var styleMax = item.MaxSize.Main(dir);

                // For row containers this matches both Chrome and Firefox as of 9th March 2023. For column containers
                // the flex base size alone is the clamping basis (as the spec says).
                float? clampingBasis = constants.IsRow ? ((float?)item.FlexBasis).MaybeMax(stylePreferred) : item.FlexBasis;
                var flexBasisMin = item.FlexShrink == 0f ? clampingBasis : null;
                var flexBasisMax = item.FlexGrow == 0f ? clampingBasis : null;
                var minMainSize = LayoutMath.Max(
                    styleMin.MaybeMax(flexBasisMin) ?? flexBasisMin ?? item.ResolvedMinimumMainSize,
                    item.ResolvedMinimumMainSize);
                var maxMainSize = styleMax.MaybeMin(flexBasisMax) ?? flexBasisMax ?? float.PositiveInfinity;

                float contentContribution;
                if (stylePreferred is { } pref && (maxMainSize <= minMainSize || maxMainSize <= pref))
                {
                    // If the clamping values are such that max <= min, then we can avoid the expensive step of
                    // computing the content size as we know that the clamping values will override it anyway.
                    contentContribution = LayoutMath.Max(MathF.Min(pref, maxMainSize), minMainSize) + marginSum;
                }
                else if (maxMainSize <= minMainSize)
                {
                    contentContribution = minMainSize + marginSum;
                }
                else if (item.IsScrollContainer)
                {
                    contentContribution = item.FlexBasis + marginSum;
                }
                else if (stylePreferred is { } preferred)
                {
                    // A definite preferred main size is the item's content contribution (an inherent-size measure of the
                    // item would return it), floored by its main-axis padding and border, so measuring can be skipped.
                    var itemPbMain = item.Padding.MainAxisSum(dir) + item.Border.MainAxisSum(dir);
                    var innerMainSize = LayoutMath.Max(preferred, itemPbMain);
                    contentContribution = constants.IsRow
                        ? (innerMainSize + marginSum).MaybeClamp(styleMin, styleMax)
                        : (LayoutMath.Max(innerMainSize, item.FlexBasis) + marginSum).MaybeClamp(styleMin, styleMax);
                }
                else
                {
                    // Parent size for child sizing.
                    var crossAxisParentSize = constants.NodeInnerSize.Cross(dir);
                    // Available space for child sizing (excluding the child's margins).
                    var crossAvailable = availableSpace.Cross(dir);
                    if (crossAvailable.IsDefinite)
                    {
                        crossAvailable = AvailableSpace.Definite(LayoutMath.Max((crossAxisParentSize ?? crossAvailable.Value) - item.Margin.CrossAxisSum(dir), 0f));
                    }

                    var crossAxisAvailableSpace = crossAvailable.MaybeClamp(item.MinSize.Cross(dir), item.MaxSize.Cross(dir));
                    var childAvailableSpace = availableSpace.WithCross(dir, crossAxisAvailableSpace);

                    // Known dimensions for child sizing, with the definite cross size clamped by the cross min/max
                    // sizes as DetermineFlexBaseSize does (an item measured wider than its max-width wraps onto fewer
                    // lines and under-reports its height).
                    var childKnownDimensions = item.Size.WithMain(dir, null);
                    var transferredMinSize = item.MinSize.MaybeApplyAspectRatio(item.AspectRatio);
                    var transferredMaxSize = item.MaxSize.MaybeApplyAspectRatio(item.AspectRatio);
                    childKnownDimensions = childKnownDimensions.WithCross(
                        dir,
                        childKnownDimensions.Cross(dir).MaybeClamp(transferredMinSize.Cross(dir), transferredMaxSize.Cross(dir)));
                    if (item.AlignSelf == AlignItemsKeyword.Stretch && childKnownDimensions.Cross(dir) is null)
                    {
                        childKnownDimensions = childKnownDimensions.WithCross(dir, crossAxisAvailableSpace.AsOption());
                    }

                    // Either the min- or max- content size depending on which constraint we are sizing under.
                    var measuredMainSize = MeasureChildSize(
                        item.Node,
                        childKnownDimensions,
                        constants.NodeInnerSize,
                        childAvailableSpace,
                        SizingMode.ContentSize,
                        dir.MainAxis(),
                        default);

                    // A known cross size is transferred through the item's aspect ratio and floors the measured
                    // content size.
                    float? transferredMainSize = item.AspectRatio is { } ratio && childKnownDimensions.Cross(dir) is { } cross
                        ? (constants.IsRow ? cross * ratio : cross / ratio)
                        : null;
                    var innerMainSize = measuredMainSize.MaybeMax(transferredMainSize);

                    // Asymmetrical between rows and columns: "The automatic block size of a block-level flex container
                    // is its max-content size." (found by matching Webkit/Firefox, see the flex_basis_unconstraint_row
                    // and flex_basis_uncontraint_column fixtures).
                    contentContribution = constants.IsRow
                        ? (innerMainSize + marginSum).MaybeClamp(styleMin, styleMax)
                        : (LayoutMath.Max(innerMainSize, item.FlexBasis) + marginSum).MaybeClamp(styleMin, styleMax);
                }

                var diff = contentContribution - marginSum - item.FlexBasis;
                item.ContentFlexFraction = diff > 0f
                    ? diff / LayoutMath.Max(1f, item.FlexGrow)
                    : diff < 0f
                        ? diff / (LayoutMath.Max(1f, item.FlexShrink) * item.InnerFlexBasis)
                        : 0f;
            }

            // The spec says to scale everything by the line's max flex fraction, but neither Chrome nor Firefox do, so
            // neither does Taffy. A wrapping row container is at least as large as its largest item (which matters when
            // another item has a negative margin), matching Chrome.
            var floorByLargestItem = constants.IsWrap && constants.IsRow;
            var largestItemSize = 0f;
            var itemMainSizeSum = 0f;
            foreach (ref readonly var item in lineItems)
            {
                var flexFraction = item.ContentFlexFraction;
                float flexContribution;
                if (flexFraction > 0f)
                {
                    flexContribution = LayoutMath.Max(1f, item.FlexGrow) * flexFraction;
                }
                else if (flexFraction < 0f)
                {
                    var scaledShrinkFactor = LayoutMath.Max(1f, item.FlexShrink) * item.InnerFlexBasis;
                    flexContribution = scaledShrinkFactor == 0f ? 0f : scaledShrinkFactor * flexFraction;
                }
                else
                {
                    flexContribution = 0f;
                }

                var size = item.FlexBasis + flexContribution + item.Margin.MainAxisSum(dir);
                if (floorByLargestItem)
                {
                    largestItemSize = LayoutMath.Max(largestItemSize, size);
                }

                itemMainSizeSum += size;
            }

            var gapSum = AlignmentMath.SumAxisGaps(constants.Gap.Main(dir), line.Count);
            mainSize = LayoutMath.Max(mainSize, LayoutMath.Max(largestItemSize, itemMainSizeSum + gapSum));
        }

        return mainSize;
    }

    private static void ResolveFlexibleLengths(Span<FlexItem> line, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        var totalMainAxisGap = AlignmentMath.SumAxisGaps(constants.Gap.Main(dir), line.Length);

        // 1. Determine the used flex factor. Sum the outer hypothetical main sizes of all items on the line. If the
        //    sum is less than the flex container's inner main size, use the flex grow factor for the rest of this
        //    algorithm; otherwise, use the flex shrink factor.
        var totalHypotheticalOuterMainSize = 0f;
        foreach (ref readonly var child in line)
        {
            totalHypotheticalOuterMainSize += child.HypotheticalOuterSize.Main(dir);
        }

        var usedFlexFactor = totalMainAxisGap + totalHypotheticalOuterMainSize;
        var innerMain = constants.NodeInnerSize.Main(dir);
        var growing = usedFlexFactor < (innerMain ?? 0f);
        var shrinking = usedFlexFactor > (innerMain ?? 0f);
        var exactlySized = !growing & !shrinking;

        // 2. Size inflexible items. Freeze, setting its target main size to its hypothetical main size
        //    - Any item that has a flex factor of zero
        //    - If using the flex grow factor: any item that has a flex base size greater than its hypothetical main size
        //    - If using the flex shrink factor: any item that has a flex base size smaller than its hypothetical main size
        foreach (ref var child in line)
        {
            var innerTargetSize = child.HypotheticalInnerSize.Main(dir);
            child.TargetSize = child.TargetSize.WithMain(dir, innerTargetSize);
            if (exactlySized
                || (child.FlexGrow == 0f && child.FlexShrink == 0f)
                || (growing && child.FlexBasis > child.HypotheticalInnerSize.Main(dir))
                || (shrinking && child.FlexBasis < child.HypotheticalInnerSize.Main(dir)))
            {
                child.Frozen = true;
                child.OuterTargetSize = child.OuterTargetSize.WithMain(dir, innerTargetSize + child.Margin.MainAxisSum(dir));
            }
        }

        if (exactlySized)
        {
            return;
        }

        // 3. Calculate initial free space. Sum the outer sizes of all items on the line, and subtract this from the
        //    flex container's inner main size. For frozen items, use their outer target main size; for other items,
        //    use their outer flex base size.
        var usedSpace = 0f;
        foreach (ref readonly var child in line)
        {
            usedSpace += child.Frozen ? child.OuterTargetSize.Main(dir) : child.FlexBasis + child.Margin.MainAxisSum(dir);
        }

        usedSpace += totalMainAxisGap;
        var initialFreeSpace = innerMain.MaybeSub(usedSpace) ?? 0f;

        // 4. Loop
        while (true)
        {
            // a. Check for flexible items. If all the flex items on the line are frozen, free space has been
            //    distributed; exit this loop. The space used by the items and the sums of the unfrozen items' flex
            //    factors (both needed for step b) are computed in the same pass.
            var allFrozen = true;
            var itemsSpace = 0f;
            var sumFlexGrow = 0f;
            var sumFlexShrink = 0f;
            foreach (ref readonly var child in line)
            {
                if (child.Frozen)
                {
                    itemsSpace += child.OuterTargetSize.Main(dir);
                }
                else
                {
                    allFrozen = false;
                    itemsSpace += child.FlexBasis + child.Margin.MainAxisSum(dir);
                    sumFlexGrow += child.FlexGrow;
                    sumFlexShrink += child.FlexShrink;
                }
            }

            if (allFrozen)
            {
                break;
            }

            // b. Calculate the remaining free space as for initial free space, above. If the sum of the unfrozen flex
            //    items' flex factors is less than one, multiply the initial free space by this sum. If the magnitude
            //    of this value is less than the magnitude of the remaining free space, use this as the remaining free
            //    space.
            var loopUsedSpace = totalMainAxisGap + itemsSpace;
            float freeSpace;
            if (growing && sumFlexGrow < 1f)
            {
                freeSpace = (initialFreeSpace * sumFlexGrow - totalMainAxisGap).MaybeMin(innerMain.MaybeSub(loopUsedSpace));
            }
            else if (shrinking && sumFlexShrink < 1f)
            {
                freeSpace = (initialFreeSpace * sumFlexShrink - totalMainAxisGap).MaybeMax(innerMain.MaybeSub(loopUsedSpace));
            }
            else
            {
                freeSpace = innerMain.MaybeSub(loopUsedSpace) ?? usedFlexFactor - loopUsedSpace;
            }

            // c. Distribute free space proportional to the flex factors.
            if (float.IsNormal(freeSpace))
            {
                if (growing && sumFlexGrow > 0f)
                {
                    foreach (ref var child in line)
                    {
                        if (!child.Frozen)
                        {
                            child.TargetSize = child.TargetSize.WithMain(dir, child.FlexBasis + freeSpace * (child.FlexGrow / sumFlexGrow));
                        }
                    }
                }
                else if (shrinking && sumFlexShrink > 0f)
                {
                    var sumScaledShrinkFactor = 0f;
                    foreach (ref readonly var child in line)
                    {
                        if (!child.Frozen)
                        {
                            sumScaledShrinkFactor += child.InnerFlexBasis * child.FlexShrink;
                        }
                    }

                    if (sumScaledShrinkFactor > 0f)
                    {
                        foreach (ref var child in line)
                        {
                            if (!child.Frozen)
                            {
                                var scaledShrinkFactor = child.InnerFlexBasis * child.FlexShrink;
                                child.TargetSize = child.TargetSize.WithMain(dir, child.FlexBasis + freeSpace * (scaledShrinkFactor / sumScaledShrinkFactor));
                            }
                        }
                    }
                }
            }

            // d. Fix min/max violations. Clamp each non-frozen item's target main size by its used min and max main
            //    sizes and floor its content-box size at zero. If the item's target main size was made smaller by
            //    this, it's a max violation. If the item's target main size was made larger by this, it's a min
            //    violation.
            var totalViolation = 0f;
            foreach (ref var child in line)
            {
                if (child.Frozen)
                {
                    continue;
                }

                var maxMain = child.MaxSize.Main(dir);
                var clamped = LayoutMath.Max(child.TargetSize.Main(dir).MaybeClamp(child.ResolvedMinimumMainSize, maxMain), 0f);
                child.Violation = clamped - child.TargetSize.Main(dir);
                child.TargetSize = child.TargetSize.WithMain(dir, clamped);
                child.OuterTargetSize = child.OuterTargetSize.WithMain(dir, child.TargetSize.Main(dir) + child.Margin.MainAxisSum(dir));
                totalViolation += child.Violation;
            }

            // e. Freeze over-flexed items. The total violation is the sum of the adjustments from the previous step
            //    ∑(clamped size - unclamped size). If the total violation is zero, freeze all items; if positive,
            //    freeze all the items with min violations; if negative, freeze all the items with max violations.
            foreach (ref var child in line)
            {
                if (child.Frozen)
                {
                    continue;
                }

                child.Frozen = totalViolation > 0f ? child.Violation > 0f
                    : totalViolation < 0f ? child.Violation < 0f
                    : true;
            }

            // f. Return to the start of this loop.
        }
    }

    private void DetermineHypotheticalCrossSize(Span<FlexItem> line, in AlgoConstants constants, Size<float?> nodeSize, Size<AvailableSpace> availableSpace)
    {
        var dir = constants.Dir;

        // If the flex container is single-line and has a definite cross size then that is the cross size of the line,
        // whatever the hypothetical cross sizes of the items are.
        var lineCrossSizeIsKnown = !constants.IsWrap && nodeSize.Cross(dir) is not null;
        foreach (ref var child in line)
        {
            var paddingBorderSum = child.Padding.Add(child.Border).CrossAxisSum(dir);

            // An item that will be stretched to a line whose cross size is already known is not measured: its
            // hypothetical cross size would be used neither for the line nor for the item.
            if (lineCrossSizeIsKnown && child.IsStretched(dir) && !child.ParticipatesInBaselineAlignment(dir))
            {
                continue;
            }

            // The available space passed to the child excludes the child's margins.
            var childAvailableMain = AvailableSpace.Definite(LayoutMath.Max(constants.ContainerSize.Main(dir) - child.Margin.MainAxisSum(dir), 0f));

            // Sizes transferred through the aspect ratio clamp the hypothetical cross size.
            var transferredMinCross = child.MinSize.MaybeApplyAspectRatio(child.AspectRatio).Cross(dir);
            var transferredMaxCross = child.MaxSize.MaybeApplyAspectRatio(child.AspectRatio).Cross(dir);
            var childCross = child.Size.Cross(dir).MaybeClamp(transferredMinCross, transferredMaxCross).MaybeMax(paddingBorderSum);
            var childAvailableCross = availableSpace.Cross(dir);
            if (childAvailableCross.IsDefinite)
            {
                childAvailableCross = AvailableSpace.Definite(LayoutMath.Max(childAvailableCross.Value - child.Margin.CrossAxisSum(dir), 0f));
            }

            childAvailableCross = childAvailableCross.MaybeClamp(transferredMinCross, transferredMaxCross).MaybeMax(paddingBorderSum);

            float childInnerCross;
            if (childCross is { } knownCross)
            {
                childInnerCross = knownCross;
            }
            else
            {
                var crossAxis = dir.CrossAxis();
                var input = new LayoutInput(
                    RunMode.ComputeSize,
                    SizingMode.ContentSize,
                    crossAxis == AbsoluteAxis.Horizontal ? RequestedAxis.Horizontal : RequestedAxis.Vertical,
                    new Size<float?>(
                        constants.IsRow ? child.TargetSize.Width : childCross,
                        constants.IsRow ? childCross : child.TargetSize.Height),
                    ItemKnownDimensionDefiniteness(constants, child),
                    constants.NodeInnerSize,
                    new Size<AvailableSpace>(
                        constants.IsRow ? childAvailableMain : childAvailableCross,
                        constants.IsRow ? childAvailableCross : childAvailableMain),
                    default);
                childInnerCross = LayoutMath.Max(
                    ComputeChildLayout(child.Node, input).Size.Get(crossAxis).MaybeClamp(transferredMinCross, transferredMaxCross),
                    paddingBorderSum);
            }

            var childOuterCross = childInnerCross + child.Margin.CrossAxisSum(dir);
            child.HypotheticalInnerSize = child.HypotheticalInnerSize.WithCross(dir, childInnerCross);
            child.HypotheticalOuterSize = child.HypotheticalOuterSize.WithCross(dir, childOuterCross);
        }
    }

    private void CalculateChildrenBaseLines(Size<float?> nodeSize, Size<AvailableSpace> availableSpace, Span<FlexItem> items, Span<FlexLine> lines, in AlgoConstants constants)
    {
        // Only compute baselines for flex rows because we only support baseline alignment in the cross axis where
        // that axis is also the inline axis.
        if (!constants.IsRow)
        {
            return;
        }

        var dir = constants.Dir;
        foreach (ref readonly var line in lines)
        {
            var lineItems = items.Slice(line.Start, line.Count);

            // If a flex line has one or zero items participating in baseline alignment then baseline alignment is a
            // no-op so we skip.
            var lineBaselineChildCount = 0;
            foreach (ref readonly var child in lineItems)
            {
                if (child.ParticipatesInBaselineAlignment(dir))
                {
                    lineBaselineChildCount++;
                }
            }

            if (lineBaselineChildCount <= 1)
            {
                continue;
            }

            foreach (ref var child in lineItems)
            {
                // Only calculate baselines for children participating in baseline alignment.
                if (!child.ParticipatesInBaselineAlignment(dir))
                {
                    continue;
                }

                // The available space passed to the child excludes the child's margins (rows only reach here).
                var childAvailable = new Size<AvailableSpace>(
                        AvailableSpace.Definite(constants.ContainerSize.Width),
                        availableSpace.Height.MaybeSet(nodeSize.Height))
                    .MaybeSub(child.Margin.SumAxes())
                    .MaybeMax(default(Size<float>));
                var input = new LayoutInput(
                    RunMode.PerformLayout,
                    SizingMode.ContentSize,
                    RequestedAxis.Both,
                    new Size<float?>(child.TargetSize.Width, child.HypotheticalInnerSize.Height),
                    ItemKnownDimensionDefiniteness(constants, child),
                    constants.NodeInnerSize,
                    childAvailable,
                    default);
                var measured = ComputeChildLayout(child.Node, input);
                var height = measured.Size.Height;
                var baseline = AlignmentMath.ChildFirstBaseline(measured.Baselines.First, height, child.Overflow.Y) ?? height;
                child.Baseline = baseline + child.Margin.Top;
            }
        }
    }

    private static void CalculateCrossSize(Span<FlexItem> items, Span<FlexLine> lines, Size<float?> nodeSize, in AlgoConstants constants)
    {
        var dir = constants.Dir;

        // If the flex container is single-line and has a definite cross size, the cross size of the flex line is the
        // flex container's inner cross size.
        if (!constants.IsWrap && nodeSize.Cross(dir) is not null)
        {
            var crossAxisPaddingBorder = constants.ContentBoxInset.CrossAxisSum(dir);
            lines[0].CrossSize = nodeSize.Cross(dir)
                .MaybeClamp(constants.MinSize.Cross(dir), constants.MaxSize.Cross(dir))
                .MaybeSub(crossAxisPaddingBorder)
                .MaybeMax(0f) ?? 0f;
        }
        else
        {
            // Otherwise, for each flex line:
            //    1. Collect all the flex items whose inline-axis is parallel to the main-axis, whose align-self is
            //       baseline, and whose cross-axis margins are both non-auto. Find the largest of the distances between
            //       each item's baseline and its hypothetical outer cross-start edge, and the largest of the distances
            //       between each item's baseline and its hypothetical outer cross-end edge, and sum these two values.
            //    2. Among all the items not collected by the previous step, find the largest outer hypothetical cross
            //       size.
            //    3. The used cross-size of the flex line is the largest of the numbers found in the previous two steps
            //       and zero.
            foreach (ref var line in lines)
            {
                var lineItems = items.Slice(line.Start, line.Count);
                var maxBaseline = 0f;
                foreach (ref readonly var child in lineItems)
                {
                    maxBaseline = LayoutMath.Max(maxBaseline, child.Baseline);
                }

                var crossSize = 0f;
                foreach (ref readonly var child in lineItems)
                {
                    var size = child.ParticipatesInBaselineAlignment(dir)
                        ? maxBaseline - child.Baseline + child.HypotheticalOuterSize.Cross(dir)
                        : child.HypotheticalOuterSize.Cross(dir);
                    crossSize = LayoutMath.Max(crossSize, size);
                }

                line.CrossSize = crossSize;
            }

            // If the flex container is single-line, then clamp the line's cross-size to be within the container's
            // computed min and max cross sizes.
            if (!constants.IsWrap)
            {
                var crossAxisPaddingBorder = constants.ContentBoxInset.CrossAxisSum(dir);
                lines[0].CrossSize = lines[0].CrossSize.MaybeClamp(
                    constants.MinSize.Cross(dir).MaybeSub(crossAxisPaddingBorder),
                    constants.MaxSize.Cross(dir).MaybeSub(crossAxisPaddingBorder));
            }
        }
    }

    private static void HandleAlignContentStretch(Span<FlexLine> lines, Size<float?> nodeSize, in AlgoConstants constants)
    {
        if (constants.AlignContent != AlignContentKeyword.Stretch)
        {
            return;
        }

        var dir = constants.Dir;
        var crossAxisPaddingBorder = constants.ContentBoxInset.CrossAxisSum(dir);
        var crossMinSize = constants.MinSize.Cross(dir);
        var crossMaxSize = constants.MaxSize.Cross(dir);
        var containerMinInnerCross = (nodeSize.Cross(dir) ?? crossMinSize)
            .MaybeClamp(crossMinSize, crossMaxSize)
            .MaybeSub(crossAxisPaddingBorder)
            .MaybeMax(0f) ?? 0f;

        var linesTotalCross = 0f;
        foreach (ref readonly var line in lines)
        {
            linesTotalCross += line.CrossSize;
        }

        linesTotalCross += AlignmentMath.SumAxisGaps(constants.Gap.Cross(dir), lines.Length);
        if (linesTotalCross < containerMinInnerCross)
        {
            var addition = (containerMinInnerCross - linesTotalCross) / lines.Length;
            foreach (ref var line in lines)
            {
                line.CrossSize += addition;
            }
        }
    }

    private void DetermineUsedCrossSize(Span<FlexItem> items, Span<FlexLine> lines, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        foreach (ref readonly var line in lines)
        {
            var lineCrossSize = line.CrossSize;
            foreach (ref var child in items.Slice(line.Start, line.Count))
            {
                if (child.IsStretched(dir))
                {
                    // This usage of max_width is an exception to the rule that max_width's transfer using the
                    // aspect_ratio (if set). Both Chrome and Firefox agree on this.
                    ref readonly var childStyle = ref StyleOf(child.Node);
                    var boxSizingAdjustment = childStyle.BoxSizing == BoxSizing.ContentBox ? child.Padding.Add(child.Border).SumAxes() : default;
                    var maxSizeIgnoringAspectRatio = childStyle.MaxSize.MaybeResolve(constants.NodeInnerSize).MaybeAdd(boxSizingAdjustment);
                    child.TargetSize = child.TargetSize.WithCross(
                        dir,
                        LayoutMath.Max(lineCrossSize - child.Margin.CrossAxisSum(dir), 0f)
                            .MaybeClamp(child.MinSize.Cross(dir), maxSizeIgnoringAspectRatio.Cross(dir)));
                }
                else
                {
                    child.TargetSize = child.TargetSize.WithCross(dir, child.HypotheticalInnerSize.Cross(dir));
                }

                child.OuterTargetSize = child.OuterTargetSize.WithCross(dir, child.TargetSize.Cross(dir) + child.Margin.CrossAxisSum(dir));
            }
        }
    }

    private static void DistributeRemainingFreeSpace(Span<FlexItem> items, Span<FlexLine> lines, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        foreach (ref readonly var line in lines)
        {
            var lineItems = items.Slice(line.Start, line.Count);
            var usedSpace = 0f;
            foreach (ref readonly var child in lineItems)
            {
                usedSpace += child.OuterTargetSize.Main(dir);
            }

            usedSpace += AlignmentMath.SumAxisGaps(constants.Gap.Main(dir), lineItems.Length);
            var freeSpace = constants.InnerContainerSize.Main(dir) - usedSpace;
            var numAutoMargins = 0;
            foreach (ref readonly var child in lineItems)
            {
                if (child.MarginIsAuto.MainStart(dir))
                {
                    numAutoMargins++;
                }

                if (child.MarginIsAuto.MainEnd(dir))
                {
                    numAutoMargins++;
                }
            }

            if (freeSpace > 0f && numAutoMargins > 0)
            {
                var margin = freeSpace / numAutoMargins;
                foreach (ref var child in lineItems)
                {
                    if (child.MarginIsAuto.MainStart(dir))
                    {
                        child.Margin = constants.IsRow ? child.Margin with { Left = margin } : child.Margin with { Top = margin };
                    }

                    if (child.MarginIsAuto.MainEnd(dir))
                    {
                        child.Margin = constants.IsRow ? child.Margin with { Right = margin } : child.Margin with { Bottom = margin };
                    }
                }

                // The auto margins have absorbed all of the free space, leaving none for justify-content.
                freeSpace = 0f;
            }

            var numItems = lineItems.Length;
            var layoutReverse = dir.IsReverse();
            var gap = constants.Gap.Main(dir);
            var justifyContentMode = AlignmentMath.ApplyAlignmentFallback(freeSpace, numItems, constants.JustifyContent);
            for (var i = 0; i < numItems; i++)
            {
                ref var child = ref lineItems[layoutReverse ? numItems - 1 - i : i];
                child.OffsetMain = AlignmentMath.ComputeAlignmentOffset(freeSpace, numItems, gap, justifyContentMode, layoutReverse, i == 0);
            }
        }
    }

    private static void ResolveCrossAxisAutoMargins(Span<FlexItem> items, Span<FlexLine> lines, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        foreach (ref readonly var line in lines)
        {
            var lineItems = items.Slice(line.Start, line.Count);
            var lineCrossSize = line.CrossSize;
            var maxBaseline = 0f;
            var maxBaselineToBottomDistance = 0f;
            foreach (ref readonly var child in lineItems)
            {
                maxBaseline = LayoutMath.Max(maxBaseline, child.Baseline);
                if (child.ParticipatesInBaselineAlignment(dir))
                {
                    maxBaselineToBottomDistance = LayoutMath.Max(maxBaselineToBottomDistance, child.OuterTargetSize.Cross(dir) - child.Baseline);
                }
            }

            foreach (ref var child in lineItems)
            {
                var freeSpace = lineCrossSize - child.OuterTargetSize.Cross(dir);
                var autoStart = child.MarginIsAuto.CrossStart(dir);
                var autoEnd = child.MarginIsAuto.CrossEnd(dir);
                if (autoStart && autoEnd)
                {
                    child.Margin = constants.IsRow
                        ? child.Margin with { Top = freeSpace / 2f, Bottom = freeSpace / 2f }
                        : child.Margin with { Left = freeSpace / 2f, Right = freeSpace / 2f };
                }
                else if (autoStart)
                {
                    child.Margin = constants.IsRow ? child.Margin with { Top = freeSpace } : child.Margin with { Left = freeSpace };
                }
                else if (autoEnd)
                {
                    child.Margin = constants.IsRow ? child.Margin with { Bottom = freeSpace } : child.Margin with { Right = freeSpace };
                }
                else
                {
                    // 14. Align all flex items along the cross-axis.
                    child.OffsetCross = AlignFlexItemAlongCrossAxis(child, freeSpace, maxBaseline, maxBaselineToBottomDistance, constants);
                }
            }
        }
    }

    private static float AlignFlexItemAlongCrossAxis(in FlexItem child, float freeSpace, float maxBaseline, float maxBaselineToBottomDistance, in AlgoConstants constants) =>
        child.AlignSelf switch
        {
            AlignItemsKeyword.Start => 0f,
            AlignItemsKeyword.FlexStart => constants.IsWrapReverse ? freeSpace : 0f,
            AlignItemsKeyword.End => freeSpace,
            AlignItemsKeyword.FlexEnd => constants.IsWrapReverse ? 0f : freeSpace,
            AlignItemsKeyword.Center => freeSpace / 2f,
            AlignItemsKeyword.Baseline => constants.IsRow
                ? constants.IsWrapReverse
                    // In a wrap-reverse container the cross axis is flipped, so the baseline-aligned group of items is
                    // aligned to the cross-start edge, which is the bottom of the line.
                    ? freeSpace + child.OuterTargetSize.Cross(constants.Dir) - maxBaselineToBottomDistance - child.Baseline
                    : maxBaseline - child.Baseline
                // Until vertical writing modes are supported, baseline alignment only makes sense if the direction is
                // row, so it is treated as flex-start alignment in columns.
                : constants.IsWrapReverse ? freeSpace : 0f,
            AlignItemsKeyword.Stretch => constants.IsWrapReverse ? freeSpace : 0f,
            // Normal is resolved to stretch when flex items are generated.
            AlignItemsKeyword.Normal => throw new InvalidOperationException("normal alignment reached cross-axis alignment"),
            _ => throw new ArgumentOutOfRangeException(nameof(child)),
        };

    private static float DetermineContainerCrossSize(Span<FlexLine> lines, Size<float?> nodeSize, ref AlgoConstants constants)
    {
        var dir = constants.Dir;
        var totalCrossAxisGap = AlignmentMath.SumAxisGaps(constants.Gap.Cross(dir), lines.Length);
        var totalLineCrossSize = 0f;
        foreach (ref readonly var line in lines)
        {
            totalLineCrossSize += line.CrossSize;
        }

        var paddingBorderSum = constants.ContentBoxInset.CrossAxisSum(dir);
        var crossScrollbarGutter = constants.ScrollbarGutter.Cross(dir);
        var outerContainerSize = LayoutMath.Max(
            (nodeSize.Cross(dir) ?? totalLineCrossSize + totalCrossAxisGap + paddingBorderSum)
                .MaybeClamp(constants.MinSize.Cross(dir), constants.MaxSize.Cross(dir)),
            paddingBorderSum - crossScrollbarGutter);
        var innerContainerSize = LayoutMath.Max(outerContainerSize - paddingBorderSum, 0f);
        constants.ContainerSize = constants.ContainerSize.WithCross(dir, outerContainerSize);
        constants.InnerContainerSize = constants.InnerContainerSize.WithCross(dir, innerContainerSize);
        return totalLineCrossSize;
    }

    private static void AlignFlexLinesPerAlignContent(Span<FlexLine> lines, in AlgoConstants constants, float totalCrossSize)
    {
        var numLines = lines.Length;
        var gap = constants.Gap.Cross(constants.Dir);
        var totalCrossAxisGap = AlignmentMath.SumAxisGaps(gap, numLines);
        var freeSpace = constants.InnerContainerSize.Cross(constants.Dir) - totalCrossSize - totalCrossAxisGap;
        var alignContentMode = AlignmentMath.ApplyAlignmentFallback(freeSpace, numLines, constants.AlignContent);
        for (var i = 0; i < numLines; i++)
        {
            ref var line = ref lines[constants.IsWrapReverse ? numLines - 1 - i : i];
            line.OffsetCross = AlignmentMath.ComputeAlignmentOffset(freeSpace, numLines, gap, alignContentMode, constants.IsWrapReverse, i == 0);
        }
    }

    private void CalculateFlexItem(ref FlexItem item, ref float totalOffsetMain, float totalOffsetCross, float lineOffsetCross, in AlgoConstants constants)
    {
        var containerSize = constants.ContainerSize;
        var dir = constants.Dir;
        var input = new LayoutInput(
            RunMode.PerformLayout,
            SizingMode.ContentSize,
            RequestedAxis.Both,
            item.TargetSize.ToOptions(),
            ItemKnownDimensionDefiniteness(constants, item),
            constants.NodeInnerSize,
            // The available space passed to the child excludes the child's margins.
            new Size<AvailableSpace>(
                AvailableSpace.Definite(LayoutMath.Max(containerSize.Width - item.Margin.HorizontalSum(), 0f)),
                AvailableSpace.Definite(LayoutMath.Max(containerSize.Height - item.Margin.VerticalSum(), 0f))),
            default);
        var layoutOutput = ComputeChildLayout(item.Node, input);
        var size = layoutOutput.Size;

        var offsetMain = totalOffsetMain + item.OffsetMain + item.Margin.MainStart(dir) + item.RelativeInset.Main(dir);
        var offsetCross = totalOffsetCross + item.OffsetCross + lineOffsetCross + item.Margin.CrossStart(dir) + item.RelativeInset.Cross(dir);

        var innerBaseline = AlignmentMath.ChildFirstBaseline(layoutOutput.Baselines.First, size.Height, item.Overflow.Y) ?? size.Height;
        item.Baseline = dir.IsRow()
            ? totalOffsetCross + item.OffsetCross + lineOffsetCross + item.Margin.CrossStart(dir) + innerBaseline
            : totalOffsetMain + item.OffsetMain + item.Margin.MainStart(dir) + innerBaseline;

        var location = dir.IsRow() ? new Point<float>(offsetMain, offsetCross) : new Point<float>(offsetCross, offsetMain);
        SetUnroundedLayout(item.Node, new NodeLayout
        {
            Order = item.Order,
            Size = size,
            ScrollbarSize = LayoutMath.ScrollbarSize(item.Overflow, item.ScrollbarWidth),
            Location = location,
            Padding = item.Padding,
            Border = item.Border,
            Margin = item.Margin,
        });

        totalOffsetMain += item.OffsetMain + item.Margin.MainAxisSum(dir) + size.Main(dir);
    }

    private void CalculateFlexLayoutLine(Span<FlexItem> lineItems, in FlexLine line, ref float totalOffsetCross, in AlgoConstants constants)
    {
        var totalOffsetMain = constants.ContentBoxInset.MainStart(constants.Dir);
        var lineOffsetCross = line.OffsetCross;
        if (constants.Dir.IsReverse())
        {
            for (var i = lineItems.Length - 1; i >= 0; i--)
            {
                CalculateFlexItem(ref lineItems[i], ref totalOffsetMain, totalOffsetCross, lineOffsetCross, constants);
            }
        }
        else
        {
            for (var i = 0; i < lineItems.Length; i++)
            {
                CalculateFlexItem(ref lineItems[i], ref totalOffsetMain, totalOffsetCross, lineOffsetCross, constants);
            }
        }

        totalOffsetCross += lineOffsetCross + line.CrossSize;
    }

    private void FinalFlexLayoutPass(Span<FlexItem> items, Span<FlexLine> lines, in AlgoConstants constants)
    {
        var totalOffsetCross = constants.ContentBoxInset.CrossStart(constants.Dir);
        if (constants.IsWrapReverse)
        {
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                CalculateFlexLayoutLine(items.Slice(lines[i].Start, lines[i].Count), lines[i], ref totalOffsetCross, constants);
            }
        }
        else
        {
            for (var i = 0; i < lines.Length; i++)
            {
                CalculateFlexLayoutLine(items.Slice(lines[i].Start, lines[i].Count), lines[i], ref totalOffsetCross, constants);
            }
        }
    }

    private void CollectFlexOofCandidates(NodeId node, in AlgoConstants constants)
    {
        var dir = constants.Dir;
        var containerSize = constants.ContainerSize;
        var contentBoxInset = constants.ContentBoxInset;
        var mainAxisFlexStartReversed = dir.IsReverse();
        var crossAxisFlexStartReversed = constants.IsWrapReverse;

        // The static-position area in each axis is the container's content box.
        var mainArea = new Line<float>(contentBoxInset.MainStart(dir), containerSize.Main(dir) - contentBoxInset.MainEnd(dir));
        var crossArea = new Line<float>(contentBoxInset.CrossStart(dir), containerSize.Cross(dir) - contentBoxInset.CrossEnd(dir));

        // Main-axis static position (justify-content). Stretch is invalid for justify-content in flexbox, so it is
        // treated as if it wasn't set (flex-start); normal has already been resolved to flex-start. start/end are
        // writing-mode relative (they don't flip for reversed flex-directions), whereas flex-start/flex-end and the
        // distributed keywords' fallbacks are flex-relative.
        var mainEdge = (constants.JustifyContent, mainAxisFlexStartReversed) switch
        {
            (AlignContentKeyword.SpaceBetween or AlignContentKeyword.Normal or AlignContentKeyword.Stretch or AlignContentKeyword.FlexStart, false)
                or (AlignContentKeyword.FlexEnd, true) => AxisStaticEdge.Start,
            (AlignContentKeyword.Start, _) => AxisStaticEdge.Start,
            (AlignContentKeyword.End, _) => AxisStaticEdge.End,
            (AlignContentKeyword.FlexEnd, false)
                or (AlignContentKeyword.FlexStart or AlignContentKeyword.Normal or AlignContentKeyword.Stretch or AlignContentKeyword.SpaceBetween, true) => AxisStaticEdge.End,
            (AlignContentKeyword.SpaceEvenly or AlignContentKeyword.SpaceAround or AlignContentKeyword.Center, _) => AxisStaticEdge.Center,
            _ => throw new InvalidOperationException("invalid justify-content"),
        };

        var children = ChildrenOf(node);
        for (var order = 0; order < children.Length; order++)
        {
            var child = children[order];
            ref readonly var childStyle = ref StyleOf(child);
            if (childStyle.Display == Display.None || childStyle.Position != Position.Absolute)
            {
                continue;
            }

            var alignSelf = ResolveNormalAlignment(childStyle.AlignSelf.Keyword() ?? constants.AlignItems);

            // Cross-axis static position (align-self). start/end (and baseline, whose static-position fallback is
            // start) are writing-mode relative: they don't flip for wrap-reverse. flex-start/flex-end and the stretch
            // fallback are flex-relative. Stretch alignment does not apply to absolutely positioned items
            // (https://www.w3.org/TR/css-flexbox-1/#abspos-items).
            var crossEdge = (alignSelf, crossAxisFlexStartReversed) switch
            {
                (AlignItemsKeyword.Start or AlignItemsKeyword.Baseline, _) => AxisStaticEdge.Start,
                (AlignItemsKeyword.End, _) => AxisStaticEdge.End,
                (AlignItemsKeyword.Stretch or AlignItemsKeyword.FlexStart, false) or (AlignItemsKeyword.FlexEnd, true) => AxisStaticEdge.Start,
                (AlignItemsKeyword.Stretch or AlignItemsKeyword.FlexStart, true) or (AlignItemsKeyword.FlexEnd, false) => AxisStaticEdge.End,
                (AlignItemsKeyword.Center, _) => AxisStaticEdge.Center,
                _ => throw new InvalidOperationException("normal alignment reached the static position"),
            };

            var cross = new AxisStaticPosition(crossArea, crossEdge);
            var main = new AxisStaticPosition(mainArea, mainEdge);
            var staticPosition = constants.IsRow ? new Point<AxisStaticPosition>(main, cross) : new Point<AxisStaticPosition>(cross, main);
            PushOofCandidate(new OofCandidate(child, order, staticPosition, null));
        }
    }
}
